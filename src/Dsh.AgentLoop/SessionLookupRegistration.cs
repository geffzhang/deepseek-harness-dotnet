namespace Dsh.AgentLoop;

using Dsh.Cordis;
using Dsh.Rpc.Host;
using Dsh.Session;

/// <summary>
/// 把 <see cref="SessionLookupProvider"/> 挂进生产 lookup 注册表（上游
/// <c>ctx.inject(['typert'], ...)</c> 的本仓等价物）。
/// </summary>
/// <remarks>
/// <b>不改写 <see cref="SessionStore"/> 的构造函数。</b> 上游那句注册在 SessionStore 构造里；
/// 本仓 `Dsh.Session` 不认识 RPC 层（分层规则刻意如此），于是把"两件都认识"的装配放在这里，
/// 用 Cordis 的 inject 语义等注册表出现再注册。行为后果与上游一致：加载顺序无关，
/// 卸载本插件或 SessionStore 所在 fiber 时注册随之撤销。
/// </remarks>
public static class SessionLookupRegistration
{
    /// <summary>插件名。</summary>
    public const string PluginName = "session-lookup";

    /// <summary>插件装载声明：等注册表出现才执行。</summary>
    public static readonly Plugin Plugin = new(
        Apply,
        PluginName,
        new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            [LookupRegistry.ServiceName] = null,
        });

    /// <summary>注册 session lookup；返回随插件 fiber 撤销的句柄。</summary>
    public static Effect Apply(Context ctx, object? config)
    {
        ArgumentNullException.ThrowIfNull(ctx);

        var registry = ctx.Get<LookupRegistry>(LookupRegistry.ServiceName)
            ?? throw new InvalidOperationException(
                "session-lookup requires the typert lookup registry");
        var sessions = ctx.Get<SessionStore>(SessionStore.ServiceName)
            ?? throw new InvalidOperationException(
                "session-lookup requires the sessions service");

        _ = registry.Register(ctx, SessionLookupProvider.LookupKey, new SessionLookupProvider(sessions));
        return Effect.None.Instance;
    }
}
