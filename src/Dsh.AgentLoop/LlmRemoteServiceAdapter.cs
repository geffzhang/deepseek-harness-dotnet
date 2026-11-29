namespace Dsh.AgentLoop;

using System.Text.Json;
using Dsh.Ai;
using Dsh.Llm;
using Dsh.Rpc;
using Dsh.Rpc.Host;

/// <summary>
/// 把真 <see cref="LlmRuntime"/> 暴露成远端服务的显式适配器（上游
/// <c>TypertRemoteService</c> 的 AOT 安全等价物）。
/// </summary>
/// <remarks>
/// <b>不改 <c>Dsh.Llm</c> 的依赖方向。</b> 上游服务自己继承远端基类；本仓
/// <c>Dsh.Llm</c> 刻意只依赖契约层，不引 RPC Host。于是把"两件都认识"的适配器放在
/// <c>Dsh.AgentLoop</c>，以独立的 <c>llm.remote</c> 服务名挂进 Context——原 <c>llm</c>
/// 服务仍是真 <see cref="LlmRuntime"/>，进程内消费者完全不变。
/// <para>
/// <b>三个方法逐个分派，没有反射。</b> descriptor 的 <c>ExportName</c> 是线协议字面量；
/// 这里用 switch 穷尽，未知名字抛出去而不是静默返回 null。
/// </para>
/// </remarks>
public sealed class LlmRemoteServiceAdapter : IRemoteBoundService, IRemoteMethodInvoker
{
    /// <summary>远端绑定用的独立服务名（避免覆盖进程内的 <c>llm</c>）。</summary>
    public const string ServiceName = "llm.remote";

    private readonly LlmRuntime _llm;

    /// <summary>造一个绑定在 <paramref name="llm"/> 上的适配器。</summary>
    public LlmRemoteServiceAdapter(LlmRuntime llm)
    {
        ArgumentNullException.ThrowIfNull(llm);
        _llm = llm;
        RemoteBinding = new RemoteServiceBinding
        {
            Service = this,
            ServiceKey = LlmRuntime.ServiceName,
            Namespace = LlmRuntime.ServiceName,
        };
    }

    /// <inheritdoc />
    public RemoteServiceBinding RemoteBinding { get; }

    /// <inheritdoc />
    public Task<object?> InvokeAsync(
        RemoteMethodDescriptor descriptor,
        IReadOnlyDictionary<string, object?> arguments,
        CancellationToken signal = default)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        ArgumentNullException.ThrowIfNull(arguments);
        signal.ThrowIfCancellationRequested();

        switch (descriptor.ExportName)
        {
            case "listProviders":
                return Task.FromResult<object?>(_llm.ListProviders());

            case "listConfigurableProviders":
                return Task.FromResult<object?>(_llm.ListConfigurableProviders());

            case "discoverModels":
                var ns = StringOf(arguments, "settingsNs");
                var request = RequestOf(arguments);
                return InvokeDiscoveryAsync(ns, request, signal);

            default:
                throw new RemoteInvocationException(
                    RemoteMethodCatalog.EndpointOf(descriptor),
                    "gateway/method-unavailable",
                    $"llm remote service has no method \"{descriptor.ExportName}\"");
        }
    }

    private async Task<object?> InvokeDiscoveryAsync(
        string settingsNs, LlmModelDiscoveryRequest request, CancellationToken signal)
    {
        var models = await _llm.DiscoverModelsAsync(settingsNs, request, signal).ConfigureAwait(false);
        return models;
    }

    private static string StringOf(IReadOnlyDictionary<string, object?> arguments, string name)
    {
        if (!arguments.TryGetValue(name, out var raw)
            || raw is not JsonElement element
            || element.ValueKind != JsonValueKind.String
            || element.GetString() is not { } text)
        {
            throw new RemoteInvocationException(
                $"llm/{name}", "gateway/input-invalid", $"field \"{name}\" must be a string");
        }

        return text;
    }

    private static LlmModelDiscoveryRequest RequestOf(IReadOnlyDictionary<string, object?> arguments)
    {
        if (!arguments.TryGetValue("request", out var raw)
            || raw is not JsonElement element
            || element.ValueKind != JsonValueKind.Object)
        {
            throw new RemoteInvocationException(
                "llm/discoverModels", "gateway/input-invalid", "field \"request\" must be an object");
        }

        return new LlmModelDiscoveryRequest
        {
            Provider = OptionalString(element, "provider"),
            BaseUrl = OptionalString(element, "baseUrl"),
            Api = OptionalString(element, "api"),
            ApiKey = OptionalString(element, "apiKey"),
        };
    }

    private static string? OptionalString(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value))
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Null => null,
            _ => throw new RemoteInvocationException(
                "llm/discoverModels", "gateway/input-invalid", $"field \"{name}\" must be a string or null"),
        };
    }
}
