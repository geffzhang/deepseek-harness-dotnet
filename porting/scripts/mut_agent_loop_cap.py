"""§421 定向变异：证明「装载期非法 maxParallelToolCalls」三条判据各自能红。

同套纪律：锚点唯一 / `--no-incremental` / `finally` 按原始字节还原 /
显式 LF 读写 / 跑整个 `Dsh.AgentLoop.Tests.exe`（522 条）/
`[FAIL]` 未映射全名计入 `extra`。

⚠️ 跨**两个**生产文件：`AgentLoopConfigSchema.cs`（声明式链与 ReadInt 守卫）、
   `AgentLoop.cs`（Plugin.Config 声明与 callback 里的 Provide）。
⚠️ 本片是**纯判据片**（`src` 0 改动），但变异必须落在被判的生产规则上：
   min / step / int32 守卫 / 声明式 Config / UnwrapVolatile / Provide。
   既有 519 条里 `AgentLoopConfigSchemaTests` 16 条单元判据、
   `AgentLoopConfigLoadTests` 4 条与 §420 的 5 条会被宽变异连带打红，
   按 §198 一律按实测补进 `expected`、**不收窄**。
⚠️ §252 偶发族：本片三轮定稿里**分别飘了三条不同判据**
   （`ConfiguredStartFailureEdgesTests...`、`AbortedFinishEntryChainTests...`、
   `FinishErrorTurnEndTests...`），全是 teardown／终态链竞态、与本片锚点无关。
   M4 变异状态连跑 5 次**全部只红稳定 3 条** ⇒ 三重证伪成立。
   ⇒ `UNSTABLE` 留痕之外，**每轮双跑 exe 取红单交集**，只保留两次都出现的
   稳定红单；不 A/B、不归因、不改判据、不收窄 `expected`。
   （记忆里的原话：「这个家族不出事的轮次也是随机的」「名单是人记的，家族不是」。）

⚠️ `expected` 由 `mut421_M*.log` 的 `[FAIL]` 全名**逐位自动生成**（§416 同款）：
   M2（把 step 改成 2）／M5（去掉声明式 Config）／M6（去掉 UnwrapVolatile）
   都会连带打红 `AgentLoopConfigSchemaTests` 的单元判据与既有装配判据，属**宽变异**，
   按实测收 `expected`、一条都不收窄、不冒充判别性证据。
   M1（min 改成 2）／M3（min 改成 0）／M4（放开 int32 守卫）是较窄的三条，
   分别只碰 min 档、min 档与 int32 边界。

用法：python porting/scripts/mut_agent_loop_cap.py
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {
    "schema": REPO / "src/Dsh.AgentLoop/AgentLoopConfigSchema.cs",
    "loop": REPO / "src/Dsh.AgentLoop/AgentLoop.cs",
}
PROJECT = REPO / "test/Dsh.AgentLoop.Tests/Dsh.AgentLoop.Tests.csproj"
EXE = REPO / "test/Dsh.AgentLoop.Tests/bin/Debug/net11.0/Dsh.AgentLoop.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

TESTS = {
    "T97": "AgentLoopConfigCapTests.InvalidGlobalCapsAreRejectedAtPluginLoadBeforeTheCallbackRuns",
    "T98": "AgentLoopConfigCapTests.ACapBeyondInt32IsRejectedInsideTheCallbackWithoutLeavingHalfState",
    "T99": "AgentLoopConfigCapTests.AFailedLoadLeavesNoGlobalStateAndTheSameContextCanRetry",
    "T88": "AgentLoopFactoryInjectionTests.OnePluginAssemblyProvidesBothServicesAndOccupiesTheFactorySlot",
    "T89": "AgentLoopFactoryInjectionTests.TheSixUpstreamInjectNamesAreDeclaredInOrderAndToolsIsAReadyGate",
    "T90": "AgentLoopFactoryInjectionTests.EachInjectedServiceIsAHardRequirementAndAllSixTogetherActivateTheCallback",
    "T91": "AgentLoopFactoryInjectionTests.TheDeclaredConfigRejectsBadInputBeforeTheCallbackWithoutLeavingHalfState",
    "T92": "AgentLoopFactoryInjectionTests.WithdrawingAnInjectedServiceUnloadsBothServicesAndReleasesTheFactorySlot",
    "T93": "AgentLoopConfigLoadTests.AnInvalidConfigIsRejectedDuringPluginLoadBeforeTheConstructorRuns",
    "T94": "AgentLoopConfigLoadTests.TheLoadedParallelCountReachesTheConstructorInBothShapes",
    "T95": "AgentLoopConfigLoadTests.LoadedAgentsKeepTheirIdentitiesAndOrder",
    "T96": "AgentLoopConfigLoadTests.TheLegacyConstructorKeepsItsExplicitConfigAndTheNewOverloadRequiresALoad",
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

CAP_CHAIN_MIN = (
    "            .Step(1)\n"
    "            .Min(1)\n"
    "            .Default(AgentLoopConfig.DefaultMaxParallelToolCalls)"
)
CAP_CHAIN_MIN_TWO = (
    "            .Step(1)\n"
    "            .Min(2)\n"
    "            .Default(AgentLoopConfig.DefaultMaxParallelToolCalls)"
)
CAP_CHAIN_MIN_ZERO = (
    "            .Step(1)\n"
    "            .Min(0)\n"
    "            .Default(AgentLoopConfig.DefaultMaxParallelToolCalls)"
)
CAP_CHAIN_STEP_TWO = (
    "            .Step(2)\n"
    "            .Min(1)\n"
    "            .Default(AgentLoopConfig.DefaultMaxParallelToolCalls)"
)
INT32_GUARD = "        if (number > int.MaxValue)"
INT32_GUARD_BAD = "        if (number > 9007199254740991d)"
SCHEMA_ARG = "        AgentLoopConfigSchema.Node);"
SCHEMA_ARG_BAD = "        null);"
UNWRAP = 'ReadInt(UnwrapVolatile(data["maxParallelToolCalls"]), "maxParallelToolCalls")'
UNWRAP_BAD = 'ReadInt(data["maxParallelToolCalls"], "maxParallelToolCalls")'
CONFIG_PROVIDE = "            ctx.Provide(ConfigServiceName, parsed);"
CONFIG_PROVIDE_BAD = "            GC.KeepAlive(parsed);"

# (label, file_key, anchor, replacement, expected)
MUTATIONS: list[tuple[str, str, str, str, set[str]]] = [
    ("M1", "schema", CAP_CHAIN_MIN, CAP_CHAIN_MIN_TWO, {"Dsh.AgentLoop.Tests.AgentLoopConfigSchemaTests.AFractionalParallelCountIsRejected", "Dsh.AgentLoop.Tests.AgentLoopConfigSchemaTests.AParallelCountBelowOneIsRejected", "T97"}),
    ("M2", "schema", CAP_CHAIN_MIN, CAP_CHAIN_STEP_TWO, {"Dsh.AgentLoop.Tests.AgentLoopConfigSchemaTests.AFractionalMaxTokensIsRejected", "Dsh.AgentLoop.Tests.AgentLoopConfigSchemaTests.AFractionalParallelCountIsRejected", "Dsh.AgentLoop.Tests.AgentLoopConfigSchemaTests.AFullAgentEntryIsMappedFieldByField", "Dsh.AgentLoop.Tests.AgentLoopConfigSchemaTests.AMissingAgentIdIsRejected", "Dsh.AgentLoop.Tests.AgentLoopConfigSchemaTests.AMissingAgentListFallsToAnEmptyOne", "Dsh.AgentLoop.Tests.AgentLoopConfigSchemaTests.AMissingParallelCountFallsToTheSchemaDefaultThroughTheVolatileWrap", "Dsh.AgentLoop.Tests.AgentLoopConfigSchemaTests.AnEmptyReasoningEffortIsRejected", "Dsh.AgentLoop.Tests.AgentLoopConfigSchemaTests.AnEmptyResumeIdIsAcceptedByTheSchema", "Dsh.AgentLoop.Tests.AgentLoopConfigSchemaTests.AnEmptySessionIdIsRejectedBeforeTheConstructorSeesIt", "Dsh.AgentLoop.Tests.AgentLoopConfigSchemaTests.AnExplicitParallelCountIsAcceptedAndUnwrapped", "Dsh.AgentLoop.Tests.AgentLoopConfigSchemaTests.MaxTokensAboveItsCeilingIsRejected", "Dsh.AgentLoop.Tests.AgentLoopConfigSchemaTests.MaxTokensBeyondInt32RangeIsRejectedAtTheParseEntry", "Dsh.AgentLoop.Tests.AgentLoopConfigSchemaTests.TheSchemaLayerAcceptsTheLargestSafeIntegerForMaxTokens", "T88", "T89", "T90", "T91", "T92", "T93", "T94", "T95", "T97", "T98", "T99"}),
    ("M3", "schema", CAP_CHAIN_MIN, CAP_CHAIN_MIN_ZERO, {"Dsh.AgentLoop.Tests.AgentLoopConfigSchemaTests.AParallelCountBelowOneIsRejected", "T97", "T99"}),
    ("M4", "schema", INT32_GUARD, INT32_GUARD_BAD, {"Dsh.AgentLoop.Tests.AgentLoopConfigSchemaTests.MaxTokensBeyondInt32RangeIsRejectedAtTheParseEntry", "T98", "T99"}),
    ("M5", "loop", SCHEMA_ARG, SCHEMA_ARG_BAD, {"T88", "T89", "T90", "T91", "T92", "T93", "T94", "T95", "T96", "T97", "T98", "T99"}),
    ("M6", "schema", UNWRAP, UNWRAP_BAD, {"Dsh.AgentLoop.Tests.AgentLoopConfigSchemaTests.AFullAgentEntryIsMappedFieldByField", "Dsh.AgentLoop.Tests.AgentLoopConfigSchemaTests.AMissingAgentListFallsToAnEmptyOne", "Dsh.AgentLoop.Tests.AgentLoopConfigSchemaTests.AMissingParallelCountFallsToTheSchemaDefaultThroughTheVolatileWrap", "Dsh.AgentLoop.Tests.AgentLoopConfigSchemaTests.AnExplicitParallelCountIsAcceptedAndUnwrapped", "Dsh.AgentLoop.Tests.AgentLoopConfigSchemaTests.MaxTokensBeyondInt32RangeIsRejectedAtTheParseEntry", "T88", "T89", "T90", "T91", "T92", "T93", "T94", "T95", "T96", "T97", "T98", "T99"}),
    ("M7", "loop", CONFIG_PROVIDE, CONFIG_PROVIDE_BAD, {"T88", "T89", "T91", "T92", "T93", "T94", "T95", "T97", "T99"}),
]


# ⚠️ §422 对齐：新增 3 条装载后热更新真入口判据，宽变异按 §198
# 由实测 `[FAIL]` 红单逐位补进 expected，一条都不收窄。
COLLATERAL_429 = {
    'M2': {'Dsh.AgentLoop.Tests.EffectTreeEnumerationTests.ADeferredResumeNestsItsChildFiberUnderTheLabeledOwnerEffect'},
    'M5': {'Dsh.AgentLoop.Tests.EffectTreeEnumerationTests.ADeferredResumeNestsItsChildFiberUnderTheLabeledOwnerEffect'},
    'M6': {'Dsh.AgentLoop.Tests.EffectTreeEnumerationTests.ADeferredResumeNestsItsChildFiberUnderTheLabeledOwnerEffect'},
}

COLLATERAL_422 = {
    "M1": {'Dsh.AgentLoop.Tests.AgentLoopLiveCapTests.AVolatileCapUpdateChangesThePublishedBudgetWithoutReloadingTheLoop', 'Dsh.AgentLoop.Tests.AgentLoopLiveCapTests.InvalidCapUpdatesAreRejectedWithoutChangingTheLiveBudget'},
    "M2": {'Dsh.AgentLoop.Tests.AgentLoopLiveCapTests.ACapBeyondInt32IsRejectedOnTheLiveReadAndTheBudgetCanRecover', 'Dsh.AgentLoop.Tests.AgentLoopLiveCapTests.AVolatileCapUpdateChangesThePublishedBudgetWithoutReloadingTheLoop', 'Dsh.AgentLoop.Tests.AgentLoopLiveCapTests.InvalidCapUpdatesAreRejectedWithoutChangingTheLiveBudget'},
    "M3": {'Dsh.AgentLoop.Tests.AgentLoopLiveCapTests.InvalidCapUpdatesAreRejectedWithoutChangingTheLiveBudget'},
    "M4": {'Dsh.AgentLoop.Tests.AgentLoopLiveCapTests.ACapBeyondInt32IsRejectedOnTheLiveReadAndTheBudgetCanRecover'},
    "M5": {'Dsh.AgentLoop.Tests.AgentLoopLiveCapTests.ACapBeyondInt32IsRejectedOnTheLiveReadAndTheBudgetCanRecover', 'Dsh.AgentLoop.Tests.AgentLoopLiveCapTests.AVolatileCapUpdateChangesThePublishedBudgetWithoutReloadingTheLoop', 'Dsh.AgentLoop.Tests.AgentLoopLiveCapTests.InvalidCapUpdatesAreRejectedWithoutChangingTheLiveBudget'},
    "M6": {'Dsh.AgentLoop.Tests.AgentLoopLiveCapTests.ACapBeyondInt32IsRejectedOnTheLiveReadAndTheBudgetCanRecover', 'Dsh.AgentLoop.Tests.AgentLoopLiveCapTests.AVolatileCapUpdateChangesThePublishedBudgetWithoutReloadingTheLoop', 'Dsh.AgentLoop.Tests.AgentLoopLiveCapTests.InvalidCapUpdatesAreRejectedWithoutChangingTheLiveBudget'},
    "M7": {'Dsh.AgentLoop.Tests.AgentLoopLiveCapTests.ACapBeyondInt32IsRejectedOnTheLiveReadAndTheBudgetCanRecover', 'Dsh.AgentLoop.Tests.AgentLoopLiveCapTests.AVolatileCapUpdateChangesThePublishedBudgetWithoutReloadingTheLoop', 'Dsh.AgentLoop.Tests.AgentLoopLiveCapTests.InvalidCapUpdatesAreRejectedWithoutChangingTheLiveBudget'},
}



# ⚠️ §423 对齐：新增 3 条真代理活引用判据，宽变异按 §198
# 由实测 `[FAIL]` 红单逐位补进 expected，一条都不收窄。
COLLATERAL_423 = {
    "M1": {'Dsh.AgentLoop.Tests.AgentLoopLiveAgentCapTests.AFactoryCreatedAgentReadsTheLiveBudgetAfterAVolatileUpdate', 'Dsh.AgentLoop.Tests.AgentLoopLiveAgentCapTests.AgentsCreatedBeforeAndAfterAnUpdateShareTheSameStableReference', 'Dsh.AgentLoop.Tests.AgentLoopLiveAgentCapTests.AnInvalidCapUpdateChangesNoAgentsBudget'},
    "M2": {'Dsh.AgentLoop.Tests.AgentLoopLiveAgentCapTests.AFactoryCreatedAgentReadsTheLiveBudgetAfterAVolatileUpdate', 'Dsh.AgentLoop.Tests.AgentLoopLiveAgentCapTests.AgentsCreatedBeforeAndAfterAnUpdateShareTheSameStableReference', 'Dsh.AgentLoop.Tests.AgentLoopLiveAgentCapTests.AnInvalidCapUpdateChangesNoAgentsBudget'},
    "M3": {'Dsh.AgentLoop.Tests.AgentLoopLiveAgentCapTests.AnInvalidCapUpdateChangesNoAgentsBudget'},
    "M5": {'Dsh.AgentLoop.Tests.AgentLoopLiveAgentCapTests.AFactoryCreatedAgentReadsTheLiveBudgetAfterAVolatileUpdate', 'Dsh.AgentLoop.Tests.AgentLoopLiveAgentCapTests.AgentsCreatedBeforeAndAfterAnUpdateShareTheSameStableReference', 'Dsh.AgentLoop.Tests.AgentLoopLiveAgentCapTests.AnInvalidCapUpdateChangesNoAgentsBudget'},
    "M6": {'Dsh.AgentLoop.Tests.AgentLoopLiveAgentCapTests.AFactoryCreatedAgentReadsTheLiveBudgetAfterAVolatileUpdate', 'Dsh.AgentLoop.Tests.AgentLoopLiveAgentCapTests.AgentsCreatedBeforeAndAfterAnUpdateShareTheSameStableReference', 'Dsh.AgentLoop.Tests.AgentLoopLiveAgentCapTests.AnInvalidCapUpdateChangesNoAgentsBudget'},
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
            expected = (set(expected)
                        | COLLATERAL_422.get(label, set())
                        | COLLATERAL_423.get(label, set())
                        | COLLATERAL_429.get(label, set()))
            write(SOURCES[key], originals[key].replace(anchor, replacement, 1))
            try:
                build_code, build_out = build()
                if build_code != 0:
                    rows.append((label, expected, set(), "BUILD-FAIL"))
                    print(f"{label} BUILD-FAIL\n{build_out[-1200:]}")
                    continue
                run_code, output = run_all()
                (RAWS / f"mut421_{label}.log").write_text(output, encoding="utf-8")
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
