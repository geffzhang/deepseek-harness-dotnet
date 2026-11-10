namespace Dsh.Boot.Host;

using Dsh.Agent.Maf;
using Dsh.Cordis;
using Dsh.Tools;
using Microsoft.Extensions.AI;

/// <summary>
/// §355 —— B4 真收尾：宿主层把 cordis 的 `ToolRuntime` 服务接到 §354 的
/// <see cref="DshAgentHost"/>，产出能直接跑的 <see cref="DshAgent"/>。
/// </summary>
/// <remarks>
/// <para>
/// ⚠️ **证伪 §354 的探针结论**：§354 只看到 `ToolRuntime.Plugin` 的 lambda 里
/// `_ = new ToolRuntime(ctx, ...)`，就写「实例不从 Context 取」；
/// 实测构造函数里有 <c>ctx.Provide(ServiceName, this)</c>（服务名
/// <c>"tools"</c>），所以 <c>ctx.Get&lt;ToolRuntime&gt;(ToolRuntime.ServiceName)</c>
/// 取得到。按 §198「旧判断被证伪后回头重判它压住的其它族」补上这一层。
/// </para>
/// <para>
/// ⚠️ **这一层才该做这件事**：`Dsh.Boot.Host` 是 L7 应用层（`Boot.cs` 里
/// `new Context()` 就在这一层），`Dsh.Agent.Maf` 外壳刻意不认 cordis；
/// 用 ProjectReference 接线（不是 PackageReference）不破坏 MAF 单点纪律。
/// </para>
/// <para>
/// ⚠️ **每次都现取当前服务**：工具运行时是随 fiber 生灭的作用域服务，
/// 不能跨调用缓存成静态实例；插件没装载时**明确失败**，不静默造空声明。
/// </para>
/// </remarks>
public static class AgentAssembly
{
    /// <summary>从宿主上下文取出当前工具运行时并装配 Agent。</summary>
    /// <param name="ctx">已装载 tools 插件的宿主上下文。</param>
    /// <param name="chatClient">流式／非流共用出口。</param>
    /// <param name="sessionCacheKey">当前日志前缀对应的缓存 key。</param>
    /// <param name="sessionCache">旁挂缓存；日志仍是唯一权威。</param>
    /// <param name="scope">观察作用域；原样传给 <c>ToolRuntime.Schemas</c>。</param>
    /// <exception cref="InvalidOperationException">tools 插件未装载。</exception>
    public static DshAgent Create(
        Context ctx,
        IChatClient chatClient,
        SessionCacheKey sessionCacheKey,
        IAgentSessionCache sessionCache,
        object? scope = null)
    {
        ArgumentNullException.ThrowIfNull(ctx);

        var runtime = ctx.Get<ToolRuntime>(ToolRuntime.ServiceName)
            ?? throw new InvalidOperationException(
                "the tools plugin must be loaded before an agent can be assembled");

        return DshAgentHost.Create(
            chatClient, sessionCacheKey, sessionCache, runtime.Schemas, scope);
    }
}
