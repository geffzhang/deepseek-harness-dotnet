namespace Dsh.Sdk;

using Dsh.AgentLoop;
using Dsh.Cordis;
using Dsh.Infra;
using Dsh.Session;
using Dsh.WorkingDirectory;

/// <summary>
/// 上游 <c>server.ts:270-273</c> <c>getWorkingDirectory</c> 里
/// 「<c>await this.ctx.workingDirectory.ensure(agent)</c>」那一格的**本仓可用半边**：
/// 按 SDK 会话 id 读出这个会话的有效记录目录。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 它是「读取」不是「ensure」。</b> 上游 <c>ensure</c> 还要
/// <c>ctx.fs.resolve/stat</c> 查存在性、必要时恢复到原始项目并提交一条耐久变更
/// （<c>working-directory/src/index.ts:134-152</c>）。本仓那四层输入缺口见 <c>N024</c>，
/// 所以这里只回答「投影状态里记着的目录是什么」，并把这个形状差如实登记在 <c>N026</c>；
/// 不把没检查过的磁盘路径冒充成 <c>ensure</c> 的结论。
/// </para>
/// <para>
/// <b>⚠️ 【§407】本接口证伪了 §401 的一句旧判断。</b> <c>N016</c> 的【§401 复核】写
/// 「<c>getWorkingDirectory</c>／<c>setWorkingDirectory</c> 经 <c>workingDirectoryAgent</c>
/// → <c>getOrCreateSession</c> → <c>openSession</c>，同一缺口」。逐格实测：上游的
/// <c>openSession</c> 只在**未知 id** 那一支被调用；对于一条**在场**会话，
/// <c>getOrCreateSession</c> 直接返回已有记录。本仓 §400 的
/// <see cref="AgentRegistrySessionDirectory"/> 已经能判「在场」，
/// <see cref="AgentRegistry.Get(Dsh.Session.SessionId)"/> 又能给出活代理，
/// 而 <c>IAgent : IPromptSubject</c> 直接暴露 <c>Session</c> ⇒
/// 「在场档」根本不需要 <c>openSession</c>。本片只落这一档；未知 id 仍按
/// <c>unknown SDK session</c> 拒绝（上游会创建会话），如实记为形状差。
/// </para>
/// <para>
/// <b>返回 <see langword="null"/> 表示「这一刻读不到」，不是「跳过校验」。</b>
/// 服务没挂载、或这条 id 没有活代理，都是上游真实存在的部署形态；handler 见到
/// <see langword="null"/> 仍 <b>fail-loud</b>，绝不返回 <c>{}</c> 冒充完成
/// （§394 的同款纪律）。接缝是**必填**的，宿主由
/// <see cref="SdkServer.CreateHandlers(Dsh.Cordis.Context, ISdkImageStore?)"/> 注入真实实现。
/// </para>
/// </remarks>
public interface ISdkWorkingDirectoryReader
{
    /// <summary>读一条 SDK 会话的有效记录目录。</summary>
    /// <param name="sessionId">线上的 <c>sessionId</c> 字符串。</param>
    /// <returns>绝对目录；服务或活代理缺席时为 <see langword="null"/>。</returns>
    string? Read(string sessionId);
}

/// <summary>
/// 改一条 SDK 会话的工作目录（上游 <c>workingDirectory.set(agent, path)</c> 的宿主接缝）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 与 <see cref="ISdkWorkingDirectoryReader"/> 分开，不复用。</b> 读不碰文件系统，
/// 写要判"这个目录存不存在"——把两者塞进一个接口会让每个只读的装配点都被迫提供文件系统。
/// </para>
/// <para>
/// <b>⚠️ 失败用异常表达，不用返回值。</b> 上游 <c>set</c> 在"空路径"与"不是目录"时抛；
/// 折成一个 <c>null</c> 返回值会让调用方分不清"没改"与"改不了"。
/// </para>
/// </remarks>
public interface ISdkWorkingDirectoryWriter
{
    /// <summary>
    /// 把会话的工作目录改到 <paramref name="path"/>。
    /// </summary>
    /// <param name="sessionId">线上的 `sessionId` 字符串。</param>
    /// <param name="path">绝对路径，或相对于当前目录的路径。</param>
    /// <returns>提交之后的绝对目录。</returns>
    /// <exception cref="InvalidOperationException">会话不在场，或目标不是已存在的目录。</exception>
    /// <exception cref="ArgumentException"><paramref name="path"/> 为空。</exception>
    string Write(string sessionId, string path);
}

/// <summary>
/// 生产实现：不另造平行表，从宿主已有的 <c>agents</c> 服务取活代理，
/// 交给 <see cref="WorkingDirectoryService.Get"/> 读投影状态。
/// </summary>
/// <remarks>
/// <para>
/// <b>每次 <c>Read</c> 当场查表，不缓存。</b> 与 §396 的 <c>SdkLlmRouteValidator</c>、
/// §400 的 <see cref="AgentRegistrySessionDirectory"/> 同一条理由：活代理可能被卸载、
/// 服务可能晚挂载，缓存会让「晚挂载的正对照」永远绿。
/// </para>
/// <para>
/// <b>目录来自 <see cref="WorkingDirectoryService.Get"/>，不是会话头。</b>
/// 会话头里的 <c>cwd</c> 是**原始项目目录**，会一直保留；有效目录由
/// <c>workingDirectory</c> 投影单元折 <c>working-directory/change</c> 得到（§404）。
/// 用头会漏掉所有已提交的目录变更。
/// </para>
/// </remarks>
public sealed class AgentRegistryWorkingDirectoryReader : ISdkWorkingDirectoryReader
{
    private readonly Context _ctx;

    /// <summary>绑定宿主上下文。</summary>
    /// <param name="ctx">能读到 <c>agents</c> 与 <c>workingDirectory</c> 服务的上下文。</param>
    public AgentRegistryWorkingDirectoryReader(Context ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        _ctx = ctx;
    }

    /// <inheritdoc />
    public string? Read(string sessionId)
    {
        ArgumentNullException.ThrowIfNull(sessionId);

        var agent = _ctx.Get<AgentRegistry>(AgentRegistry.ServiceName, strict: false)
            ?.Get(new SessionId(sessionId));
        if (agent is null)
        {
            return null;
        }

        var directories = _ctx.Get<WorkingDirectoryService>(
            WorkingDirectoryService.ServiceName, strict: false);
        return directories?.Get(agent.Session);
    }
}

/// <summary>
/// 生产实现：把「改目录」交给 <see cref="WorkingDirectoryService.Set"/>，
/// 代理从 <see cref="AgentRegistry"/> 取。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 通知走 <c>agent.Followup</c>，与上游 <c>createUserMessage</c> + <c>followup</c> 同一条路。</b>
/// 上游在 <c>commit</c> 里造一条 <c>source: working-directory</c> 的用户消息投进代理；
/// 本仓没有那个消息源常量，所以只投一条文本消息——**形状差记在 <c>N028</c>**，
/// 但"目录变了要告诉模型"这件事保住了。
/// </para>
/// <para>
/// <b>⚠️ 文件系统缺席时明确拒绝。</b> 没有它就没法判"这个目录存不存在"，
/// 而硬猜一个"存在"会让后续每一步都在一个可能不存在的地方工作。
/// </para>
/// </remarks>
public sealed class AgentRegistryWorkingDirectoryWriter : ISdkWorkingDirectoryWriter
{
    private readonly Context _ctx;

    /// <summary>绑定宿主上下文。</summary>
    /// <param name="ctx">能读到 `agents`、`workingDirectory` 与 `files` 的上下文。</param>
    public AgentRegistryWorkingDirectoryWriter(Context ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        _ctx = ctx;
    }

    /// <inheritdoc />
    public string Write(string sessionId, string path)
    {
        ArgumentNullException.ThrowIfNull(sessionId);

        var agent = _ctx.Get<AgentRegistry>(AgentRegistry.ServiceName, strict: false)
            ?.Get(new SessionId(sessionId))
            ?? throw new InvalidOperationException("unknown SDK session: " + sessionId);

        var directories = _ctx.Get<WorkingDirectoryService>(
            WorkingDirectoryService.ServiceName, strict: false)
            ?? throw new InvalidOperationException(
                "working-directory set requires a workingDirectory service");

        var files = _ctx.Get<IFileSystem>(FileSystemServiceName, strict: false)
            ?? throw new InvalidOperationException(
                "working-directory set requires a file system");

        return directories.Set(
            agent.Session,
            path,
            files,
            notice => agent.Followup(new Dsh.Ai.UserMessage(
                new Dsh.Ai.MessageId("cwd-" + Guid.NewGuid().ToString("N")),
                [new Dsh.Ai.TextBlock(notice)],
                Dsh.Ai.UserMessageSource.Instance)));
    }

    /// <summary>`files` 这个服务的注册名。</summary>
    /// <remarks>
    /// <b>⚠️ 写死成字面量而不是引用 <c>PhysicalFileSystem</c> 的常量。</b>
    /// 服务名是**线上契约**的一部分，与实现类型无关；引用实现会让"换一个文件系统"
    /// 顺带改变服务名。
    /// </remarks>
    public const string FileSystemServiceName = "files";
}

