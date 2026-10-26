namespace Dsh.Boot.Cmdline;

/// <summary>调用带进来的内层参数：启动器自己的选项之后的一切，逐字、按 argv 顺序。</summary>
/// <remarks>
/// <b>只读是契约，不是习惯。</b> 上游在 <see cref="CmdlineHost"/> 提供时就把数组
/// <c>Object.freeze</c> 掉一份拷贝，之后所有解析器共享同一个快照——
/// 所以"一个解析器改了参数会影响另一个"这件事在类型上不可能发生。
/// 本仓用 <see cref="Array.AsReadOnly{T}"/> 表达同一件事：调用方拿不到可写的数组，
/// 而快照与宿主自己后续改它的那份列表无关。
/// </remarks>
public interface ICmdlineArgs
{
    /// <summary>读内层参数。</summary>
    /// <returns>按 argv 顺序；调用没带参数时是空列表。</returns>
    IReadOnlyList<string> Get();
}

/// <summary>请求进程退出的有界出口（启动器接到它自己的关停控制器上）。</summary>
/// <param name="code">进程退出码。</param>
/// <remarks>
/// <b>是委托而不是 <c>Environment.Exit</c>。</b> 上游的 <c>AppExit</c> 同样是"请求"：
/// 树要被拆除、监听器要被摘掉，然后才真的退。直接调 <c>Environment.Exit</c> 会跳过拆除，
/// 症状是"退出码对、日志少尾巴"。
/// </remarks>
public delegate void AppExit(int code);

/// <summary>启动成功的信号，由启动器持有。</summary>
/// <remarks>
/// <b>它存在是为了让"启动中失败"压得过"外部让停"。</b> EOF 可能比启动完成先到；
/// 若那时直接退出，一次正在失败的启动就会被改写成"正常退出 0"。
/// 所以监听器只在<b>启动成功提交之后</b>才跑——失败或被外部掐掉的启动永不调用它。
/// </remarks>
public interface IAppReady
{
    /// <summary>在启动成功提交之后跑一次监听器。</summary>
    /// <param name="listener">只允许在成功启动之后开始的工作。</param>
    /// <returns>取消一个尚未执行的监听器。</returns>
    IDisposable OnReady(Action listener);
}

/// <summary>三个 cordis 服务名。</summary>
/// <remarks>
/// <b>写成常量而不是散在调用点。</b> 这三个名字是"启动器与应用的契约"，
/// 拼错一个字的症状是"服务永远读不到"，而读不到在非 strict 模式下只是 <see langword="null"/>。
/// </remarks>
public static class CmdlineServices
{
    /// <summary>内层参数（{@link ICmdlineArgs}）。</summary>
    public const string Args = "cmdlineArgs";

    /// <summary>有界退出请求（{@link AppExit}）。</summary>
    public const string Exit = "appExit";

    /// <summary>启动成功信号（{@link IAppReady}）。</summary>
    public const string Ready = "appReady";
}

/// <summary>应用可从启动器拿到的那几件事。</summary>
/// <param name="Args">调用带进来的内层参数，按 argv 顺序。</param>
/// <param name="Exit">有界退出请求。</param>
/// <param name="Ready">启动成功信号；嵌入宿主没有 stdio 应用时可以为空。</param>
/// <remarks>
/// <b><paramref name="Ready"/> 可以为空，<paramref name="Args"/> 与 <paramref name="Exit"/> 不行。</b>
/// 上游对这三者的态度就是不对称的：没有命令行参数的嵌入宿主提供空列表，而那仍然是一个"命令行"；
/// 但没有 stdio 应用就没有"就绪"可言，于是那个服务根本不提供（而不是提供一个空的）。
/// 这条不对称在 <c>ExitOnStdinEnd</c> 那里显形：它要求两者都在，缺任一个就抛。
/// </remarks>
public sealed record CmdlineHost(IReadOnlyList<string> Args, AppExit Exit, IAppReady? Ready = null);

/// <summary>参数快照：构造时复制，对外只读。</summary>
/// <remarks>
/// 返回 <see cref="Array.AsReadOnly{T}"/> 而不是 <c>string[]</c>：数组即使包成
/// <see cref="IReadOnlyList{T}"/> 也能被转型回去改，而"拿到只读视图就改不了"是这条契约的全部意义。
/// </remarks>
internal sealed class CmdlineArgsSnapshot : ICmdlineArgs
{
    private readonly IReadOnlyList<string> _snapshot;

    /// <summary>创建快照。</summary>
    /// <param name="args">要复制的参数。</param>
    internal CmdlineArgsSnapshot(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);

        var copy = new string[args.Count];
        for (var index = 0; index < args.Count; index++)
        {
            copy[index] = args[index];
        }

        _snapshot = Array.AsReadOnly(copy);
    }

    /// <inheritdoc />
    public IReadOnlyList<string> Get() => _snapshot;
}
