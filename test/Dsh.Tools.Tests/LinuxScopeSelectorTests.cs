using Dsh.Tools;

namespace Dsh.Tools.Tests;

/// <summary>
/// 一比一 <c>linux-scope-selector.spec.ts</c>：11 个 <c>it.each</c> 场景 ＋ 1 条观测次数判据。
/// </summary>
/// <remarks>
/// 宿主观测全部注入 ⇒ 本机是 Windows 也能逐条跑 Linux 场景，没有 <c>skipIf</c>。
/// </remarks>
public class LinuxScopeSelectorTests
{
    private const string Option = "--expand-environment=no";

    private sealed class World
    {
        public IReadOnlyList<string>? Probe { get; set; } = [Option];
        public string? Listener { get; set; } = "manager-1";
        public bool Confirm { get; set; } = true;
        public string? Launcher { get; set; } = "systemd-run-255";
    }

    private sealed class Observation : ILinuxScopeObservations
    {
        private readonly World _world;

        public Observation(World world) => _world = world;

        /// <summary>探测期间才发生的变化（在 probe 读返回值之后应用）。</summary>
        public Action? DuringProbe { get; set; }

        public int ProbeCount { get; private set; }

        public IReadOnlyList<string>? Probe()
        {
            ProbeCount += 1;
            var result = _world.Probe;
            DuringProbe?.Invoke();
            DuringProbe = null;
            return result;
        }

        public string? ManagerListener() => _world.Listener;
        public bool ConfirmManager() => _world.Confirm;
        public string? LauncherIdentity() => _world.Launcher;
    }

    /// <summary>与上游 <c>summary()</c> 逐字一致的线格式。</summary>
    private static string Summary(LinuxScopeDecision decision)
    {
        var probe = decision.Probe is { } trigger ? $" after {LinuxProbeTriggers.ToWire(trigger)}" : "";
        return decision is ScopeDecision scope
            ? $"scope[{string.Join(' ', scope.LiteralArgv)}]#{scope.Generation} {scope.Reason}{probe}"
            : $"fallback {((FallbackDecision)decision).Reason}{probe}";
    }

    // 用显式构造的步骤表，避免 C# 局部函数在 params 里的捕获顺序坑。
    private static (string[] Decisions, int Probes) RunScenario(
        World world,
        Func<Observation, LinuxScopeSelector, IEnumerable<Func<LinuxScopeSelector, string?>>> build)
    {
        var observe = new Observation(world);
        var selector = new LinuxScopeSelector(observe);
        var decisions = new List<string>();
        foreach (var step in build(observe, selector))
        {
            var result = step(selector);
            if (result is not null) decisions.Add(result);
        }
        return ([.. decisions], observe.ProbeCount);
    }

    // ── 11 个场景 ────────────────────────────────────────────────────────────

    /// <summary>场景 1：没有 manager——探测一次，之后不再探测。</summary>
    [Fact]
    public void NoUserManagerProbesOnceThenFallsBackWithoutProbing()
    {
        var world = new World { Probe = null, Listener = null, Confirm = false, Launcher = "systemd-run-245" };
        var (decisions, probes) = RunScenario(world, (_, s) => StepList(s,
            Launch, Launch, Launch));

        Assert.Equal(
            ["fallback probe-unavailable after first", "fallback no-listener", "fallback no-listener"],
            decisions);
        Assert.Equal(1, probes);
    }

    /// <summary>场景 2：systemd 254+——探测一次，之后每次启动确认 manager。</summary>
    [Fact]
    public void Systemd254AndLaterProbeOnceThenConfirmManagerPerLaunch()
    {
        var world = new World();
        var (decisions, probes) = RunScenario(world, (_, s) => StepList(s, Launch, Launch, Launch));

        Assert.Equal(
            [$"scope[{Option}]#1 probe-available after first",
             $"scope[{Option}]#1 manager-confirmed",
             $"scope[{Option}]#1 manager-confirmed"],
            decisions);
        Assert.Equal(1, probes);
    }

    /// <summary>场景 3：systemd 236-253——scope 启动不带扩展选项。</summary>
    [Fact]
    public void Systemd236To253ScopeLaunchesCarryNoExpansionOption()
    {
        var world = new World { Probe = [], Launcher = "systemd-run-249" };
        var (decisions, probes) = RunScenario(world, (_, s) => StepList(s, Launch, Launch));

        Assert.Equal(
            ["scope[]#1 probe-available after first", "scope[]#1 manager-confirmed"],
            decisions);
        Assert.Equal(1, probes);
    }

    /// <summary>场景 4：正面裁决下 manager 停了又回来——只在它不在时退回。</summary>
    [Fact]
    public void ManagerThatStopsAndReturnsFallsBackOnlyWhileGone()
    {
        var world = new World();
        var (decisions, probes) = RunScenario(world, (o, s) =>
        {
            o.DuringProbe = null;
            return StepList(s,
                Launch,
                sel => { world.Listener = null; world.Confirm = false; return null; },
                Launch, Launch,
                sel => { world.Listener = "manager-2"; world.Confirm = true; return null; },
                Launch);
        });

        Assert.Equal(
            [$"scope[{Option}]#1 probe-available after first",
             "fallback manager-unconfirmed",
             "fallback manager-unconfirmed",
             $"scope[{Option}]#1 manager-confirmed"],
            decisions);
        Assert.Equal(1, probes);
    }

    /// <summary>场景 5：第一次探测时卡住的 manager——直到新 manager 监听才重探。</summary>
    [Fact]
    public void ManagerHungAtFirstProbeIsNotProbedAgainUntilANewManagerListens()
    {
        var world = new World { Probe = null, Listener = "hung-manager", Confirm = false, Launcher = "absent" };
        var (decisions, probes) = RunScenario(world, (_, s) => StepList(s,
            Launch, Launch, Launch,
            sel => { world.Probe = [Option]; world.Listener = "manager-2"; world.Confirm = true; world.Launcher = "systemd-run-255"; return null; },
            Launch, Launch));

        Assert.Equal(
            ["fallback probe-unavailable after first",
             "fallback same-listener",
             "fallback same-listener",
             $"scope[{Option}]#2 probe-available after new-listener",
             $"scope[{Option}]#2 manager-confirmed"],
            decisions);
        Assert.Equal(2, probes);
    }

    /// <summary>场景 6：正面裁决下挂住的 manager——scope 没起来后重探；旧代数的失败要忽略。</summary>
    [Fact]
    public void ManagerHungUnderPositiveVerdictCostsOneProbeAfterScopeNeverStarts()
    {
        var world = new World { Listener = "hung-manager" };
        var (decisions, probes) = RunScenario(world, (_, s) => StepList(s,
            Launch, Launch,
            sel => { world.Probe = null; return null; },
            Launch,
            sel => { s.ScopeNotStarted(1); return null; },
            Launch,
            // 第二次从 generation 1 失败：已被 generation 2 的裁决取代 ⇒ 忽略。
            sel => { s.ScopeNotStarted(1); return null; },
            Launch,
            sel => { world.Listener = "manager-2"; world.Probe = [Option]; return null; },
            Launch));

        Assert.Equal(
            [$"scope[{Option}]#1 probe-available after first",
             $"scope[{Option}]#1 manager-confirmed",
             $"scope[{Option}]#1 manager-confirmed",
             "fallback probe-unavailable after scope-not-started",
             "fallback same-listener",
             $"scope[{Option}]#3 probe-available after new-listener"],
            decisions);
        Assert.Equal(3, probes);
    }

    /// <summary>场景 7：健康 manager 下 scope 没起来——重探并保住 scope。</summary>
    [Fact]
    public void ScopeThatNeverStartsUnderHealthyManagerProbesAgainAndKeepsScope()
    {
        var world = new World();
        var (decisions, probes) = RunScenario(world, (_, s) => StepList(s,
            Launch,
            sel => { s.ScopeNotStarted(1); return null; },
            Launch, Launch));

        Assert.Equal(
            [$"scope[{Option}]#1 probe-available after first",
             $"scope[{Option}]#2 probe-available after scope-not-started",
             $"scope[{Option}]#2 manager-confirmed"],
            decisions);
        Assert.Equal(2, probes);
    }

    /// <summary>场景 8：第一次探测失败后 manager 起来——不用重启就能用。</summary>
    [Fact]
    public void ManagerThatStartsAfterFailedFirstProbeIsUsedWithoutRestart()
    {
        var world = new World { Probe = null, Listener = null, Confirm = false, Launcher = "absent" };
        var (decisions, probes) = RunScenario(world, (_, s) => StepList(s,
            Launch, Launch,
            sel => { world.Probe = [Option]; world.Listener = "manager-1"; world.Confirm = true; world.Launcher = "systemd-run-255"; return null; },
            Launch, Launch));

        Assert.Equal(
            ["fallback probe-unavailable after first",
             "fallback no-listener",
             $"scope[{Option}]#2 probe-available after new-listener",
             $"scope[{Option}]#2 manager-confirmed"],
            decisions);
        Assert.Equal(2, probes);
    }

    /// <summary>场景 9：探测期间才起来的 manager 算新监听者（先读后探的顺序是判据）。</summary>
    [Fact]
    public void ManagerThatStartsDuringAFailedProbeCountsAsANewListener()
    {
        var world = new World { Probe = null, Listener = null, Confirm = false, Launcher = "absent" };
        var (decisions, probes) = RunScenario(world, (o, s) =>
        {
            o.DuringProbe = () =>
            {
                world.Probe = [Option];
                world.Listener = "manager-1";
                world.Confirm = true;
                world.Launcher = "systemd-run-255";
            };
            return StepList(s, Launch, Launch);
        });

        Assert.Equal(
            ["fallback probe-unavailable after first",
             $"scope[{Option}]#2 probe-available after new-listener"],
            decisions);
        Assert.Equal(2, probes);
    }

    /// <summary>场景 10：systemd-run 升级穿越 v254——重新探字面 argv 选项。</summary>
    [Fact]
    public void SystemdRunUpgradeAcrossV254ProbesLiteralArgvOptionsAgain()
    {
        var world = new World { Probe = [], Launcher = "systemd-run-253" };
        var (decisions, probes) = RunScenario(world, (_, s) => StepList(s,
            Launch, Launch,
            sel => { world.Probe = [Option]; world.Launcher = "systemd-run-258"; return null; },
            Launch, Launch));

        Assert.Equal(
            ["scope[]#1 probe-available after first",
             "scope[]#1 manager-confirmed",
             $"scope[{Option}]#2 probe-available after launcher-changed",
             $"scope[{Option}]#2 manager-confirmed"],
            decisions);
        Assert.Equal(2, probes);
    }

    /// <summary>场景 11：systemd-run 被移除——正面裁决变负面。</summary>
    [Fact]
    public void RemovedSystemdRunTurnsAPositiveVerdictNegative()
    {
        var world = new World();
        var (decisions, probes) = RunScenario(world, (_, s) => StepList(s,
            Launch,
            sel => { world.Probe = null; world.Launcher = null; return null; },
            Launch, Launch));

        Assert.Equal(
            [$"scope[{Option}]#1 probe-available after first",
             "fallback probe-unavailable after launcher-changed",
             "fallback same-listener"],
            decisions);
        Assert.Equal(2, probes);
    }

    // ── 第 12 条：观测次数 ───────────────────────────────────────────────────

    /// <summary>每个裁决只 consult 它需要的那几个观测。</summary>
    /// <remarks>
    /// 上游用 <c>vi.fn</c> 数调用次数；这里用计数器。四个断言各自对应一条分支：
    /// 负面裁决不 confirm、不重复 probe；正面裁决不重复读 listener、每次 confirm。
    /// </remarks>
    [Fact]
    public void ConsultsOnlyTheObservationsEachVerdictNeeds()
    {
        var counter = new CountingObservations();
        var selector = new LinuxScopeSelector(counter);

        selector.Select(); // 第一次：probe
        selector.Select(); // 仍然是负面裁决：不再 probe

        Assert.Equal(1, counter.ProbeCount);
        Assert.Equal(2, counter.ListenerCount);
        Assert.Equal(1, counter.LauncherCount);
        Assert.Equal(0, counter.ConfirmCount);

        counter.ProbeResult = [];
        counter.Listener = "manager-1";
        selector.Select(); // 探测成功：正面裁决
        counter.ListenerCount = 0;
        selector.Select(); // 正面裁决每次 confirm，但不读 listener

        Assert.Equal(0, counter.ListenerCount);
        Assert.Equal(1, counter.ConfirmCount);
    }

    // ── 辅助 ─────────────────────────────────────────────────────────────────

    private static Func<LinuxScopeSelector, string?> Launch => s => Summary(s.Select());

    private static IEnumerable<Func<LinuxScopeSelector, string?>> StepList(
        LinuxScopeSelector _, params Func<LinuxScopeSelector, string?>[] steps) => steps;

    private sealed class CountingObservations : ILinuxScopeObservations
    {
        public IReadOnlyList<string>? ProbeResult { get; set; }
        public string? Listener { get; set; }
        public bool Confirm { get; set; } = true;
        public string? Launcher { get; set; } = "systemd-run";

        public int ProbeCount { get; private set; }
        public int ListenerCount { get; set; }
        public int LauncherCount { get; private set; }
        public int ConfirmCount { get; private set; }

        public IReadOnlyList<string>? Probe() { ProbeCount += 1; return ProbeResult; }
        public string? ManagerListener() { ListenerCount += 1; return Listener; }
        public bool ConfirmManager() { ConfirmCount += 1; return Confirm; }
        public string? LauncherIdentity() { LauncherCount += 1; return Launcher; }
    }
}
