"""§393 定向变异：证明「未初始化闸门」的三条判据各自能红。

同套纪律：锚点唯一 / `--no-incremental` / `finally` 按原始字节还原 /
显式 LF 读写 / 跑整个 `Dsh.Sdk.Tests.exe`（12 条）/ `[FAIL]` 未映射全名计入 `extra`。

⚠️ 【§394 时效标注】`Dsh.Sdk.Tests` 从 7 条涨到 **12 条**（新增
`SdkPromptContentTests` 五条），还原基线随之 `Total: 7` → `Total: 12`，
`TESTS` 同步扩到十二条。M6（闸门条件反向）会让五条新判据在初始化档一起红
（它们都先 `initialize`、再走 `SessionPromptAsync`），按 §198 逐条补进
`expected`；其余五条变异不碰准入层，expected 不变。

⚠️ 【§396 时效标注】六条 `SdkLlmRouteTests` 全在「失败的 initialize 之后」
   走 `session/prompt` 并逐字钉 `SDK server is not initialized` ⇒ M1/M2/M6
   （改消息／废闸门／条件反向）稳定连红 T41–T45，按 §198 逐条点名补 expected；
   M3/M4/M5 不碰这几条判据走的分支 ⇒ 不补。T40 不发 prompt ⇒ 全族绿。

⚠️ 变异目标是 `src/Dsh.Sdk/SdkInitializeHandler.cs`（单文件）。
⚠️ `expected` 里的 T26 是 §391 的既有判据（`UnimplementedHandlers...`）：
   §393 给它补了一次成功 initialize 的前置，于是「闸门在初始化档错误地抛」
   这一类变异会连它一起红 —— 按 §198 如实补进 `expected`，不冒充窄证据。

用法：python porting/scripts/mut_sdk_init_gate.py
"""

from __future__ import annotations

import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SRC = REPO / "src/Dsh.Sdk/SdkInitializeHandler.cs"
PROJECT = REPO / "test/Dsh.Sdk.Tests/Dsh.Sdk.Tests.csproj"
EXE = REPO / "test/Dsh.Sdk.Tests/bin/Debug/net11.0/Dsh.Sdk.Tests.exe"

TESTS = {
    "T23": "SdkInitializeHandlerTests.RejectsMalformedReasoningEffortAtTheWireBoundary",
    "T24": "SdkInitializeHandlerTests.RejectsInvalidMaxTokensAtTheWireBoundary",
    "T25": "SdkInitializeHandlerTests.ReturnsWireStableServerIdentityAndStoresTheResolvedRoute",
    "T26": "SdkInitializeHandlerTests.UnimplementedHandlersFailLoudlyInsteadOfSilentlySucceeding",
    "T27": "SdkInitializationGateTests.BeforeInitializationTheFiveGuardedMethodsAllFailWithTheUpstreamMessage",
    "T28": "SdkInitializationGateTests.AfterInitializationTheSameFiveMethodsReachTheNotImplementedBranch",
    "T29": "SdkInitializationGateTests.ShutdownIsExemptWhileTheFiveGuardedMethodsFlipBetweenBothDirections",
    "T30": "SdkPromptContentTests.AnImageFreePromptNeverTouchesTheAttachmentStore",
    "T31": "SdkPromptContentTests.InlineImagesAreDecodedIntoOneOrderedBatchWithCallerNames",
    "T32": "SdkPromptContentTests.NonCanonicalBase64IsRejectedBeforeAnyStoreCall",
    "T33": "SdkPromptContentTests.AnInlineImageWithNoAttachmentStoreUsesTheUpstreamMessage",
    "T34": "SdkPromptContentTests.AStoreFailureIsPropagatedWithoutWrapping",
    "T35": "SdkInitializeRouteTests.TheRouteValidatorReceivesEveryInitializeFieldBeforeTheSnapshot",
    "T36": "SdkInitializeRouteTests.AFailedRouteValidationRejectsWithoutWritingTheSnapshot",
    "T37": "SdkInitializeRouteTests.APromptAfterAFailedHandshakeStillHitsTheInitializationGate",
    "T38": "SdkInitializeRouteTests.AValidatorFailureIsPropagatedVerbatimFromBothSyncAndAsyncBoundaries",
    "T39": "SdkInitializeRouteTests.TheValidatorRunsExactlyOnceBeforeAnySnapshotIsWritten",
    "T40": "SdkLlmRouteTests.TheRealValidatorResolvesTheExactModelThroughTheHostEntry",
    "T41": "SdkLlmRouteTests.AnAbsentLlmServiceReportsNoAdapterAndFailsLoud",
    "T42": "SdkLlmRouteTests.AnUnregisteredProviderFailsWithTheUpstreamMessage",
    "T43": "SdkLlmRouteTests.AnUnavailableExactModelIsRejectedVerbatimThroughTheRealRuntime",
    "T44": "SdkLlmRouteTests.AnUnsupportedReasoningEffortIsRejectedByTheRealRuntime",
    "T45": "SdkLlmRouteTests.AMaxTokensBeyondTheCallConfigRangeFailsLoudBeforeAnyModelResolution",
    "T46": "SdkShutdownGateTests.ShutdownFlipsExactlyFourGuardedMethodsAndLeavesWaitUntouched",
    "T47": "SdkShutdownGateTests.TheInitializationGateStillWinsOverTheShutdownGate",
    "T48": "SdkShutdownGateTests.InitializeRemainsAvailableAfterShutdownWhileTheFourMethodsDoNot",
    "T49": "SdkShutdownGateTests.ASecondServerIsUnaffectedByAnotherOnesShutdown",
    "T50": "SdkWaitSessionTests.AnUnknownSessionIsRejectedWithTheUpstreamMessage",
    "T51": "SdkWaitSessionTests.AKnownSessionReachesTheNotImplementedBranchWithoutReturningAnEmptyResult",
    "T52": "SdkWaitSessionTests.WaitIsStillExemptFromTheShutdownGateButTheLookupStillRuns",
    "T53": "SdkWaitSessionTests.TheHostEntryWiresTheRegistryBackedDirectory",
    # 【§401】SdkResumeSessionTests 四条（31 → 35）。
    "T54": "SdkResumeSessionTests.AKnownSessionIsRejectedWithTheUpstreamAlreadyOpenMessage",
    "T55": "SdkResumeSessionTests.AnAbsentSessionReachesTheNotImplementedBranchWithoutReturningAnEmptyResult",
    "T56": "SdkResumeSessionTests.ResumeAndWaitReadTheSameDirectoryInOppositeDirections",
    "T57": "SdkResumeSessionTests.TheHostEntryWiresTheRegistryBackedDirectoryForResume",
}
# ⚠️ 【§395】TESTS 扩到 17 条（SdkInitializeRouteTests 五条），
# 还原基线 `Total: 12` → `Total: 17`；新增判据带来的稳定 collateral
# 按 §198 逐条点名补进各变异的 expected，不冒充窄证据。
# ⚠️ 【§396】TESTS 扩到 23 条（SdkLlmRouteTests 六条），还原基线
# `Total: 17` → `Total: 23`；新增判据带来的稳定 collateral 按 §198 逐条点名。
# ⚠️ 【§398】TESTS 扩到 27 条（SdkShutdownGateTests 四条），还原基线
# `Total: 23` → `Total: 27`；新增判据带来的稳定 collateral 按 §198 逐条点名。
# ⚠️ 【§400】TESTS 扩到 31 条（SdkWaitSessionTests 四条），还原基线
# `Total: 27` → `Total: 31`；新增判据带来的稳定 collateral 按 §198 逐条点名。
# 【§407】本工程的判据从 35 条扩到 40 条：新增的五条 get 判据登记为 T58–T62，
# 否则「§407 之前的变异顺带打红新判据」会被当成未映射的 `extra`（§198 判重数到格）。
TESTS.update({
    "T58": "SdkGetWorkingDirectoryTests.AnUnknownSessionIsRejectedBeforeTheReaderIsConsulted",
    "T59": "SdkGetWorkingDirectoryTests.AnInSessionReturnsTheUpstreamWireShapeAndStillFailsLoudWithoutAService",
    "T60": "SdkGetWorkingDirectoryTests.TheReaderIsConsultedOnEveryCallRatherThanCachedAtHandshake",
    "T61": "SdkGetWorkingDirectoryTests.OnlyTheGetMethodIsReroutedToTheNewReader",
    "T62": "SdkGetWorkingDirectoryTests.TheHostEntryWiresTheRegistryBackedReader",
})
# 【§408】本工程的判据从 40 条扩到 45 条：新增的五条 prompt 活代理判据登记为 T63–T67，
# 否则「§408 之前的变异顺带打红新判据」会被当成未映射的 `extra`（§198 判重数到格）。
TESTS.update({
    "T63": "SdkPromptLiveAgentTests.TheEntranceCheckRejectsADetachedAgentBeforeAnyImageAdmission",
    "T64": "SdkPromptLiveAgentTests.ThePostAdmissionRecheckCatchesADetachAcrossTheAsyncBoundary",
    "T65": "SdkPromptLiveAgentTests.EveryPromptConsultsTheDirectoryTwiceRatherThanCachingAtHandshake",
    "T66": "SdkPromptLiveAgentTests.OnlyThePromptMethodIsReroutedToTheLiveAgentChecks",
    "T67": "SdkPromptLiveAgentTests.TheHostEntryWiresTheRegistryBackedDirectoryForPrompt",
})
# 【§411】本工程的判据从 45 条扩到 50 条：新增的五条 session.event 通知桥判据
# 登记为 T68–T72，否则「§411 之前的变异顺带打红新判据」会被当成未映射的 `extra`
# （§198 判重数到格）。新判据走的是独立入口 SdkServer.MountEventBridge，
# 与 CreateHandlers 的 HOST_WIRING 锚点不同族，预计 collateral 很少。
TESTS.update({
    "T68": "SdkEventBridgeTests.ACommittedEventProducesTheUpstreamEnvelopeVerbatim",
    "T69": "SdkEventBridgeTests.TwoSessionsMapTheirOwnIdsAndSeqsVerbatim",
    "T70": "SdkEventBridgeTests.TheHostEntryWiresTheRealJsonRpcSink",
    "T71": "SdkEventBridgeTests.DisposingTheBridgeStopsNotificationsAndUnknownShapesAreIgnored",
    "T72": "SdkEventBridgeTests.OnlyTheSessionEventMethodIsBridged",
})
# 【§412】本工程的判据从 50 条扩到 55 条：新增的五条 subagent.started 桥判据
# 登记为 T73–T77，否则「§412 之前的变异顺带打红新判据」会被当成未映射的 `extra`
# （§198 判重数到格）。新判据走独立入口 MountSubagentStartedBridge，
# 与 CreateHandlers / MountEventBridge 的锚点不同族，预计 collateral 很少。
TESTS.update({
    "T73": "SdkSubagentStartedTests.AChildSessionWithParentLineageProducesTheUpstreamNotification",
    "T74": "SdkSubagentStartedTests.TwoChildrenMapBothIdsVerbatim",
    "T75": "SdkSubagentStartedTests.TheHostEntryWiresTheRealJsonRpcSink",
    "T76": "SdkSubagentStartedTests.DisposingTheBridgeStopsNotificationsAndUnknownShapesAreIgnored",
    "T77": "SdkSubagentStartedTests.OnlyCreatedSessionsWithParentLineageAreBridged",
    # T78–T82 是 §415 新增五条（agent/status → session.status 桥）。
    "T78": "SdkSessionStatusTests.RunningAndIdleStatusesAreNotifiedVerbatimInOrder",
    "T79": "SdkSessionStatusTests.TheSessionIdComesFromTheAgentsSessionRatherThanItsId",
    "T80": "SdkSessionStatusTests.TheHostEntryWiresTheRealJsonRpcSink",
    "T81": "SdkSessionStatusTests.DisposingTheBridgeStopsNotificationsAndUnknownShapesAreIgnored",
    "T82": "SdkSessionStatusTests.OnlyTheAgentStatusEventNameIsBridged",
    # T83–T87 是 §416 新增五条（真 AgentRegistry 在场档的宿主真入口）。
    "T83": "SdkRegistryBackedDirectoryTests.TheRealRegistryInvertsWaitAndResumeAcrossEmptyPresentAndDetached",
    "T84": "SdkRegistryBackedDirectoryTests.TheDirectoryConsultsTheLiveRegistryOnEveryCallRatherThanCachingItsResult",
    "T85": "SdkRegistryBackedDirectoryTests.TwoRegisteredIdsMapVerbatimAndAnUnregisteredIdStaysAbsent",
    "T86": "SdkRegistryBackedDirectoryTests.TheSameRealRegistryGatesPromptAndGetWithTheirOwnVerbatimConsequences",
    "T87": "SdkRegistryBackedDirectoryTests.ARegistryServiceMountedAfterHandlerAssemblyIsSeenImmediately",
})
BY_FULL = {"Dsh.Sdk.Tests." + name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(r"^\s+(Dsh\.Sdk\.Tests\.[A-Za-z0-9_.]+) \[FAIL\]", re.M)

GATE_BODY = """    private void RequireInitialized()
    {
        if (!Initialized)
        {
            throw new InvalidOperationException("SDK server is not initialized");
        }
    }"""

# ⚠️ 【§400】wait 现在先查会话目录，锚点随新块体重写。
WAIT_BODY = """    public Task<JsonNode?> SessionWaitAsync(string _)
    {
        RequireInitialized();
        if (!_sessions.Has(_))
        {
            throw new InvalidOperationException("unknown SDK session: " + _);
        }
        throw new NotSupportedException("session/wait handler is not implemented (N016)");
    }"""

# ⚠️ 【§398】ShutdownAsync 从表达式体改成块体（要置 _shuttingDown），锚点随行。
SHUTDOWN_BODY = """    public Task<JsonNode?> ShutdownAsync()
    {
        _shuttingDown = true;
        throw new NotSupportedException("shutdown handler is not implemented (N016)");
    }"""

MUTATIONS: list[tuple[str, str, str, set[str]]] = [
    (
        # M1 改掉上游字面量：T27 / T29 的未初始化档逐字断言，
        # 以及 §394 T33 的未初始化档逐字断言一起红（按 §198 点名补 expected）。
        "M1",
        'throw new InvalidOperationException("SDK server is not initialized");',
        'throw new InvalidOperationException("SDK server is not ready");',
        {"T27", "T29", "T33", "T37", "T41", "T42", "T43", "T44", "T45", "T47", "T50", "T54", "T58", "T63"},
    ),
    (
        # M2 整段废掉闸门：未初始化档五格变成 not implemented。
        # T28 的初始化档仍照旧 fail-loud ⇒ 绿；既有四条判据都不碰闸门 ⇒ 绿。
        # ⚠️ 【§394】T33 的未初始化档同样读这条消息，废掉闸门会走到
        # 「无 attachment store」分支 ⇒ 稳定 collateral，按 §198 点名补 expected。
        "M2",
        GATE_BODY,
        """    private void RequireInitialized()
    {
        // MUTATION: gate disabled.
    }""",
        {"T27", "T29", "T33", "T37", "T41", "T42", "T43", "T44", "T45", "T47", "T50", "T54", "T58", "T63"},
    ),
    (
        # M3 顺手给 shutdown 补一道闸门：上游 shutdown() 明确没有门，
        # T27 的同档正对照与 T29 的「两档逐位相等」都会红。
        "M3",
        SHUTDOWN_BODY,
        """    public Task<JsonNode?> ShutdownAsync()
    {
        RequireInitialized();
        _shuttingDown = true;
        throw new NotSupportedException("shutdown handler is not implemented (N016)");
    }""",
        {"T27", "T29", "T47"},
    ),
    (
        # M4 只漏掉 wait 那一格的闸门调用：逐格判重不是装饰。
        "M4",
        WAIT_BODY,
        """    public Task<JsonNode?> SessionWaitAsync(string _)
    {
        if (!_sessions.Has(_))
        {
            throw new InvalidOperationException("unknown SDK session: " + _);
        }
        throw new NotSupportedException("session/wait handler is not implemented (N016)");
    }""",
        {"T27", "T29", "T50"},
    ),
    (
        # M5 让守卫有副作用（写脏 Route）：只有 T27 的「守卫不写状态」会红。
        "M5",
        """        if (!Initialized)
        {
            throw new InvalidOperationException("SDK server is not initialized");
        }""",
        """        _cwd = "mutated";
        if (!Initialized)
        {
            throw new InvalidOperationException("SDK server is not initialized");
        }""",
        {"T27"},
    ),
    (
        # M6 条件反向（宽变异）：未初始化档放行、初始化档误抛。
        # T28 由此第一次单独被证明有牙齿；既有 T26 已补 initialize 前置，
        # 按 §198 如实一并写进 expected，不标成意外 collateral。
        "M6",
        "        if (!Initialized)",
        "        if (Initialized)",
        {"T26", "T27", "T28", "T29", "T30", "T31", "T32", "T33", "T34", "T37",
         "T41", "T42", "T43", "T44", "T45", "T46", "T47", "T48", "T49",
         "T50", "T51", "T52", "T53", "T54", "T55", "T56", "T57",
         "T58", "T59", "T60", "T61", "T62", "T63", "T64", "T65", "T66", "T67"},
    ),
]

# 【§416】新增五条判据带来的稳定 collateral：这批判据走
# `SdkServer.CreateHandlers(ctx)` 真入口，于是改装配根／路由校验器／
# 初始化闸门的宽变异会连带红 T83–T87。逐条按实测 `extra` 补，
# `missed=[]` ⇒ 原始 expected 一条都不收窄（§198），不冒充窄证据。
COLLATERAL_416 = {
    "M6": {"T83", "T84", "T85", "T86", "T87"},
}
MUTATIONS = [
    (label, anchor, replacement, expected | COLLATERAL_416.get(label, set()))
    for label, anchor, replacement, expected in MUTATIONS
]


def build() -> tuple[int, str]:
    proc = subprocess.run(
        ["dotnet", "build", str(PROJECT), "--nologo", "--no-incremental"],
        cwd=str(REPO),
        capture_output=True,
        text=True,
        encoding="utf-8",
        errors="replace",
    )
    return proc.returncode, proc.stdout + proc.stderr


def run_all() -> tuple[int, str]:
    try:
        proc = subprocess.run(
            [str(EXE)],
            cwd=str(REPO),
            capture_output=True,
            text=True,
            encoding="utf-8",
            errors="replace",
            timeout=60,
        )
    except subprocess.TimeoutExpired:
        return -1, "TIMEOUT"
    return proc.returncode, proc.stdout + proc.stderr


def reds(output: str) -> set[str]:
    return {BY_FULL.get(full, full) for full in FAIL_RE.findall(output)}


def read_src() -> str:
    with SRC.open("r", encoding="utf-8", newline="") as handle:
        return handle.read()


def write_src(text: str) -> None:
    with SRC.open("w", encoding="utf-8", newline="\n") as handle:
        handle.write(text)


def main() -> int:
    original = read_src()

    problems = 0
    for label, anchor, replacement, _ in MUTATIONS:
        count = original.count(anchor)
        if count != 1:
            print(f"ANCHOR {label}: expected 1 hit, got {count}")
            problems += 1
        if anchor == replacement:
            print(f"NO-OP {label}")
            problems += 1
    if problems:
        print(f"ANCHOR CHECK problems={problems}")
        return 2

    rows: list[tuple[str, set[str], set[str], str]] = []
    try:
        for label, anchor, replacement, expected in MUTATIONS:
            write_src(original.replace(anchor, replacement, 1))
            try:
                build_code, build_out = build()
                if build_code != 0:
                    rows.append((label, expected, set(), "BUILD-FAIL"))
                    print(f"{label} BUILD-FAIL\n{build_out[-1200:]}")
                    continue
                run_code, output = run_all()
                actual = reds(output)
                verdict = "TIMEOUT" if run_code == -1 else "RED" if actual else "GREEN"
                rows.append((label, expected, actual, verdict))
                print(f"{label} {verdict} expected={sorted(expected)} actual={sorted(actual)}")
            finally:
                write_src(original)
    finally:
        write_src(original)

    restore_code, restore_out = build()
    restore_run, restore_output = run_all() if restore_code == 0 else (1, "")
    baseline_ok = (
        restore_code == 0
        and restore_run == 0
        and not reds(restore_output)
        and "Failed: 0" in restore_output
        and "Total: 65" in restore_output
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
