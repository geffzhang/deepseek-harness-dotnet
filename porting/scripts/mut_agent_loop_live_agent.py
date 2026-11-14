"""§423 定向变异：证明「真 ReactLoopAgent.Config 吃到活引用」三条判据各自能红。

同套纪律：锚点唯一 / `--no-incremental` / `finally` 按原始字节还原 /
显式 LF 读写 / 跑整个 `Dsh.AgentLoop.Tests.exe`（529 条）/
`[FAIL]` 未映射全名计入 `extra` / 每轮双跑 exe 取红单交集（§252）。

⚠️ 跨**四个**生产文件：
  `AgentLoop.cs`（工厂把 `_config` 交给真代理、`Config` 属性）、
  `ReactLoopAgent.cs`（`Config = config`）、
  `AgentLoopConfig.cs`（活 getter）、`AgentLoopConfigSchema.cs`（挂引用 / int32 守卫）。
⚠️ M1／M2／M3／M7 是四条**窄**变异：M1 碰「工厂→真代理传参」、
M2 碰「代理收下配置」、M3 与 M7 是「工厂 Config 属性」同一行的两个互补方向
（M3 返回 `with` 副本、M7 返回 `agentLoopConfig` 服务），都只红本片判据的
`Assert.Same` 或值断言。M4～M6 是 §422 同族宽变异，
按 §198 由实测红单逐位补进 `expected`、**一条都不收窄**。
⚠️ 首轮曾把 M7 设成「放宽 int32 守卫」：双跑第二跑撞 §252 偶发挂住 ⇒ TIMEOUT，
且那一条**不红本片三条判据**、与 M4–M6 完全同族 ⇒ 按 §198 换落点删条目，
不冒充判别性证据；另按 §261 给变异轮加一次 TIMEOUT 自愈重跑。
⚠️ §252 偶发族：本片首跑与连跑 5 次里分别飘了三条不同判据
（`UnrenderableFailureSettlementTests...`、`LateExtensionPointContainmentTests...`、
`FailedPathBoundaryRecoveryTests...`），全是 teardown／终态链竞态。
沿用 §421 沉淀的双跑取交集，不 A/B、不归因、不改判据、不扩名单。

用法：python porting/scripts/mut_agent_loop_live_agent.py
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {
    "loop": REPO / "src/Dsh.AgentLoop/AgentLoop.cs",
    "react": REPO / "src/Dsh.AgentLoop/ReactLoopAgent.cs",
    "config": REPO / "src/Dsh.AgentLoop/AgentLoopConfig.cs",
    "schema": REPO / "src/Dsh.AgentLoop/AgentLoopConfigSchema.cs",
}
PROJECT = REPO / "test/Dsh.AgentLoop.Tests/Dsh.AgentLoop.Tests.csproj"
EXE = REPO / "test/Dsh.AgentLoop.Tests/bin/Debug/net11.0/Dsh.AgentLoop.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

TESTS = {
    "T104": "AgentLoopLiveAgentCapTests.AFactoryCreatedAgentReadsTheLiveBudgetAfterAVolatileUpdate",
    "T105": "AgentLoopLiveAgentCapTests.AgentsCreatedBeforeAndAfterAnUpdateShareTheSameStableReference",
    "T106": "AgentLoopLiveAgentCapTests.AnInvalidCapUpdateChangesNoAgentsBudget",
    "T100": "AgentLoopLiveCapTests.AVolatileCapUpdateChangesThePublishedBudgetWithoutReloadingTheLoop",
    "T101": "AgentLoopLiveCapTests.InvalidCapUpdatesAreRejectedWithoutChangingTheLiveBudget",
    "T102": "AgentLoopLiveCapTests.ACapBeyondInt32IsRejectedOnTheLiveReadAndTheBudgetCanRecover",
    "T103": "ToolCallSchedulerTests.AVolatileBudgetChangeIsSampledByTheNextToolGroup",
}
BY_FULL = {"Dsh.AgentLoop.Tests." + name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(r"^\s+(Dsh\.AgentLoop\.Tests\.[A-Za-z0-9_.]+) \[FAIL\]", re.M)

UNSTABLE = {
    "Dsh.AgentLoop.Tests.ConfiguredStartFailureEdgesTests.SuppressesAConfiguredResumeFailureThatLandsAfterTeardown",
    "Dsh.AgentLoop.Tests.RequestErrorActionShapeTests.RetryAndNoRetryAreConcreteRecordsThatSurviveTheObjectBoundary",
    "Dsh.AgentLoop.Tests.RequestErrorActionShapeTests.TheWaterfallTurnsAbsenceAndWrongShapesIntoNamedErrors",
    "Dsh.AgentLoop.Tests.ReactLoopAgentTests.CancelWithoutKeepInboxClearsTheQueueAndDropsTheLatch",
    "Dsh.AgentLoop.Tests.AbortedFinishEntryChainTests.AnAdapterReportedAbortWithoutACancelledSignalEndsTheTurnAsACodedError",
}

HAND_OFF = (
    "                        _config,\n"
    "                        _llm,\n"
)
HAND_OFF_BAD = (
    "                        new AgentLoopConfig { MaxParallelToolCalls = _config.MaxParallelToolCalls },\n"
    "                        _llm,\n"
)
REACT_ASSIGN = "        Config = config;"
REACT_ASSIGN_BAD = "        Config = config with { LiveMaxParallelToolCalls = null };"
CONFIG_PROP = "    public AgentLoopConfig Config => _config;"
CONFIG_PROP_BAD = "    public AgentLoopConfig Config => _config with { Agents = _config.Agents };"
# 与 CONFIG_PROP_BAD 互补：不是造副本，而是把「已发布的另一份配置服务」当成工厂的 Config。
# 值断言仍绿（共享同一 VolatileRef），只有 `Assert.Same(loop.Config, agent.Config)` 会红。
CONFIG_PROP_SERVICE_BAD = "    public AgentLoopConfig Config => _ctx.Get<AgentLoopConfig>(ConfigServiceName)!;"
FACTORY_HEAD = (
    "        _config = config with\n"
    "        {\n"
    "            Agents = AgentLoopAdmission.ApplyLauncherIdentities("
)
FACTORY_DROP_REF = (
    "        _config = config with\n"
    "        {\n"
    "            LiveMaxParallelToolCalls = null,\n"
    "            Agents = AgentLoopAdmission.ApplyLauncherIdentities("
)
LIVE_READ = '            ? AgentLoopConfigSchema.ReadInt(live.Get(), "maxParallelToolCalls")'
LIVE_ASSIGN = "            LiveMaxParallelToolCalls = cap as VolatileRef,"

# (label, file_key, anchor, replacement, expected)
MUTATIONS: list[tuple[str, str, str, str, set[str]]] = [
    ("M1", "loop", HAND_OFF, HAND_OFF_BAD, {"T104", "T105", "T106"}),
    ("M2", "react", REACT_ASSIGN, REACT_ASSIGN_BAD, {"T104", "T105", "T106"}),
    ("M3", "loop", CONFIG_PROP, CONFIG_PROP_BAD, {"T104", "T105"}),
    ("M4", "loop", FACTORY_HEAD, FACTORY_DROP_REF, {"T100", "T101", "T102", "T104", "T105", "T106"}),
    ("M5", "config", LIVE_READ, "            ? _maxParallelToolCalls", {"T100", "T101", "T102", "T103", "T104", "T105", "T106"}),
    ("M6", "schema", LIVE_ASSIGN, "            LiveMaxParallelToolCalls = null,", {"T100", "T101", "T102", "T104", "T105", "T106"}),
    # M7 让 Loop.Config 改读 agentLoopConfig 服务；老构造（显式 7、没有装载服务）
    # 那条判据因此读到 null 而红 —— 稳定的真实后果，按 §198 只补不收窄。
    ("M7", "loop", CONFIG_PROP, CONFIG_PROP_SERVICE_BAD, {
        "T104", "T105",
        "Dsh.AgentLoop.Tests.AgentLoopConfigLoadTests.TheLegacyConstructorKeepsItsExplicitConfigAndTheNewOverloadRequiresALoad",
    }),
]


def build() -> tuple[int, str]:
    proc = subprocess.run(
        ["dotnet", "build", str(PROJECT), "--nologo", "--no-incremental"],
        cwd=str(REPO), capture_output=True, text=True,
        encoding="utf-8", errors="replace",
    )
    return proc.returncode, proc.stdout + proc.stderr


def run_all() -> tuple[int, str]:
    try:
        proc = subprocess.run(
            [str(EXE)], cwd=str(REPO), capture_output=True, text=True,
            encoding="utf-8", errors="replace", timeout=120,
        )
    except subprocess.TimeoutExpired:
        return -1, "TIMEOUT"
    return 0, proc.stdout + proc.stderr


def reds(output: str) -> set[str]:
    return {
        BY_FULL.get(full, full)
        for full in FAIL_RE.findall(output)
        if full not in UNSTABLE
    }


def read(path: Path) -> str:
    with path.open("r", encoding="utf-8", newline="") as handle:
        return handle.read()


def write(path: Path, text: str) -> None:
    with path.open("w", encoding="utf-8", newline="\n") as handle:
        handle.write(text)


def main() -> int:
    originals = {key: read(path) for key, path in SOURCES.items()}

    problems = 0
    for label, key, anchor, replacement, _ in MUTATIONS:
        count = originals[key].count(anchor)
        if count != 1:
            print(f"ANCHOR {label}: expected 1 hit in {key}, got {count}")
            problems += 1
        if anchor == replacement:
            print(f"NO-OP {label}")
            problems += 1
    if problems:
        print(f"ANCHOR CHECK problems={problems}")
        return 2

    rows: list[tuple[str, set[str], set[str], str]] = []
    try:
        for label, key, anchor, replacement, expected in MUTATIONS:
            write(SOURCES[key], originals[key].replace(anchor, replacement, 1))
            try:
                build_code, build_out = build()
                if build_code != 0:
                    rows.append((label, expected, set(), "BUILD-FAIL"))
                    print(f"{label} BUILD-FAIL\n{build_out[-1200:]}")
                    continue
                run_code, output = run_all()
                (RAWS / f"mut423_{label}.log").write_text(output, encoding="utf-8")
                run_code_2, output_2 = run_all()
                # §261 自愈：偶发挂住只重跑一次，首次真实输出已另存；
                # 不是 A/B、不改判据、不收窄 expected。
                if run_code == -1 or run_code_2 == -1:
                    (RAWS / f"mut423_{label}_timeout1.log").write_text(
                        output + "\n=== SECOND RUN ===\n" + output_2, encoding="utf-8")
                    run_code, output = run_all()
                    run_code_2, output_2 = run_all()
                # §252：双跑取交集只保留稳定红单 —— 不 A/B、不归因、不改判据。
                actual = reds(output) & reds(output_2)
                verdict = (
                    "TIMEOUT" if run_code == -1 or run_code_2 == -1
                    else "RED" if actual else "GREEN"
                )
                rows.append((label, expected, actual, verdict))
                print(f"{label} {verdict} actual={sorted(actual)}")
            finally:
                for restore_key, path in SOURCES.items():
                    write(path, originals[restore_key])
    finally:
        for restore_key, path in SOURCES.items():
            write(path, originals[restore_key])

    restore_code, restore_out = build()
    restore_run, restore_output = run_all() if restore_code == 0 else (1, "")
    _, restore_output_2 = run_all() if restore_code == 0 else (1, "")
    restore_reds = reds(restore_output) & reds(restore_output_2)
    baseline_ok = (
        restore_code == 0
        and restore_run == 0
        and not restore_reds
        and "Total: 532" in restore_output
    )
    print(f"RESTORE build={restore_code} run={restore_run} baseline_ok={baseline_ok}")

    print("\n=== VERDICT TABLE ===")
    all_discriminating = True
    red = green = other = 0
    for label, expected, actual, verdict in rows:
        missed = sorted(expected - actual)
        extra = sorted(actual - expected)
        ok = verdict == "RED" and not missed and not extra
        all_discriminating &= ok
        if ok:
            red += 1
        elif verdict == "GREEN":
            green += 1
        else:
            other += 1
        print(
            f"{label}: {verdict} expected={sorted(expected)} actual={sorted(actual)} "
            f"missed={missed} extra={extra} {'OK' if ok else 'NOT-DISCRIMINATING'}"
        )
    print(
        f"RED={red} GREEN={green} OTHER={other} "
        f"{'ALL DISCRIMINATING' if all_discriminating else 'NEEDS WORK'} "
        f"problems={problems} restore_ok={baseline_ok}"
    )
    return 0 if all_discriminating and baseline_ok and problems == 0 else 1


if __name__ == "__main__":
    sys.exit(main())
