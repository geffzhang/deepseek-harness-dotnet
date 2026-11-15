"""§420 定向变异：证明「合成后的单个 AgentLoop.Plugin」判据各自能红。

同套纪律：锚点唯一 / `--no-incremental` / `finally` 按原始字节还原 /
显式 LF 读写 / 跑整个 `Dsh.AgentLoop.Tests.exe`（519 条）/
`[FAIL]` 未映射全名计入 `extra`。

⚠️ §419 的脚本随合成一并改写：旧锚点全落在被删掉的 `FactoryPlugin` 区块上。
   本片只改 `src/Dsh.AgentLoop/AgentLoop.cs`，每条变异都落在合成后的 `Plugin` 声明里。
⚠️ 判据编号：T88–T92 是 §420 重写后的一步装配五条；T93–T96 是
   `AgentLoopConfigLoadTests` 四条既有真入口判据（合成后夹具补了 tools、
   异常改 ValidationException、成功路径改读服务）。后者会作为稳定 collateral，
   按实测补进 expected、一条都不收窄。
⚠️ ★ M2（交换 inject 前两行）是最窄证据：依赖集合没变、就绪判定不受影响，
   只有「顺序也是判据」那一格抓得到。M4（把 FromResolved 换回 Parse）是
   §369/§420 探针那条 VolatileRef 挡门的生产级证据，属宽变异、按实测收。
⚠️ **§252 偶发族三重证伪**：第一轮 M5 多飘一条
   `ConfiguredStartFailureEdgesTests.SuppressesAConfiguredResumeFailureThatLandsAfterTeardown`；
   在 M5 变异状态下连跑 5 次 —— 3 次只红预期 6 条，另 2 次各飘**不同**判据
   （`RequestErrorActionShapeTests` 的两条），且失败都是 teardown/object-boundary 竞态、
   判据本身不引用 `AgentLoop.Plugin`。⇒ 列为 `UNSTABLE`、不计入判别性、
   不归因、不收窄 `expected`；全格串行里另见 `ReactLoopAgentTests` 同族一条，
   单跑该类 3 次全绿，一并留痕。

用法：python porting/scripts/mut_agent_loop_injection.py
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
}
PROJECT = REPO / "test/Dsh.AgentLoop.Tests/Dsh.AgentLoop.Tests.csproj"
EXE = REPO / "test/Dsh.AgentLoop.Tests/bin/Debug/net11.0/Dsh.AgentLoop.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

TESTS = {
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

# §252 三重证伪后的偶发族：不 A/B、不归因、不改判据，只在统计里剔除。
# 它们与本片所有变异落点无关，且每次飘的是不同判据。
UNSTABLE = {
    "Dsh.AgentLoop.Tests.ConfiguredStartFailureEdgesTests.SuppressesAConfiguredResumeFailureThatLandsAfterTeardown",
    "Dsh.AgentLoop.Tests.RequestErrorActionShapeTests.RetryAndNoRetryAreConcreteRecordsThatSurviveTheObjectBoundary",
    "Dsh.AgentLoop.Tests.RequestErrorActionShapeTests.TheWaterfallTurnsAbsenceAndWrongShapesIntoNamedErrors",
    "Dsh.AgentLoop.Tests.ReactLoopAgentTests.CancelWithoutKeepInboxClearsTheQueueAndDropsTheLatch",
}

TOOLS_LINE = "            [ToolRuntime.ServiceName] = null,"
ORDER_TWO = (
    "            [AgentRegistry.ServiceName] = null,\n"
    "            [SessionStore.ServiceName] = null,"
)
ORDER_TWO_BAD = (
    "            [SessionStore.ServiceName] = null,\n"
    "            [AgentRegistry.ServiceName] = null,"
)
CONFIG_SOURCE = "            var parsed = AgentLoopConfigSchema.FromResolved(config);"
CONFIG_SOURCE_BAD = "            var parsed = AgentLoopConfigSchema.Parse(config);"
CONFIG_PROVIDE = "            ctx.Provide(ConfigServiceName, parsed);"
CONFIG_PROVIDE_BAD = "            GC.KeepAlive(parsed);"
FACTORY_PROVIDE = "            ctx.Provide(ServiceName, loop);"
FACTORY_PROVIDE_BAD = "            GC.KeepAlive(loop);"
SESSIONS_READ = "            var sessions = ctx.Get<SessionStore>(SessionStore.ServiceName)"
SESSIONS_READ_BAD = "            var sessions = ctx.Get<SessionStore>(LlmRuntime.ServiceName)"
SCHEMA_ARG = "        AgentLoopConfigSchema.Node);"
SCHEMA_ARG_BAD = "        null);"

# (label, file_key, anchor, replacement, expected)
MUTATIONS: list[tuple[str, str, str, str, set[str]]] = [
    (
        # M1 删掉 tools 依赖：名字数组少一个、六格矩阵的 tools 档会激活、
        # 撤回 tools 不再卸载。
        "M1", "loop", TOOLS_LINE, "", {"T89", "T90", "T92"},
    ),
    (
        # M2 交换 inject 前两行：依赖集合不变、就绪不受影响，只有顺序断言红。★ 最窄。
        "M2", "loop", ORDER_TWO, ORDER_TWO_BAD, {"T89"},
    ),
    (
        # M3 去掉声明式 Config：坏配置不再由内核拦、raw 字典也不带 schema 缺省值。
        "M3", "loop", SCHEMA_ARG, SCHEMA_ARG_BAD,
        {"T88", "T89", "T90", "T91", "T92", "T93", "T94", "T95", "T96"},
    ),
    (
        # M4 把 FromResolved 换回 Parse：二次校验撞 VolatileRef（§369 挡门的生产级证据）。
        "M4", "loop", CONFIG_SOURCE, CONFIG_SOURCE_BAD,
        {"T88", "T89", "T90", "T91", "T92", "T93", "T94", "T95", "T96"},
    ),
    (
        # M5 不把工厂注册成服务。
        "M5", "loop", FACTORY_PROVIDE, FACTORY_PROVIDE_BAD,
        {"T88", "T89", "T91", "T92", "T94", "T96"},
    ),
    (
        # M6 不把规范化配置注册成服务。
        "M6", "loop", CONFIG_PROVIDE, CONFIG_PROVIDE_BAD,
        {"T88", "T89", "T91", "T92", "T93", "T94", "T95"},
    ),
    (
        # M7 把 sessions 从 llm 名下读：真装配档一律 fail-loud。
        "M7", "loop", SESSIONS_READ, SESSIONS_READ_BAD,
        {"T88", "T89", "T91", "T92", "T93", "T94", "T95", "T96"},
    ),
]


# ⚠️ §422 对齐：新增 3 条装载后热更新真入口判据，宽变异按 §198
# 由实测 `[FAIL]` 红单逐位补进 expected，一条都不收窄。
COLLATERAL_429 = {
    'M3': {'Dsh.AgentLoop.Tests.EffectTreeEnumerationTests.ADeferredResumeNestsItsChildFiberUnderTheLabeledOwnerEffect'},
    'M4': {'Dsh.AgentLoop.Tests.EffectTreeEnumerationTests.ADeferredResumeNestsItsChildFiberUnderTheLabeledOwnerEffect'},
    'M7': {'Dsh.AgentLoop.Tests.EffectTreeEnumerationTests.ADeferredResumeNestsItsChildFiberUnderTheLabeledOwnerEffect'},
}

COLLATERAL_422 = {
    "M3": {'Dsh.AgentLoop.Tests.AgentLoopConfigCapTests.ACapBeyondInt32IsRejectedInsideTheCallbackWithoutLeavingHalfState', 'Dsh.AgentLoop.Tests.AgentLoopConfigCapTests.AFailedLoadLeavesNoGlobalStateAndTheSameContextCanRetry', 'Dsh.AgentLoop.Tests.AgentLoopConfigCapTests.InvalidGlobalCapsAreRejectedAtPluginLoadBeforeTheCallbackRuns', 'Dsh.AgentLoop.Tests.AgentLoopLiveCapTests.ACapBeyondInt32IsRejectedOnTheLiveReadAndTheBudgetCanRecover', 'Dsh.AgentLoop.Tests.AgentLoopLiveCapTests.AVolatileCapUpdateChangesThePublishedBudgetWithoutReloadingTheLoop', 'Dsh.AgentLoop.Tests.AgentLoopLiveCapTests.InvalidCapUpdatesAreRejectedWithoutChangingTheLiveBudget'},
    "M4": {'Dsh.AgentLoop.Tests.AgentLoopConfigCapTests.ACapBeyondInt32IsRejectedInsideTheCallbackWithoutLeavingHalfState', 'Dsh.AgentLoop.Tests.AgentLoopConfigCapTests.AFailedLoadLeavesNoGlobalStateAndTheSameContextCanRetry', 'Dsh.AgentLoop.Tests.AgentLoopConfigCapTests.InvalidGlobalCapsAreRejectedAtPluginLoadBeforeTheCallbackRuns', 'Dsh.AgentLoop.Tests.AgentLoopLiveCapTests.ACapBeyondInt32IsRejectedOnTheLiveReadAndTheBudgetCanRecover', 'Dsh.AgentLoop.Tests.AgentLoopLiveCapTests.AVolatileCapUpdateChangesThePublishedBudgetWithoutReloadingTheLoop', 'Dsh.AgentLoop.Tests.AgentLoopLiveCapTests.InvalidCapUpdatesAreRejectedWithoutChangingTheLiveBudget'},
    "M5": {'Dsh.AgentLoop.Tests.AgentLoopConfigCapTests.ACapBeyondInt32IsRejectedInsideTheCallbackWithoutLeavingHalfState', 'Dsh.AgentLoop.Tests.AgentLoopConfigCapTests.AFailedLoadLeavesNoGlobalStateAndTheSameContextCanRetry', 'Dsh.AgentLoop.Tests.AgentLoopConfigCapTests.InvalidGlobalCapsAreRejectedAtPluginLoadBeforeTheCallbackRuns', 'Dsh.AgentLoop.Tests.AgentLoopLiveCapTests.ACapBeyondInt32IsRejectedOnTheLiveReadAndTheBudgetCanRecover', 'Dsh.AgentLoop.Tests.AgentLoopLiveCapTests.AVolatileCapUpdateChangesThePublishedBudgetWithoutReloadingTheLoop', 'Dsh.AgentLoop.Tests.AgentLoopLiveCapTests.InvalidCapUpdatesAreRejectedWithoutChangingTheLiveBudget'},
    "M6": {'Dsh.AgentLoop.Tests.AgentLoopConfigCapTests.AFailedLoadLeavesNoGlobalStateAndTheSameContextCanRetry', 'Dsh.AgentLoop.Tests.AgentLoopConfigCapTests.InvalidGlobalCapsAreRejectedAtPluginLoadBeforeTheCallbackRuns', 'Dsh.AgentLoop.Tests.AgentLoopLiveCapTests.ACapBeyondInt32IsRejectedOnTheLiveReadAndTheBudgetCanRecover', 'Dsh.AgentLoop.Tests.AgentLoopLiveCapTests.AVolatileCapUpdateChangesThePublishedBudgetWithoutReloadingTheLoop', 'Dsh.AgentLoop.Tests.AgentLoopLiveCapTests.InvalidCapUpdatesAreRejectedWithoutChangingTheLiveBudget'},
    "M7": {'Dsh.AgentLoop.Tests.AgentLoopConfigCapTests.ACapBeyondInt32IsRejectedInsideTheCallbackWithoutLeavingHalfState', 'Dsh.AgentLoop.Tests.AgentLoopConfigCapTests.AFailedLoadLeavesNoGlobalStateAndTheSameContextCanRetry', 'Dsh.AgentLoop.Tests.AgentLoopConfigCapTests.InvalidGlobalCapsAreRejectedAtPluginLoadBeforeTheCallbackRuns', 'Dsh.AgentLoop.Tests.AgentLoopLiveCapTests.ACapBeyondInt32IsRejectedOnTheLiveReadAndTheBudgetCanRecover', 'Dsh.AgentLoop.Tests.AgentLoopLiveCapTests.AVolatileCapUpdateChangesThePublishedBudgetWithoutReloadingTheLoop', 'Dsh.AgentLoop.Tests.AgentLoopLiveCapTests.InvalidCapUpdatesAreRejectedWithoutChangingTheLiveBudget'},
}



# ⚠️ §423 对齐：新增 3 条真代理活引用判据，宽变异按 §198
# 由实测 `[FAIL]` 红单逐位补进 expected，一条都不收窄。
COLLATERAL_423 = {
    "M3": {'Dsh.AgentLoop.Tests.AgentLoopLiveAgentCapTests.AFactoryCreatedAgentReadsTheLiveBudgetAfterAVolatileUpdate', 'Dsh.AgentLoop.Tests.AgentLoopLiveAgentCapTests.AgentsCreatedBeforeAndAfterAnUpdateShareTheSameStableReference', 'Dsh.AgentLoop.Tests.AgentLoopLiveAgentCapTests.AnInvalidCapUpdateChangesNoAgentsBudget'},
    "M4": {'Dsh.AgentLoop.Tests.AgentLoopLiveAgentCapTests.AFactoryCreatedAgentReadsTheLiveBudgetAfterAVolatileUpdate', 'Dsh.AgentLoop.Tests.AgentLoopLiveAgentCapTests.AgentsCreatedBeforeAndAfterAnUpdateShareTheSameStableReference', 'Dsh.AgentLoop.Tests.AgentLoopLiveAgentCapTests.AnInvalidCapUpdateChangesNoAgentsBudget'},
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
                (RAWS / f"mut420_{label}.log").write_text(output, encoding="utf-8")
                run_code_2, output_2 = run_all()
                # §261 自愈：§424 复跑里 M6 双跑的第二跑偶发挂住 120 秒 ⇒ TIMEOUT。
                # 只重跑一次，首次真实输出已另存；不是 A/B、不改判据、不收窄 expected。
                if run_code == -1 or run_code_2 == -1:
                    (RAWS / f"mut420_{label}_timeout1.log").write_text(
                        output + "\n=== SECOND RUN ===\n" + output_2, encoding="utf-8")
                    run_code, output = run_all()
                    run_code_2, output_2 = run_all()
                # §252／§421 沉淀：单跑名单永远追不上随机飘的判据，
                # 双跑取交集只保留两次都出现的稳定红单；不 A/B、不归因、不改判据。
                actual = reds(output) & reds(output_2)
                verdict = (
                    "TIMEOUT" if run_code == -1 or run_code_2 == -1
                    else "RED" if actual else "GREEN"
                )
                rows.append((label, expected, actual, verdict))
                print(f"{label} {verdict} expected={sorted(expected)} actual={sorted(actual)}")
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
    if not baseline_ok:
        print(restore_out[-1000:])
        print(restore_output[-1000:])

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
