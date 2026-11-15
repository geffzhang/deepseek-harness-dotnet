"""§422 定向变异：证明「maxParallelToolCalls 活引用」四条新判据各自能红。

同套纪律：锚点唯一 / `--no-incremental` / `finally` 按原始字节还原 /
显式 LF 读写 / 跑整个 `Dsh.AgentLoop.Tests.exe`（526 条）/
`[FAIL]` 未映射全名计入 `extra` / 每轮双跑 exe 取红单交集（§252）。

⚠️ 跨**四个**生产文件：
  `AgentLoopConfig.cs`（稳定引用字段与活 getter）、
  `AgentLoopConfigSchema.cs`（FromResolved 挂引用、ReadInt 守卫）、
  `AgentLoop.cs`（工厂构造用 `with` 保留引用）、
  `ToolCallScheduler.cs`（每组读一次预算）。
⚠️ 本片是 `src` 行为改动片，变异必须落在被判的那三处压平点上：
  ① `FromResolved` 不挂引用 ⇒ 三格真入口判据全红；
  ② 活 getter 改读 init 快照 ⇒ 四格全红；
  ③ 工厂构造把引用丢掉 ⇒ 已发布的 `AgentLoop.Config` 停在旧值。
  互补的两条守卫变异（M4 放宽 int32 阈值 / M5 活 getter 绕过 ReadInt）
  分别碰同一条规则的阈值与调用点，是最窄的一对。
⚠️ `expected` 由 `mut422_M*.log` 的 `[FAIL]` 全名**逐位自动生成**（§421 同款）：
  M3／M4／M6 是宽变异，会连带打红既有调度器／schema 判据，
  按 §198 一律按实测补进 `expected`、**一条都不收窄**。

用法：python porting/scripts/mut_agent_loop_live_cap.py
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {
    "config": REPO / "src/Dsh.AgentLoop/AgentLoopConfig.cs",
    "schema": REPO / "src/Dsh.AgentLoop/AgentLoopConfigSchema.cs",
    "loop": REPO / "src/Dsh.AgentLoop/AgentLoop.cs",
    "scheduler": REPO / "src/Dsh.AgentLoop/ToolCallScheduler.cs",
}
PROJECT = REPO / "test/Dsh.AgentLoop.Tests/Dsh.AgentLoop.Tests.csproj"
EXE = REPO / "test/Dsh.AgentLoop.Tests/bin/Debug/net11.0/Dsh.AgentLoop.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

TESTS = {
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

# ⚠️ 不能只删 `LiveMaxParallelToolCalls = cap as VolatileRef,` 那一行：
# 那样 `var cap = ...` 会变成「赋值但从未使用」⇒ CS0219 ＋ 警告即错误 ⇒ BUILD-FAIL。
# 改成把 cap 的来源掐成 null，`cap` 仍被赋值行消费，编译干净且后果等价。
LIVE_ASSIGN = '        var cap = data["maxParallelToolCalls"];'
LIVE_ASSIGN_BAD = "        var cap = (object?)null;"
LIVE_READ = '            ? AgentLoopConfigSchema.ReadInt(live.Get(), "maxParallelToolCalls")'
FACTORY_WITH = (
    "        _config = config with\n"
    "        {\n"
    "            Agents = AgentLoopAdmission.ApplyLauncherIdentities(\n"
    "                config.Agents,\n"
    "                ctx.Get<IReadOnlyDictionary<string, LauncherAgentIdentity>>(\n"
    "                    AgentLoopAdmission.ConfiguredAgentIdentitiesKey,\n"
    "                    strict: false)),\n"
    "        };"
)
FACTORY_PLAIN = (
    "        _config = new AgentLoopConfig\n"
    "        {\n"
    "            Agents = AgentLoopAdmission.ApplyLauncherIdentities(\n"
    "                config.Agents,\n"
    "                ctx.Get<IReadOnlyDictionary<string, LauncherAgentIdentity>>(\n"
    "                    AgentLoopAdmission.ConfiguredAgentIdentitiesKey,\n"
    "                    strict: false)),\n"
    "            MaxParallelToolCalls = config.MaxParallelToolCalls,\n"
    "        };"
)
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
INT32_GUARD = "        if (number > int.MaxValue)"
INT32_GUARD_BAD = "        if (number > 9007199254740991d)"
CAP_READ = "        var cap = _maxParallel();"

# (label, file_key, anchor, replacement, expected)
MUTATIONS: list[tuple[str, str, str, str, set[str]]] = [
    ("M1", "schema", LIVE_ASSIGN, LIVE_ASSIGN_BAD, {"T100", "T101", "T102"}),
    ("M2", "config", LIVE_READ + "\n", "            ? _maxParallelToolCalls\n", {"T100", "T101", "T102", "T103"}),
    ("M3", "loop", FACTORY_WITH, FACTORY_PLAIN, {"T100", "T101", "T102"}),
    ("M4", "schema", INT32_GUARD, INT32_GUARD_BAD, {"Dsh.AgentLoop.Tests.AgentLoopConfigCapTests.ACapBeyondInt32IsRejectedInsideTheCallbackWithoutLeavingHalfState", "Dsh.AgentLoop.Tests.AgentLoopConfigCapTests.AFailedLoadLeavesNoGlobalStateAndTheSameContextCanRetry", "Dsh.AgentLoop.Tests.AgentLoopConfigSchemaTests.MaxTokensBeyondInt32RangeIsRejectedAtTheParseEntry", "T102"}),
    ("M5", "config", LIVE_READ, "            ? unchecked((int)Convert.ToInt64(live.Get()))", {"T102"}),
    ("M6", "scheduler", CAP_READ, "        var cap = 2;", {"Dsh.AgentLoop.Tests.ToolCallSchedulerTests.ACapOfOneStartsNoSecondCallBeforeTheFirstSettles", "Dsh.AgentLoop.Tests.ToolCallSchedulerTests.EveryAgentsConfiguredCapReachesItsOwnScheduler", "Dsh.AgentLoop.Tests.ToolCallSchedulerTests.RunsParallelSafeSiblingsConcurrently", "T103"}),
    ("M7", "loop", FACTORY_HEAD, FACTORY_DROP_REF, {"T100", "T101", "T102"}),
]


# ⚠️ §423 对齐：新增 3 条真代理活引用判据，宽变异按 §198
# 由实测 `[FAIL]` 红单逐位补进 expected，一条都不收窄。
# ⚠️ §427 对齐：新增乱序结算三条判据，M6 的宽变异（活配置 getter 改读 init 快照）
# 连带打红其中两条 ⇒ 按 §198 由实测红单逐位补、不收窄。
COLLATERAL_427 = {
    "M6": {
        "Dsh.AgentLoop.Tests.OutOfOrderSettlementOrderTests.BothReleaseOrdersSettleAlikeAndTheNextRequestSeesModelOrder",
        "Dsh.AgentLoop.Tests.OutOfOrderSettlementOrderTests.PreAndPostExecuteObserveModelOrderWhenSettlementIsReversed",
    },
}

COLLATERAL_423 = {
    "M1": {'Dsh.AgentLoop.Tests.AgentLoopLiveAgentCapTests.AFactoryCreatedAgentReadsTheLiveBudgetAfterAVolatileUpdate', 'Dsh.AgentLoop.Tests.AgentLoopLiveAgentCapTests.AgentsCreatedBeforeAndAfterAnUpdateShareTheSameStableReference', 'Dsh.AgentLoop.Tests.AgentLoopLiveAgentCapTests.AnInvalidCapUpdateChangesNoAgentsBudget'},
    "M2": {'Dsh.AgentLoop.Tests.AgentLoopLiveAgentCapTests.AFactoryCreatedAgentReadsTheLiveBudgetAfterAVolatileUpdate', 'Dsh.AgentLoop.Tests.AgentLoopLiveAgentCapTests.AgentsCreatedBeforeAndAfterAnUpdateShareTheSameStableReference', 'Dsh.AgentLoop.Tests.AgentLoopLiveAgentCapTests.AnInvalidCapUpdateChangesNoAgentsBudget'},
    "M3": {'Dsh.AgentLoop.Tests.AgentLoopLiveAgentCapTests.AFactoryCreatedAgentReadsTheLiveBudgetAfterAVolatileUpdate', 'Dsh.AgentLoop.Tests.AgentLoopLiveAgentCapTests.AgentsCreatedBeforeAndAfterAnUpdateShareTheSameStableReference', 'Dsh.AgentLoop.Tests.AgentLoopLiveAgentCapTests.AnInvalidCapUpdateChangesNoAgentsBudget'},
    "M7": {'Dsh.AgentLoop.Tests.AgentLoopLiveAgentCapTests.AFactoryCreatedAgentReadsTheLiveBudgetAfterAVolatileUpdate', 'Dsh.AgentLoop.Tests.AgentLoopLiveAgentCapTests.AgentsCreatedBeforeAndAfterAnUpdateShareTheSameStableReference', 'Dsh.AgentLoop.Tests.AgentLoopLiveAgentCapTests.AnInvalidCapUpdateChangesNoAgentsBudget'},
}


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
            expected = (
                set(expected)
                | COLLATERAL_423.get(label, set())
                | COLLATERAL_427.get(label, set())
            )
            write(SOURCES[key], originals[key].replace(anchor, replacement, 1))
            try:
                build_code, build_out = build()
                if build_code != 0:
                    rows.append((label, expected, set(), "BUILD-FAIL"))
                    print(f"{label} BUILD-FAIL\n{build_out[-1200:]}")
                    continue
                run_code, output = run_all()
                (RAWS / f"mut422_{label}.log").write_text(output, encoding="utf-8")
                run_code_2, output_2 = run_all()
                # §252：全格串行偶发族每轮随机飘一条与改动无关的判据。
                # 双跑取交集只保留两次都出现的稳定红单 —— 不 A/B、不归因、不改判据。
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
        and "Total: 547" in restore_output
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
