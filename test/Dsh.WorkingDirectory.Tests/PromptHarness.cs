namespace Dsh.WorkingDirectory.Tests;

using Dsh.Cordis;
using Dsh.Infra;
using Dsh.Session;
using Dsh.Session.Projection;
using Dsh.SystemPrompt;

using PromptService = Dsh.SystemPrompt.SystemPrompt;

/// <summary>上游 spec 里 <c>agentFor(session)</c> 的对等物：只回答"这次装配属于哪个会话"。</summary>
/// <param name="session">装配主体驱动的会话。</param>
internal sealed class PromptSubject(Session session) : IPromptSubject
{
    /// <inheritdoc />
    public Session Session { get; } = session;
}

/// <summary>§405 的提示词装配夹具：不启 agent loop、不碰文件系统。</summary>
/// <remarks>
/// <b>三个插件 + 一个服务的装载顺序是判据的一部分。</b> <c>SystemPrompt</c> 是普通类
/// （构造器即装载点，自己 <c>Provide</c>），要放在工作目录插件**之前**，好走
/// 「依赖在场就同步贡献」那条路径；<c>SessionStore</c> 提供真会话，
/// <c>SessionProjectionRegistry</c> 提供投影状态，最后 <c>WorkingDirectoryService</c> 注册单元
/// 并贡献上下文。<c>IncludeHarnessIdentity = false</c> 让 <c>RenderPrompt</c> 的基线可控。
/// </remarks>
internal static class PromptHarness
{
    /// <summary>部署级后备根。</summary>
    public const string Fallback = "/deployment/fallback";

    /// <summary>会话头里记着的原始项目目录。</summary>
    public const string Origin = "/origin/project";

    /// <summary>装好的一套服务。</summary>
    /// <param name="Ctx">挂载上下文。</param>
    /// <param name="Store">会话存储。</param>
    /// <param name="Projections">投影注册表。</param>
    /// <param name="Service">工作目录服务。</param>
    /// <param name="Prompt">提示词服务。</param>
    /// <param name="Fiber">工作目录插件自己的 fiber（卸载判据用）。</param>
    public sealed record Stack(
        Context Ctx,
        SessionStore Store,
        SessionProjectionRegistry Projections,
        WorkingDirectoryService Service,
        PromptService Prompt,
        Fiber Fiber)
    {
        /// <summary>造一个会话；<paramref name="cwd"/> 非空时写进会话头。</summary>
        /// <param name="rawId">会话 id。</param>
        /// <param name="cwd">可选的原始项目目录。</param>
        /// <returns>已经公告进存储的会话。</returns>
        public Session Create(string rawId, string? cwd = null) =>
            Store.Create(
                id: new SessionId(rawId),
                options: cwd is null
                    ? null
                    : new CreateSessionOptions
                    {
                        Meta = new SessionCreationMeta { Cwd = cwd },
                    });

        /// <summary>装配一次；<paramref name="session"/> 为空表示"不属于任何代理"。</summary>
        /// <param name="session">可选的装配主体会话。</param>
        /// <returns>装配结果。</returns>
        public PromptAssembly Assembly(Session? session) =>
            Prompt.Assemble(session is null
                ? new AssembleContext()
                : new AssembleContext { Agent = new PromptSubject(session) });

        /// <summary>渲染动态上下文快照（上游 <c>renderContextSnapshot</c>）。</summary>
        /// <param name="session">可选的装配主体会话。</param>
        /// <returns>快照文本；没有生效的上下文时是空串。</returns>
        public string Snapshot(Session? session) => PromptRender.RenderContextSnapshot(Assembly(session));

        /// <summary>渲染系统提示词正文（上游 <c>renderPrompt</c>）。</summary>
        /// <param name="session">可选的装配主体会话。</param>
        /// <returns>提示词正文。</returns>
        public string PromptText(Session? session) => PromptRender.RenderPrompt(Assembly(session));
    }

    /// <summary>挂齐服务并返回装好的一套。</summary>
    /// <param name="defaultDirectory">部署后备目录；<see langword="null"/> 表示不写这一项。</param>
    /// <param name="includeRuntimeContext">是否允许可选运行时上下文（<c>false</c> 触发 required 过滤）。</param>
    /// <returns>装好的一套服务。</returns>
    public static async Task<Stack> MountAsync(
        string? defaultDirectory = Fallback,
        bool includeRuntimeContext = true,
        IFileSystem? fileSystem = null,
        Action<Context>? beforeWorkingDirectory = null)
    {
        var ctx = new Context();
        // 有文件系统才挂装配期 ensure 钩子（C315）；不传时保持 §405 的只读贡献形状。
        if (fileSystem is not null)
        {
            ctx.Provide(WorkingDirectoryService.FileSystemServiceName, fileSystem);
        }

        var prompt = new PromptService(ctx, new SystemPromptConfig
        {
            IncludeRuntimeContext = includeRuntimeContext,
            IncludeHarnessIdentity = false,
        });

        await ctx.Plugin(SessionStore.Plugin).AwaitAsync();
        await ctx.Plugin(SessionProjectionRegistry.Plugin).AwaitAsync();

        // 先挂一个旁观监听器，才能分辨 working-directory 钩子的 prepend 有没有生效。
        beforeWorkingDirectory?.Invoke(ctx);

        var fiber = await ctx.Plugin(
            WorkingDirectoryService.Plugin,
            defaultDirectory is null ? Harness.NoConfig() : Harness.ConfigOf(defaultDirectory)).AwaitAsync();

        return new Stack(
            ctx,
            Assert.IsType<SessionStore>(ctx.Get<SessionStore>(SessionStore.ServiceName)),
            Assert.IsType<SessionProjectionRegistry>(
                ctx.Get<SessionProjectionRegistry>(SessionProjectionRegistry.ServiceName)),
            Assert.IsType<WorkingDirectoryService>(
                ctx.Get<WorkingDirectoryService>(WorkingDirectoryService.ServiceName)),
            Assert.IsType<PromptService>(ctx.Get<PromptService>(PromptService.ServiceName)),
            fiber);
    }
}
