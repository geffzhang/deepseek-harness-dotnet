namespace Dsh.Sandbox.Policy.Tests;

using Dsh.Cordis;
using Dsh.Session;
using Dsh.Session.Projection;
using Dsh.SystemPrompt;

using PromptService = Dsh.SystemPrompt.SystemPrompt;

/// <summary>上游 spec 里 <c>agentFor(session)</c> 的对等物：只回答"这次装配属于哪个会话"。</summary>
/// <param name="session">装配主体驱动的会话。</param>
internal sealed class Subject(Session session) : IPromptSubject
{
    /// <inheritdoc />
    public Session Session { get; } = session;
}

/// <summary>装配夹具：上游 <c>mounted()</c> / <c>promptMounted()</c> / <c>session()</c> 的对等物。</summary>
internal static class Harness
{
    /// <summary>上游判据里反复用的后备根。</summary>
    public const string Fallback = "/fallback";

    /// <summary>造一个会话（上游 <c>session(id, cwd?)</c>）。</summary>
    /// <param name="rawId">会话 id 的原始字符串。</param>
    /// <param name="cwd">可选的绝对工作目录。</param>
    /// <returns>会话。</returns>
    public static Session NewSession(string rawId, string? cwd = null)
    {
        var id = new SessionId(rawId);
        return Session.Create(id, null, new SessionHeader
        {
            Id = id,
            CreatedAt = 0,
            IsSeeded = false,
            Cwd = cwd,
        });
    }

    /// <summary>挂投影注册表 ＋ 策略服务（上游 <c>mounted(config)</c>，不含 systemPrompt）。</summary>
    /// <param name="mode">部署默认模式；<see langword="null"/> 表示不写这一项。</param>
    /// <param name="workspaceRoot">部署后备根；<see langword="null"/> 表示不写这一项。</param>
    /// <returns>装配好的上下文。</returns>
    public static async Task<Context> MountedAsync(SandboxMode? mode = null, string? workspaceRoot = null)
    {
        var ctx = new Context();
        await ctx.Plugin(SessionProjectionRegistry.Plugin).AwaitAsync();
        await ctx.Plugin(SandboxPolicyService.Plugin, ConfigOf(mode, workspaceRoot)).AwaitAsync();
        return ctx;
    }

    /// <summary>挂 <c>systemPrompt</c> ＋ 投影注册表 ＋ 策略服务（上游 <c>promptMounted(config)</c>）。</summary>
    /// <param name="mode">部署默认模式。</param>
    /// <param name="workspaceRoot">部署后备根。</param>
    /// <returns>装配好的上下文。</returns>
    public static async Task<Context> PromptMountedAsync(SandboxMode? mode = null, string? workspaceRoot = null)
    {
        var ctx = new Context();

        // 本仓的 SystemPrompt 没有 Plugin 入口：构造器就是装载点（它自己 Provide 服务）。
        _ = new PromptService(ctx, new SystemPromptConfig());
        await ctx.Plugin(SessionProjectionRegistry.Plugin).AwaitAsync();
        await ctx.Plugin(SandboxPolicyService.Plugin, ConfigOf(mode, workspaceRoot)).AwaitAsync();
        return ctx;
    }

    /// <summary>取策略服务。</summary>
    /// <param name="ctx">装配好的上下文。</param>
    /// <returns>服务。</returns>
    public static SandboxPolicyService Policy(Context ctx) =>
        Assert.IsType<SandboxPolicyService>(ctx.Get<SandboxPolicyService>(SandboxPolicyService.ServiceName));

    /// <summary>取投影注册表。</summary>
    /// <param name="ctx">装配好的上下文。</param>
    /// <returns>注册表。</returns>
    public static SessionProjectionRegistry Projections(Context ctx) =>
        Assert.IsType<SessionProjectionRegistry>(
            ctx.Get<SessionProjectionRegistry>(SessionProjectionRegistry.ServiceName));

    /// <summary>取提示词服务。</summary>
    /// <param name="ctx">装配好的上下文。</param>
    /// <returns>服务。</returns>
    public static PromptService Prompt(Context ctx) =>
        Assert.IsType<PromptService>(ctx.Get<PromptService>(PromptService.ServiceName));

    /// <summary>装配一次并取 <c>sandbox:policy</c> 那条上下文的正文（上游 <c>policyContext()</c>）。</summary>
    /// <param name="ctx">带 <c>systemPrompt</c> 的上下文。</param>
    /// <param name="session">装配主体驱动的会话。</param>
    /// <returns>正文；这条上下文不存在时是 <see langword="null"/>。</returns>
    public static string? PolicyContext(Context ctx, Session session) =>
        ContextNamed(Prompt(ctx).Assemble(new AssembleContext { Agent = new Subject(session) }));

    /// <summary>不带装配主体时的那条正文（上游 <c>assemble()</c> 无参形式）。</summary>
    /// <param name="ctx">带 <c>systemPrompt</c> 的上下文。</param>
    /// <returns>正文；这条上下文不存在时是 <see langword="null"/>。</returns>
    public static string? PolicyContextWithoutSubject(Context ctx) =>
        ContextNamed(Prompt(ctx).Assemble());

    /// <summary>把配置三格拼成交给插件装载的字典（上游 <c>mounted({ mode, workspaceRoot })</c>）。</summary>
    /// <param name="mode">模式。</param>
    /// <param name="workspaceRoot">根。</param>
    /// <returns>配置字典；没写的项不出现。</returns>
    public static Dictionary<string, object?> ConfigOf(SandboxMode? mode, string? workspaceRoot)
    {
        var config = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (mode is { } value)
        {
            config["mode"] = SandboxModes.ToWire(value);
        }

        if (workspaceRoot is not null)
        {
            config["workspaceRoot"] = workspaceRoot;
        }

        return config;
    }

    private static string? ContextNamed(PromptAssembly assembly) =>
        assembly.Contexts
            .FirstOrDefault(context => string.Equals(
                context.Name,
                SandboxPolicyService.PolicyContextName,
                StringComparison.Ordinal))
            ?.Text;
}
