namespace Dsh.WorkingDirectory;

using System.Text.Json;
using System.Text.Json.Nodes;

using Dsh.Cordis;
using Dsh.Session;
using Dsh.Session.Format;
using Dsh.Session.Projection;

/// <summary>
/// 会话工作目录的家（上游 <c>ctx.workingDirectory</c>）：部署级后备目录 ＋
/// 在构造期把 <c>workingDirectory</c> 投影单元真正注册进 <c>sessionProjections</c>。
/// </summary>
/// <remarks>
/// <para>
/// <b>本片只落服务骨架，不落业务操作。</b> 上游 <c>WorkingDirectoryService</c> 的
/// <c>ensure</c>／<c>set</c>／<c>system-prompt/assemble</c>／切换通知都要
/// <c>ctx.fs.resolve/stat/processPath</c>、<c>working-directory</c> 消息源与逐会话串行器
/// （<c>index.ts:97-222</c>），本仓一个都没有（<c>N024</c>）。这里开口子的只有两格：
/// <see cref="DefaultDirectory"/> 与 <see cref="Get"/>，加上构造期那次 <c>Register</c>。
/// </para>
/// <para>
/// <b>⚠️ 刻意不实现 <c>IWorkingDirectorySeam</c>。</b> 那个接缝的签名是
/// <c>EnsureAsync(object agent, AbortSignal signal)</c>，<c>agent</c> 在工具层只被当作
/// <b>作用域键</b>，服务拿不到它对应的 <c>Session</c>；而 <c>ensure</c> 的全部内容就是
/// "查目录存在、必要时恢复到原始项目并提交一条耐久变更"。现在硬接，只能返回一个
/// 没被检查过的默认目录 —— 那会让 <c>run_code</c> 的响亮失败（§208 三分支）
/// 静默变成一个看似正常的路径。迁移条件写在 <c>N024</c>。
/// </para>
/// <para>
/// <b>注册是一次 effect，而且 <c>caller</c> 必须是插件自己的上下文。</b> 漏掉 <c>ctx</c>
/// 这一格，卸载工作目录插件之后 <c>workingDirectory</c> 这个键还会留在快照里，客户端会
/// 继续读到一个"能力已经不存在"的值（<c>C233</c> 的同款理由）。
/// </para>
/// </remarks>
public sealed class WorkingDirectoryService
{
    /// <summary>服务名（<c>ctx.get('workingDirectory')</c>），沿用上游字面量。</summary>
    public const string ServiceName = "workingDirectory";

    /// <summary>配置键（上游 <c>Config.defaultDirectory</c>）。</summary>
    public const string DefaultDirectoryKey = "defaultDirectory";

    /// <summary>相对部署默认的加载期拒绝文案（上游 <c>index.ts:78</c> 逐字）。</summary>
    public const string RelativeDefaultMessage =
        "working-directory: defaultDirectory must be absolute";

    /// <summary>配置里这一格不是字符串时的拒绝文案。</summary>
    public const string NonStringDefaultMessage =
        "working-directory: defaultDirectory must be a string";

    /// <summary>投影状态形状坏掉时的拒绝文案（schema 之外的一层保险）。</summary>
    public const string BadStateMessage =
        "working-directory projection state must be an absolute path string or null";

    /// <summary>投影注册表缺席时的加载期拒绝文案。</summary>
    public const string MissingProjectionsMessage =
        "working-directory requires the sessionProjections service; load SessionProjectionRegistry first";

    /// <summary>
    /// 作为 cordis 插件加载（上游 <c>static inject = ['fs', 'sessionProjections', 'systemPrompt']</c>
    /// 里本片只用到第二格）。
    /// </summary>
    /// <remarks>
    /// <b>配置校验整趟放在构造里，不挂 <c>Plugin.Config</c>。</b> §369 的实测教训：把
    /// <c>Node</c> 挂给内核会与 <c>Fiber.ResolveConfig</c> 的规范化撞上；这里配置只有一格
    /// 可选字符串，先由 <see cref="ParseDefaultDirectory"/> 读出来再进构造，坏值一样是在
    /// <c>AwaitAsync()</c> 的装载期抛出，而不是等到第一次读。
    /// </remarks>
    public static readonly Plugin Plugin = new(
        static (ctx, config) =>
        {
            _ = new WorkingDirectoryService(ctx, ParseDefaultDirectory(config));
            return Effect.None.Instance;
        },
        "working-directory",
        new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            [SessionProjectionRegistry.ServiceName] = null,
        });

    private readonly SessionProjectionRegistry _projections;

    /// <summary>构造服务、提供成 <c>workingDirectory</c>，并注册本域的投影单元。</summary>
    /// <param name="ctx">挂载上下文；服务与这次注册的生命周期都跟着它的 fiber。</param>
    /// <param name="defaultDirectory">部署级后备目录；缺省用进程当前目录。</param>
    /// <exception cref="ArgumentNullException"><paramref name="ctx"/> 为 <see langword="null"/>。</exception>
    /// <exception cref="InvalidOperationException">后备目录不是绝对路径，或投影注册表没装。</exception>
    /// <remarks>
    /// <b>顺序照抄上游 <c>constructor</c> 的前两格：先落定默认目录，再 <c>Provide</c>，最后注册。</b>
    /// 把注册挪到校验前面，一次坏配置会留下一个已经注册好的单元，撤销它就得靠 fiber 回滚，
    /// 而那条路径没有判据（<c>SandboxPolicyService</c> 的同款取舍）。
    /// </remarks>
    public WorkingDirectoryService(Context ctx, string? defaultDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(ctx);

        var directory = defaultDirectory ?? Environment.CurrentDirectory;
        if (!SessionFormatPaths.IsAbsolute(directory))
        {
            throw new InvalidOperationException(RelativeDefaultMessage);
        }

        DefaultDirectory = directory;

        // 服务自身跟着本插件的 fiber 卸载，句柄不需要留：cordis 的 Provide 已经把它登记成 effect。
        ctx.Provide(ServiceName, this);

        _projections = ctx.Get<SessionProjectionRegistry>(SessionProjectionRegistry.ServiceName)
            ?? throw new InvalidOperationException(MissingProjectionsMessage);

        _ = _projections.Register(WorkingDirectoryProjectionUnit.Instance, ctx);
    }

    /// <summary>没有会话原始项目目录时用的绝对后备根（上游 <c>readonly defaultDirectory</c>）。</summary>
    public string DefaultDirectory { get; }

    /// <summary>读这个会话的有效目录，不做文件系统 I/O（上游 <c>get(session)</c>）。</summary>
    /// <param name="session">要读的会话。</param>
    /// <returns>最后一条已记录的目录；没有记录时用 <see cref="DefaultDirectory"/>。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="session"/> 为 <see langword="null"/>。</exception>
    /// <exception cref="InvalidOperationException">投影状态不是绝对路径字符串。</exception>
    /// <remarks>
    /// <b><c>??</c> 在这一层，不在单元里。</b> 上游 <c>stateOf(...) ?? defaultDirectory</c>：
    /// 单元只回答"这个会话有没有被显式记录过"，部署默认是服务的层。键被卸载后
    /// <c>TryGetState</c> 返回 <see langword="false"/>，与"没记录"同样落回后备值 ——
    /// 上游 <c>stateOf</c> 在那里返回 <c>undefined</c>，后果一致。
    /// </remarks>
    public string Get(Session session)
    {
        ArgumentNullException.ThrowIfNull(session);

        if (!_projections.TryGetState(session, WorkingDirectoryProjectionUnit.ProjectionKey, out var state))
        {
            return DefaultDirectory;
        }

        if (state is null)
        {
            return DefaultDirectory;
        }

        if (state.GetValueKind() != JsonValueKind.String)
        {
            throw new InvalidOperationException(BadStateMessage);
        }

        return state.GetValue<string>();
    }

    /// <summary>把装载配置里那一格可选字符串读出来；键的"在不在"与值分开处理。</summary>
    /// <param name="config">原始配置。</param>
    /// <returns>写出来的后备目录；键缺席时是 <see langword="null"/>。</returns>
    /// <exception cref="InvalidOperationException">配置不是字典，或这一格不是字符串。</exception>
    private static string? ParseDefaultDirectory(object? config)
    {
        if (config is null)
        {
            return null;
        }

        if (config is not IReadOnlyDictionary<string, object?> fields)
        {
            throw new InvalidOperationException(NonStringDefaultMessage);
        }

        if (!fields.TryGetValue(DefaultDirectoryKey, out var value))
        {
            return null;
        }

        return value is string text
            ? text
            : throw new InvalidOperationException(NonStringDefaultMessage);
    }
}
