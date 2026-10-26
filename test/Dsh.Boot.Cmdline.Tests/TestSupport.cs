namespace Dsh.Boot.Cmdline.Tests;

using System.Globalization;
using Dsh.Cordis;

/// <summary>
/// <c>CmdlineInternals</c> 是进程级可变接缝，所以这一组不许与其他组并行。
/// </summary>
/// <remarks>
/// <b><c>DisableParallelization</c> 是必须的，不是保守。</b> 三个接缝（stdin / 输出 / 调度）
/// 都是静态的，xunit 默认按类并行——两个类同时换 <see cref="CmdlineInternals.Out"/>，
/// 症状是"断言里拿到别的用例写的那段文本"，而那看起来像产品 bug。
/// 只关这一组，不是关整个程序集：其余工程没这个约束。
/// </remarks>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class CmdlineInternalsCollection
{
    /// <summary>集合名。</summary>
    public const string Name = "cmdline-internals";
}

/// <summary>测试基类：换掉两个输出流、收集退出请求、用完还原接缝。</summary>
public abstract class CmdlineTestBase : IDisposable
{
    private readonly StringWriter _out = new();
    private readonly StringWriter _error = new();

    /// <summary>创建基类并接管两个输出流。</summary>
    protected CmdlineTestBase()
    {
        CmdlineInternals.Out = _out;
        CmdlineInternals.Error = _error;
    }

    /// <summary>被请求的退出码，按请求顺序。</summary>
    protected List<int> Exits { get; } = [];

    /// <summary>应用命令行的标准输出。</summary>
    protected string OutText => _out.ToString();

    /// <summary>应用命令行的标准错误。</summary>
    protected string ErrorText => _error.ToString();

    /// <summary>造一个启动器给的事实。</summary>
    /// <param name="args">内层参数。</param>
    /// <param name="ready">启动就绪信号。</param>
    /// <returns>宿主事实。</returns>
    protected CmdlineHost Host(IReadOnlyList<string> args, IAppReady? ready = null) =>
        new(args, code => Exits.Add(code), ready);

    /// <inheritdoc />
    public void Dispose()
    {
        CmdlineInternals.Reset();
        GC.SuppressFinalize(this);
    }
}

/// <summary>可控的 stdin：记订阅、可模拟 EOF、并替协议传输留一段缓冲。</summary>
/// <remarks>
/// <b>缓冲不是为了好看。</b> 上游要证明"绑定寿命不会把流打开"，本仓的接缝在类型上就读不了，
/// 所以那条判据换成更硬的一种：<b>EOF 之前到达的字节一个都没少</b>——
/// 事后由"传输"读走，读到的必须与写进去的一致。
/// </remarks>
internal sealed class FakeStdin : IAppStdin
{
    private readonly List<Action> _subscribers = [];

    /// <summary>当前挂着的监听器数量。</summary>
    public int Listeners => _subscribers.Count;

    /// <summary>被摘掉的次数（拆效应时应当加一）。</summary>
    public int Removals { get; private set; }

    /// <summary>协议传输尚未读走的字节。</summary>
    public MemoryStream Buffered { get; } = new();

    /// <inheritdoc />
    public bool ReadableEnded { get; set; }

    /// <inheritdoc />
    public void OnceEnd(Action listener) => _subscribers.Add(listener);

    /// <inheritdoc />
    public void OffEnd(Action listener)
    {
        Removals++;
        _subscribers.Remove(listener);
    }

    /// <summary>模拟 EOF：先摘监听器再调（`once` 的语义）。</summary>
    public void End()
    {
        ReadableEnded = true;
        foreach (var listener in _subscribers.ToArray())
        {
            _subscribers.Remove(listener);
            listener();
        }
    }

    /// <summary>模拟"同一个监听器被连报两次 EOF"的流。</summary>
    /// <remarks>
    /// <b>这个方法是给 `ended` 那道闸用的，而且必须存在。</b>
    /// <see cref="End"/> 先摘再调，第二次 EOF 根本到不了监听器——于是"不挡重复 EOF"这条
    /// 变异会全绿，看起来像产品有保护，其实是用例在测夹具的 <c>once</c> 语义（实测踩过）。
    /// </remarks>
    public void EndTwice()
    {
        ReadableEnded = true;
        foreach (var listener in _subscribers.ToArray())
        {
            listener();
            listener();
        }

        _subscribers.Clear();
    }
}

/// <summary>由用例自己决定什么时候"启动成功"。</summary>
/// <remarks>
/// <b>这个可控点才是 <c>AppReady</c> 存在的理由。</b> 用"立即就绪"的实现去测，
/// 就永远测不出"EOF 早于启动完成"时该等——而那正是这个服务要挡的那个竞态。
/// </remarks>
internal sealed class ControlledReady : IAppReady
{
    private readonly List<Action> _pending = [];

    /// <summary>还没跑、也没被取消的监听器数量。</summary>
    public int Pending => _pending.Count;

    /// <summary>被取消的次数。</summary>
    public int Cancelled { get; private set; }

    /// <summary>提交"启动成功"：把挂着的监听器全跑一遍。</summary>
    public void Commit()
    {
        foreach (var listener in _pending.ToArray())
        {
            _pending.Remove(listener);
            listener();
        }
    }

    /// <inheritdoc />
    public IDisposable OnReady(Action listener)
    {
        _pending.Add(listener);
        return new Canceller(this, listener);
    }

    private sealed class Canceller(ControlledReady owner, Action listener) : IDisposable
    {
        public void Dispose()
        {
            if (owner._pending.Remove(listener))
            {
                owner.Cancelled++;
            }
        }
    }
}

/// <summary>立即就绪：已经启动完成的应用。</summary>
internal sealed class ImmediateReady : IAppReady
{
    /// <inheritdoc />
    public IDisposable OnReady(Action listener)
    {
        listener();
        return new Noop();
    }

    private sealed class Noop : IDisposable
    {
        public void Dispose()
        {
        }
    }
}

/// <summary>可编排的应用命令行：用例提供解析体。</summary>
/// <remarks>
/// <b>为什么不写一个"迷你 commander"。</b> <see cref="IAppProgram"/> 是接缝，
/// 接缝这一侧的语义由实现方负责；本仓的测试要判的是 <c>Cmdline.Parse</c>
/// 对三种结局（跑动作 / 请求退出 / 真的抛）的处置，不是"帮我解析 --port"。
/// 所以每个用例自己写它要的那几行——比一个通用假解析器更清楚"这一条在测什么"。
/// </remarks>
internal sealed class TestProgram(string name, Action<IReadOnlyList<string>> body, bool hasAction = true)
    : IAppProgram
{
    /// <inheritdoc />
    public string Name => name;

    /// <inheritdoc />
    public bool HasAction => hasAction;

    /// <summary>被解析过几次。</summary>
    public int ParseCount { get; private set; }

    /// <summary>最后一次看到的参数（证明传下去的是宿主那份快照）。</summary>
    public IReadOnlyList<string>? Seen { get; private set; }

    /// <inheritdoc />
    public void Parse(IReadOnlyList<string> args)
    {
        ParseCount++;
        Seen = args;
        body(args);
    }
}

/// <summary>夹具应用：一个 <c>--port</c>，一个 <c>--help</c>，非数字的端口是用法错误。</summary>
/// <remarks>
/// 对应上游 spec 里的 <c>demoCommand()</c> + <c>resolveDemo</c>。<b>文本写到接缝上</b>
/// （<see cref="CmdlineInternals"/>）而不是控制台——这样"帮助文本有没有真的打出去"
/// 才能在用例里被逐字看到。
/// </remarks>
internal static class DemoApp
{
    /// <summary>程序名。</summary>
    public const string Name = "demo";

    /// <summary>那个应用的解析体。</summary>
    /// <param name="accepted">接受调用时拿到的端口（没给 <c>--port</c> 时为 <see langword="null"/>）。</param>
    /// <returns>可直接交给 <see cref="TestProgram"/> 的解析体。</returns>
    public static Action<IReadOnlyList<string>> Body(Action<int?> accepted) => args =>
    {
        if (args.Contains("--help", StringComparer.Ordinal))
        {
            CmdlineInternals.Out.WriteLine("Usage: demo [options]");
            throw new AppExitRequestedException(0);
        }

        int? port = null;
        for (var index = 0; index < args.Count; index++)
        {
            if (!string.Equals(args[index], "--port", StringComparison.Ordinal))
            {
                continue;
            }

            var text = index + 1 < args.Count ? args[index + 1] : null;
            if (text is null || text.Length == 0 || !text.All(char.IsAsciiDigit))
            {
                CmdlineInternals.Error.WriteLine($"error: --port must be a number, got \"{text}\"");
                throw new AppExitRequestedException(1);
            }

            port = int.Parse(text, CultureInfo.InvariantCulture);
            index++;
        }

        accepted(port);
    };
}
