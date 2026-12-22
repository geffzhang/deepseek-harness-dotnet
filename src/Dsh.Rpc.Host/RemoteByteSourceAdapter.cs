namespace Dsh.Rpc.Host;

using System.Text.Json;
using System.Text.Json.Nodes;
using Dsh.Rpc;

/// <summary>把真字节源挂到远端调用出口（上游 <c>workspaceFiles/readBytes</c> 的本仓投影）。</summary>
/// <remarks>
/// <b>与 <c>LlmRemoteServiceAdapter</c> 同一个装配范式。</b> 适配器同时认识
/// <see cref="IRemoteByteSource"/>（契约层接缝）与 <see cref="IRemoteMethodInvoker"/>
/// （Host 层出口），用独立服务名 <c>workspaceFiles.remote</c> 挂进 Context，
/// 不覆盖进程内同名服务，也不用反射按名字猜方法。
/// <para>
/// <b>这里只返回对象图，投影交给 <see cref="RemoteInvocationExecutor.InvokeEncodedAsync"/>。</b>
/// <c>data</c> 是 <see cref="byte[]"/>：它会由 <see cref="RemoteAttachmentCodec.Encode"/>
/// 写成 JSON <c>null</c> 占位 + 平行附件表，再经
/// <see cref="RemoteMultipartCodec.Frame"/> 帧成 <c>bytes-N</c> part，绝不退化成数字数组。
/// </para>
/// </remarks>
public sealed class RemoteByteSourceAdapter : IRemoteBoundService, IRemoteMethodInvoker
{
    /// <summary>业务服务名（上游 <c>workspaceFiles</c> 命名空间）。</summary>
    public const string ServiceName = "workspaceFiles";

    /// <summary>远端绑定用的独立服务名。</summary>
    public const string RemoteServiceName = ServiceName + RemoteInvocationExecutor.RemoteServiceSuffix;

    /// <summary>读取字节的导出方法名。</summary>
    public const string ReadBytesMethod = "readBytes";

    /// <summary>这一个远端方法的调用契约。</summary>
    public static RemoteMethodCatalog RemoteMethods { get; } = new(
    [
        new RemoteMethodDescriptor
        {
            Service = ServiceName,
            Method = "ReadBytes",
            ExportName = ReadBytesMethod,
            Parameters =
            [
                // 上游经 Gateway Session lookup 解析作用域；本仓走既有
                // RemoteInvocationGate 第 ⑥⑨ 步 + ILookupRegistry，不把 id 当裸字符串。
                new RemoteParameterDescriptor
                {
                    Name = "workspaceFileScopeId",
                    Source = RemoteParameterSource.Lookup,
                    LookupKey = "workspaceFiles.scope",
                },
                new RemoteParameterDescriptor { Name = "path" },
                new RemoteParameterDescriptor { Name = "options" },
            ],
            HasCancellationParameter = true,
        },
    ]);

    private readonly IRemoteByteSource _source;

    /// <summary>构造一个挂在 <paramref name="source"/> 上的远端字节源适配器。</summary>
    public RemoteByteSourceAdapter(IRemoteByteSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        _source = source;
        RemoteBinding = new RemoteServiceBinding
        {
            Service = this,
            ServiceKey = ServiceName,
            Namespace = ServiceName,
        };
    }

    /// <inheritdoc />
    public RemoteServiceBinding RemoteBinding { get; }

    /// <inheritdoc />
    public async Task<object?> InvokeAsync(
        RemoteMethodDescriptor descriptor,
        IReadOnlyDictionary<string, object?> arguments,
        CancellationToken signal = default)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        ArgumentNullException.ThrowIfNull(arguments);
        signal.ThrowIfCancellationRequested();

        if (!string.Equals(descriptor.ExportName, ReadBytesMethod, StringComparison.Ordinal))
        {
            throw new RemoteInvocationException(
                RemoteMethodCatalog.EndpointOf(descriptor),
                "gateway/method-unavailable",
                $"workspaceFiles remote service has no method \"{descriptor.ExportName}\"");
        }

        var scope = ScopeOf(arguments);
        var path = StringOf(arguments, "path");
        var options = OptionsOf(arguments) with { Cwd = scope.Root };
        try
        {
            var window = await _source.ReadBytesAsync(path, options, signal).ConfigureAwait(false);
            return new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["ok"] = true,
                ["value"] = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["offset"] = window.Offset,
                    ["eof"] = window.Eof,
                    ["bytes"] = window.Bytes,
                    ["data"] = window.Data,
                },
            };
        }
        catch (RemoteByteSourceException error)
        {
            throw new RemoteInvocationException(
                RemoteMethodCatalog.EndpointOf(descriptor), error.Code, error.Message)
            {
                Details = new JsonObject
                {
                    ["path"] = JsonValue.Create(error.Path),
                    ["limit"] = JsonValue.Create(error.Limit),
                },
            };
        }
    }

    private static RemoteByteScope ScopeOf(IReadOnlyDictionary<string, object?> arguments)
    {
        // 经过 RemoteInvocationGate 的 lookup 参数一定是解析后的 Host 对象；
        // 没有"退回裸字符串"的分支——那会让未解析的 id 悄悄变成工作区根。
        if (arguments.TryGetValue("workspaceFileScopeId", out var raw)
            && raw is RemoteByteScope scope)
        {
            return scope;
        }

        throw new RemoteInvocationException(
            $"{ServiceName}/{ReadBytesMethod}",
            "gateway/input-invalid",
            "lookup field \"workspaceFileScopeId\" did not resolve to a workspace byte scope");
    }

    private static string StringOf(IReadOnlyDictionary<string, object?> arguments, string name)
    {
        if (!arguments.TryGetValue(name, out var raw)
            || raw is not JsonElement element
            || element.ValueKind != JsonValueKind.String
            || element.GetString() is not { } text)
        {
            throw new RemoteInvocationException(
                $"{ServiceName}/{ReadBytesMethod}", "gateway/input-invalid", $"field \"{name}\" must be a string");
        }

        return text;
    }

    private static RemoteByteReadOptions OptionsOf(IReadOnlyDictionary<string, object?> arguments)
    {
        if (!arguments.TryGetValue("options", out var raw) || raw is null)
        {
            return new RemoteByteReadOptions();
        }

        if (raw is not JsonElement element || element.ValueKind != JsonValueKind.Object)
        {
            throw new RemoteInvocationException(
                $"{ServiceName}/{ReadBytesMethod}", "gateway/input-invalid", "field \"options\" must be an object");
        }

        if (!element.TryGetProperty("range", out var range)
            || range.ValueKind == JsonValueKind.Null)
        {
            return new RemoteByteReadOptions();
        }

        if (range.ValueKind != JsonValueKind.Object)
        {
            throw new RemoteInvocationException(
                $"{ServiceName}/{ReadBytesMethod}", "gateway/input-invalid", "field \"range\" must be an object");
        }

        var offset = OptionalLong(range, "offset") ?? 0;
        var length = OptionalLong(range, "length") ?? long.MaxValue;
        return new RemoteByteReadOptions(new RemoteByteRange(offset, length));
    }

    private static long? OptionalLong(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value)
            || value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (value.ValueKind != JsonValueKind.Number
            || !value.TryGetInt64(out var number)
            || number < 0)
        {
            throw new RemoteInvocationException(
                $"{ServiceName}/{ReadBytesMethod}",
                "gateway/input-invalid",
                $"field \"{name}\" must be a non-negative integer");
        }

        return number;
    }
}
