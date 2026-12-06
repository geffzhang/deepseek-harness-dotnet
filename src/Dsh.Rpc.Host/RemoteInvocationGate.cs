namespace Dsh.Rpc.Host;

using System.Text.Json;
using System.Text.Json.Nodes;
using Dsh.RemoteAccess;
using Dsh.Rpc;

/// <summary>
/// 一元调用的准入流水前半段（上游 <c>prepareInvocation</c> 第 1–9 步，不含取方法）。
/// </summary>
/// <remarks>
/// <b>顺序是这一层的全部内容。</b> Peer 活着 → 定义解析 → 精确键集 → 值校验 →
/// 访问控制 → lookup 解析。把其中两步换序，症状要等到很后面才显形：
/// 参数没过就做访问判定会让乱填的请求激活资源；访问判定晚于 lookup 会让一个
/// 被拒绝的调用真的去查库。两件事都用判据钉住，不靠注释自律。
/// <para>
/// <b>资源身份取线上值，不取解析结果。</b> 上游访问判定在 lookup 之前，
/// 所以它读的是 <c>args</c> 里那个字符串；这里同样从 <see cref="JsonElement"/> 读，
/// 绝不先把 id 换成 Host 对象再问权限。
/// </para>
/// </remarks>
public static class RemoteInvocationGate
{
    /// <summary>跑一遍准入流水，返回可以交给方法取用的参数视图。</summary>
    /// <param name="catalog">这次调用可见的方法契约目录。</param>
    /// <param name="peer">调用方；它的 Principal 是访问判定的输入。</param>
    /// <param name="endpoint"><c>&lt;namespace&gt;/&lt;method&gt;</c> 形式的端点名。</param>
    /// <param name="arguments">线上参数。</param>
    /// <param name="lookups">生产 lookup 注册表。</param>
    /// <param name="decide">访问控制判定；显式委托，便于钉住"先判定后 lookup"的顺序。</param>
    /// <param name="signal">取消。</param>
    /// <returns>已解析的参数视图（lookup 键换成 Host 参数名）。</returns>
    public static async Task<RemotePreparedInvocation> PrepareAsync(
        RemoteMethodCatalog catalog,
        Peer peer,
        string endpoint,
        IReadOnlyDictionary<string, JsonElement> arguments,
        ILookupRegistry lookups,
        Func<RemoteAccessRequest, RemoteAccessDecision> decide,
        CancellationToken signal = default)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(peer);
        ArgumentNullException.ThrowIfNull(endpoint);
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentNullException.ThrowIfNull(lookups);
        ArgumentNullException.ThrowIfNull(decide);

        // ② Peer 活着。WireStream.Route 已经判过同一格，这里仍判一次：
        //    从 open 到 prepare 之间连接可能断，准入不能复用旧结论。
        WireStream.AssertPeerLive(peer, endpoint);

        // ③ 定义解析：撤回之后的调用不许回退到 SRC 形状（本仓只有手写描述符这一个来源）。
        var descriptor = catalog.Find(endpoint)
            ?? throw new RemoteInvocationException(
                endpoint, "gateway/definition-unavailable", $"no remote definition for \"{endpoint}\"");

        // ④⑤ 键集与值，两步分开（诊断粒度不同）。
        RemoteArgumentGuard.AssertExactArguments(arguments, descriptor, endpoint);
        _ = RemoteArgumentGuard.ValidateArguments(arguments, descriptor, endpoint);

        var wireArgs = new Dictionary<string, object?>(arguments.Count, StringComparer.Ordinal);
        foreach (var pair in arguments)
        {
            // 本仓没有 strict codec（N029），但 lookup id 必须由这一步从线上 JSON 解成字符串：
            // 否则 provider 收到的是 boxed JsonElement，真实 SessionLookupProvider 会全部拒收。
            var lookup = descriptor.Parameters.Any(
                p => p.Source == RemoteParameterSource.Lookup
                    && string.Equals(p.WireName, pair.Key, StringComparison.Ordinal));
            wireArgs.Add(
                pair.Key,
                lookup && pair.Value.ValueKind == JsonValueKind.String
                    ? pair.Value.GetString()
                    : pair.Value);
        }

        // ⑥ 访问控制先于 lookup：资源身份是线上字符串。
        var resources = new List<RemoteAccessResource>(descriptor.Parameters.Count);
        foreach (var parameter in descriptor.Parameters)
        {
            if (parameter.Source != RemoteParameterSource.Lookup)
            {
                continue;
            }

            if (arguments.TryGetValue(parameter.WireName, out var identity)
                && identity.ValueKind == JsonValueKind.String
                && identity.GetString() is { } id)
            {
                if (peer.Principal == PrincipalKind.Guest && id.Length == 0)
                {
                    throw InvalidResource(endpoint);
                }

                resources.Add(RemoteAccessResource.Of(parameter.LookupKey ?? parameter.Name, id));
            }
            else if (peer.Principal == PrincipalKind.Guest)
            {
                throw InvalidResource(endpoint);
            }
        }

        if (peer.Principal == PrincipalKind.Guest && resources.Count == 0)
        {
            resources.Add(RemoteAccessResource.Global);
        }

        var decision = decide(new RemoteAccessRequest
        {
            Principal = peer.Principal,
            Guest = peer.Guest,
            Action = endpoint,
            Resources = resources,
            Args = wireArgs,
        });
        if (!decision.IsAllow)
        {
            throw new RemoteInvocationException(
                endpoint,
                "remote-access/denied",
                $"remote access denied: {decision.Reason ?? "no-allow"}");
        }

        // ⑨ 到这里才允许激活 lookup provider。
        var prepared = await RemoteLookupResolver
            .ResolveArgumentsAsync(descriptor, wireArgs, lookups, endpoint, signal)
            .ConfigureAwait(false);

        return new RemotePreparedInvocation(descriptor, prepared.AsReadOnly())
        {
            Caller = peer.Principal switch
            {
                PrincipalKind.Owner => new RemoteInvocationContext(null),
                PrincipalKind.Guest when peer.Guest is { } guest => new RemoteInvocationContext(guest),
                _ => null,
            },
        };
    }

    private static RemoteInvocationException InvalidResource(string endpoint) =>
        new(endpoint, "remote-access/denied", "remote access denied: resource-invalid");
}

/// <summary>已经过准入、可以按 Host 参数名调用的视图。</summary>
public sealed record RemotePreparedInvocation(
    RemoteMethodDescriptor Descriptor,
    IReadOnlyDictionary<string, object?> Arguments)
{
    internal RemoteInvocationContext? Caller { get; init; }

    // A `with` expression can replace the admitted descriptor or arguments; it cannot copy authority.
    private RemotePreparedInvocation(RemotePreparedInvocation original)
    {
        Descriptor = original.Descriptor;
        Arguments = original.Arguments;
    }
}

/// <summary>准入流水失败（码与上游一致，便于对端分支处理）。</summary>
public sealed class RemoteInvocationException(
    string endpoint,
    string code,
    string message,
    Exception? inner = null) : Exception(message, inner)
{
    /// <summary>端点名。</summary>
    public string Endpoint { get; } = endpoint;

    /// <summary>稳定的错误码。</summary>
    public string Code { get; } = code;

    /// <summary>Explicitly public, wire-safe error metadata; never inferred from inner exceptions.</summary>
    public JsonObject? Details { get; init; }
}
