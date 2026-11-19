namespace Dsh.Tools;

/// <summary>
/// 宿主对 Linux 原生 containment 的四项观测——真检查由运行时提供，判据把每一项脚本化。
/// </summary>
/// <remarks>
/// <b>⚠️ 注入缝是生产签名自带的，不是为测试后开的。</b> 上游把这个接口写在
/// <c>linux-scope-selector.ts</c> 里、注释明说「运行时提供真检查、测试脚本化它们」，
/// 本片照搬。这样一来状态机本身零平台依赖：本机是 Windows 也能逐条跑全部 Linux 场景。
/// </remarks>
public interface ILinuxScopeObservations
{
    /// <summary>跑一次深度 transient-scope 探测：能起 scope 时给字面 argv 选项，否则 <see langword="null"/>。</summary>
    IReadOnlyList<string>? Probe();

    /// <summary>认出在 user manager 私有 socket 上监听的进程；没人监听时为 <see langword="null"/>。</summary>
    string? ManagerListener();

    /// <summary>在一次正面裁决下、每次启动前确认 user manager 还在。</summary>
    bool ConfirmManager();

    /// <summary>认出 scope 启动解析到的 systemd-run 二进制；解析不到时为 <see langword="null"/>。</summary>
    string? LauncherIdentity();
}

/// <summary>让选择器去探测的那件事：第一次选择，或使上次裁决失效的变化。</summary>
public enum LinuxProbeTrigger
{
    /// <summary>第一次选择。</summary>
    First,
    /// <summary>一次 scope 启动后目标从未起来（bootstrap 没跑）。</summary>
    ScopeNotStarted,
    /// <summary>负面裁决下出现了新的监听者。</summary>
    NewListener,
    /// <summary>正面裁决下 systemd-run 变了。</summary>
    LauncherChanged,
}

/// <summary>
/// 把 <see cref="LinuxProbeTrigger"/> 投影成上游那几个逐字的线格式串（判据的 summary 要拼它）。
/// </summary>
public static class LinuxProbeTriggers
{
    /// <summary>线格式。</summary>
    public static string ToWire(LinuxProbeTrigger trigger) => trigger switch
    {
        LinuxProbeTrigger.First => "first",
        LinuxProbeTrigger.ScopeNotStarted => "scope-not-started",
        LinuxProbeTrigger.NewListener => "new-listener",
        LinuxProbeTrigger.LauncherChanged => "launcher-changed",
        _ => throw new ArgumentOutOfRangeException(nameof(trigger), trigger, "unknown probe trigger"),
    };
}

/// <summary>一次 containment 裁决，以及产生它的那条分支。</summary>
public abstract record LinuxScopeDecision
{
    /// <summary>触发这次探测的那件事；没有探测（复用已有裁决）时为 <see langword="null"/>。</summary>
    public abstract LinuxProbeTrigger? Probe { get; init; }

    /// <summary>裁决作出时的探测代数；传给 <see cref="LinuxScopeSelector.ScopeNotStarted"/> 用。</summary>
    public abstract int Generation { get; }
}

/// <summary>用 scope 跑。</summary>
public sealed record ScopeDecision : LinuxScopeDecision
{
    /// <summary>分支：探测发现支持，或正面裁决确认了 manager。</summary>
    public required string Reason { get; init; }

    /// <summary>探测给出的字面 argv 选项。</summary>
    public required IReadOnlyList<string> LiteralArgv { get; init; }

    /// <inheritdoc/>
    public required int GenerationValue { get; init; }

    /// <inheritdoc/>
    public override int Generation => GenerationValue;

    /// <inheritdoc/>
    public override LinuxProbeTrigger? Probe { get; init; }
}

/// <summary>退回普通启动。</summary>
public sealed record FallbackDecision : LinuxScopeDecision
{
    /// <summary>
    /// 分支：探测不支持、正面裁决没确认 manager、没有监听者、或监听者还是探测失败时那一个。
    /// </summary>
    public required string Reason { get; init; }

    /// <inheritdoc/>
    public override LinuxProbeTrigger? Probe { get; init; }

    // scope 决策才带 generation；这里给 0 只为满足基类，不参与任何判定。
    /// <inheritdoc/>
    public override int Generation => 0;
}

/// <summary>
/// provider 生命周期内的 Linux scope 选择：只在第一次、scope 启动却没起来、负面裁决下换了
/// manager、或正面裁决下 systemd-run 变了时重新探测；正面裁决每次选择都确认 manager。
/// </summary>
/// <remarks>
/// <b>选择是同步的，所以一次裁决对紧随其后的那次启动有效。</b> 注释里那句「Read before
/// probing」是判据里的一个独立场景：探测期间 manager 才起来的，要算**新监听者**——
/// 先把 listener 与 launcher 读出来，再探测，顺序不可换。
/// </remarks>
public sealed class LinuxScopeSelector
{
    private abstract record State;
    private sealed record Unprobed(LinuxProbeTrigger Trigger) : State;
    private sealed record Available(IReadOnlyList<string> LiteralArgv, string? Launcher) : State;
    private sealed record Unavailable(string? Listener) : State;

    private State _state = new Unprobed(LinuxProbeTrigger.First);
    private int _generation;

    /// <param name="observe">每次选择要consult的宿主观测。</param>
    public LinuxScopeSelector(ILinuxScopeObservations observe)
    {
        ArgumentNullException.ThrowIfNull(observe);
        _observe = observe;
    }

    private readonly ILinuxScopeObservations _observe;

    /// <summary>为一次符合条件的启动选 containment。</summary>
    public LinuxScopeDecision Select()
    {
        switch (_state)
        {
            case Unprobed unprobed:
                return Probe(unprobed.Trigger);

            case Available available:
                // launcher 变了才重探；否则每次选择都确认 manager。
                if (_observe.LauncherIdentity() != available.Launcher) return Probe(LinuxProbeTrigger.LauncherChanged);
                return _observe.ConfirmManager()
                    ? new ScopeDecision
                    {
                        Reason = "manager-confirmed",
                        LiteralArgv = available.LiteralArgv,
                        GenerationValue = _generation,
                        Probe = null,
                    }
                    : new FallbackDecision { Reason = "manager-unconfirmed", Probe = null };

            default:
                var unavailable = (Unavailable)_state;
                var listener = _observe.ManagerListener();
                if (listener is null) return new FallbackDecision { Reason = "no-listener", Probe = null };
                if (listener == unavailable.Listener) return new FallbackDecision { Reason = "same-listener", Probe = null };
                return Probe(LinuxProbeTrigger.NewListener);
        }
    }

    /// <summary>
    /// 记下一次在 <paramref name="generation"/> 代 scope 下启动、却在 bootstrap 前就退出的启动，
    /// 让下一次选择重探。已被更新的裁决取代的启动（代数不同）忽略。
    /// </summary>
    public void ScopeNotStarted(int generation)
    {
        if (generation == _generation) _state = new Unprobed(LinuxProbeTrigger.ScopeNotStarted);
    }

    private LinuxScopeDecision Probe(LinuxProbeTrigger trigger)
    {
        _generation += 1;
        // ⚠️ 先读这两个观测，再探测：探测期间才起来的 manager，要算"新监听者"。
        var listener = _observe.ManagerListener();
        var launcher = _observe.LauncherIdentity();
        var literalArgv = _observe.Probe();

        if (literalArgv is null)
        {
            _state = new Unavailable(listener);
            return new FallbackDecision { Reason = "probe-unavailable", Probe = trigger };
        }

        _state = new Available(literalArgv, launcher);
        return new ScopeDecision
        {
            Reason = "probe-available",
            LiteralArgv = literalArgv,
            GenerationValue = _generation,
            Probe = trigger,
        };
    }
}
