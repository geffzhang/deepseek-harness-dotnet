namespace Dsh.AgentLoop;

using Dsh.Cordis;
using Dsh.Llm;
using Dsh.Session;
using Dsh.Session.Persistence;
using Dsh.Session.Persistence.Jsonl;
using Dsh.Session.Projection;
using Dsh.SystemPrompt;
using Dsh.Tools;

using PromptService = Dsh.SystemPrompt.SystemPrompt;

/// <summary>
/// 把上游 base bundle 里 <c>agent-loop</c> 那一行所需的最小服务链接进一个上下文，
/// 从而让 <see cref="AgentRegistry.CreateAsync"/> / <see cref="AgentRegistry.ResumeAsync"/>
/// 有真工厂可用（<see cref="AgentLoop"/> 是本仓唯一的 <see cref="AgentFactory"/> 实现）。
/// </summary>
/// <remarks>
/// <para>
/// <b>这是 base profile 的一行，不是整棵 90+ 插件表。</b> 上游 acp profile =
/// base bundle + acp-app；其中 <c>agent-loop</c> 一行声明
/// <c>inject = ['agents','sessions','llm','tools','systemPrompt','sessionProjections']</c>。
/// 本 helper 只装这六个 + 它们构造期需要的前置，不搬 sandbox/subagent/tools 的具体实现——
/// 那些仍按宿主接缝注入。判据要证明的是"工厂真注册、create/resume 走真工厂"，
/// 不是"整棵 base 表等价"。
/// </para>
/// <para>
/// <b>顺序不可换。</b> 与 <c>AgentLoopFactoryInjectionTests.StartAsync</c>（已验证夹具）同序：
/// <c>tools</c> 的 Plugin 只等 <c>systemPrompt</c> 就绪，而 cordis 里"依赖没齐"不是错误、
/// fiber 静默 PENDING；所以 PromptService 必须先于 ToolRuntime，AgentLoop 最后。
/// <c>llm</c> 与 <c>systemPrompt</c> 由构造期 Provide，没有 Plugin。
/// </para>
/// <para>
/// <b>返回的句柄必须被宿主持有到卸载。</b> 它挂着工厂槽、投影与活代理；提前 Dispose
/// 等于在会话还在用时撤掉工厂。
/// </para>
/// </remarks>
public static class AgentFactoryBootstrap
{
    /// <summary>工厂插件的最小配置：无预置代理、默认并行度。</summary>
    private static readonly Dictionary<string, object?> EmptyConfig =
        new(StringComparer.Ordinal);

    /// <summary>装最小链并激活 agent-loop 工厂；返回其生命周期 fiber。</summary>
    /// <param name="ctx">宿主上下文；<sessions>/<agents> 若已由调用方装好则复用。</param>
    /// <param name="sessionsRoot">
    /// §1076：会话持久化根目录（上游 base bundle 里 <c>session-persistence-jsonl</c> 那一行，
    /// <c>root: dshHomePath('sessions')</c>）。给出且上下文里还没有 <c>sessionPersistence</c>
    /// 时按真 JSONL 后端装一份，让 <see cref="AgentRegistry.ResumeAsync"/> 不再停在
    /// "session persistence is not configured"；省略时保持原最小链（不装后端，resume 仍明确拒绝）。
    /// </param>
    /// <returns>工厂 fiber；宿主卸载时 Dispose 它即可撤工厂、拆活代理。已装过则为 <see langword="null"/>。</returns>
    public static async Task<Fiber?> InstallAsync(Context ctx, string? sessionsRoot = null)
    {
        ArgumentNullException.ThrowIfNull(ctx);

        // 幂等：上游 profile 树里同一行只装一次；这里按服务名查，已装则不重复激活工厂。
        var existing = ctx.Get<AgentLoop>(AgentLoop.ServiceName, strict: false);
        if (existing is not null)
        {
            return null;
        }

        if (ctx.Get<SessionStore>(SessionStore.ServiceName, strict: false) is null)
        {
            await ctx.Plugin(SessionStore.Plugin).AwaitAsync().ConfigureAwait(false);
        }
        if (ctx.Get<SessionProjectionRegistry>(SessionProjectionRegistry.ServiceName, strict: false) is null)
        {
            await ctx.Plugin(SessionProjectionRegistry.Plugin).AwaitAsync().ConfigureAwait(false);
        }
        if (ctx.Get<AgentRegistry>(AgentRegistry.ServiceName, strict: false) is null)
        {
            await ctx.Plugin(AgentRegistry.Plugin).AwaitAsync().ConfigureAwait(false);
        }

        // llm / systemPrompt 没有 Plugin，构造即 Provide。
        if (ctx.Get<ILlmCallSource>(LlmRuntime.ServiceName, strict: false) is null)
        {
            _ = new LlmRuntime(ctx);
        }
        if (ctx.Get<PromptService>(PromptService.ServiceName, strict: false) is null)
        {
            _ = new PromptService(ctx, new SystemPromptConfig());
        }
        if (ctx.Get<ToolRuntime>(ToolRuntime.ServiceName, strict: false) is null)
        {
            await ctx.Plugin(ToolRuntime.Plugin).AwaitAsync().ConfigureAwait(false);
        }

        // §1076：上游 base bundle 的 session-persistence-jsonl 一行（root = 会话根）。
        // 顺序在 agent-loop 之前：后端构造即挂上 session/event 的活写路由与拆除扫描，
        // 晚于工厂会让先开的写句柄丢事件。上下文里已有后端（宿主自己装的）时不覆盖。
        if (sessionsRoot is not null
            && ctx.Get<SessionPersistence>(SessionPersistence.ServiceName, strict: false) is null)
        {
            _ = new JsonlSessionPersistence(ctx, new JsonlBackendConfig(sessionsRoot), new CatalogGenerationFormat());
        }

        return await ctx.Plugin(AgentLoop.Plugin, EmptyConfig).AwaitAsync().ConfigureAwait(false);
    }
}
