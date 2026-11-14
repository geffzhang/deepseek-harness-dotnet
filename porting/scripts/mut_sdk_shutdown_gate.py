"""§398 定向变异：证明「shutdown 之后的 shuttingDown 闸门组」四条判据各自能红。

同套纪律：锚点唯一 / `--no-incremental` / `finally` 按原始字节还原 /
显式 LF 读写 / 跑整个 `Dsh.Sdk.Tests.exe`（27 条）/ `[FAIL]` 未映射全名计入 `extra`。

⚠️ 变异目标是 `src/Dsh.Sdk/SdkInitializeHandler.cs`（单文件）。
⚠️ 上游把 `SDK server is shutting down` 写在 `resume`（`:224`）与
   `getOrCreateSession`（`:380`）两处，覆盖**四格**；`wait`（`:241`）明确没有。
   M3（顺手给 wait 补门）与 M8（把门收口进 RequireInitialized）就是钉这个例外的。
⚠️ M9 让 shutdown 静默返回 `{}` 会连既有四条判据一起红（它们都逐字钉
   `shutdown handler is not implemented (N016)`），按 §198 逐条点名补进 expected，
   不冒充窄证据。

用法：python porting/scripts/mut_sdk_shutdown_gate.py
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

FLAG = "        _shuttingDown = true;"
SHUTDOWN_MESSAGE = 'throw new InvalidOperationException("SDK server is shutting down");'
GATE_HELPER = """        if (!Initialized)
        {
            throw new InvalidOperationException("SDK server is not initialized");
        }"""
# ⚠️ 【§400】wait 现在先查会话目录，锚点随新块体重写。
WAIT_BODY = """        RequireInitialized();
        if (!_sessions.Has(_))
        {
            throw new InvalidOperationException("unknown SDK session: " + _);
        }
        throw new NotSupportedException("session/wait handler is not implemented (N016)");"""
SHUTDOWN_BODY = """    public Task<JsonNode?> ShutdownAsync()
    {
        _shuttingDown = true;
        throw new NotSupportedException("shutdown handler is not implemented (N016)");
    }"""

# ⚠️ 【§408】prompt 现在多了必填 sessionId 与两道活代理检查，整段锚点按新块体重写
#   （与 §401 的 RESUME_GATE、§407 的 GET_GATE 同族处置：不放宽锚点）。
PROMPT_GATE = """        RequireInitialized();
        RequireNotShuttingDown();
        var sessionId = RequiredPromptSessionId(parameters);
        RequireLiveAgent(sessionId);
        var blocks = parameters["contentBlocks"] as JsonArray"""
# ⚠️ 【§401】resume 现在先查会话目录，整段锚点随新块体重写
#   （与 §400 的 WAIT_BODY 同族处置：按新块体重写，不放宽锚点）。
RESUME_GATE = """        RequireInitialized();
        RequireNotShuttingDown();
        if (_sessions.Has(sessionId))
        {
            throw new InvalidOperationException(
                "SDK session is already open or opening: " + sessionId);
        }
        throw new NotSupportedException("session/resume handler is not implemented (N016)");"""

# M5 只删 `RequireNotShuttingDown()` 那一行，不碰 §401 的准入块。
RESUME_SHUTDOWN_GATE = """        RequireInitialized();
        RequireNotShuttingDown();
        if (_sessions.Has(sessionId))"""
GET_GATE = """    public Task<JsonNode?> GetWorkingDirectoryAsync(string sessionId)
    {
        RequireInitialized();
        RequireNotShuttingDown();"""
SET_GATE = """        RequireInitialized();
        RequireNotShuttingDown();
        throw new NotSupportedException("working-directory set handler is not implemented (N016)");"""

ALL_NEW = {"T46", "T47", "T48", "T49"}

# (label, anchor, replacement, expected)
MUTATIONS: list[tuple[str, str, str, set[str]]] = [
    (
        # M1 shutdown 不置位：四格永远走健康档（宽变异）。
        # ⚠️ 【§398 实测】整行删掉会触发 CS0649「字段从未赋值」（警告即错误）
        # ⇒ BUILD-FAIL；按 §198 换成仍有一次写入、值恒 false 的等价窄落点
        # （§396 M3 撞 CS0219 的同族处置），语义仍是「shutdown 不置位」。
        "M1",
        FLAG,
        "        _shuttingDown = false;",
        ALL_NEW | {"T52", "T56", "T58", "T63"},
    ),
    (
        # M2 改掉上游 :224 / :380 的逐字消息（宽变异）。
        "M2",
        SHUTDOWN_MESSAGE,
        'throw new InvalidOperationException("SDK server is closing");',
        ALL_NEW | {"T52", "T56", "T58", "T63"},
    ),
    (
        # M3 顺手给 wait 补门：上游 :241 明确没有 ⇒ 只有两格读 wait 的判据红。
        "M3",
        WAIT_BODY,
        """        RequireInitialized();
        RequireNotShuttingDown();
        if (!_sessions.Has(_))
        {
            throw new InvalidOperationException("unknown SDK session: " + _);
        }
        throw new NotSupportedException("session/wait handler is not implemented (N016)");""",
        {"T46", "T48", "T52", "T56"},
    ),
    (
        # M4 漏掉 prompt 那一格。
        "M4",
        PROMPT_GATE,
        """        RequireInitialized();
        var sessionId = RequiredPromptSessionId(parameters);
        RequireLiveAgent(sessionId);
        var blocks = parameters["contentBlocks"] as JsonArray""",
        # ⚠️ 【§408 实测】T63 另起了一个 shutdown 世界判 prompt 被门挡下 ⇒ 稳定 collateral。
        {"T46", "T48", "T63"},
    ),
    (
        # M5 漏掉 resume 那一格（四条判据都发 resume ⇒ 宽红）。
        "M5",
        RESUME_SHUTDOWN_GATE,
        """        RequireInitialized();
        if (_sessions.Has(sessionId))""",
        ALL_NEW | {"T52", "T56"},
    ),
    (
        # M6 漏掉 working-directory get 那一格。
        "M6",
        GET_GATE,
        """    public Task<JsonNode?> GetWorkingDirectoryAsync(string sessionId)
    {
        RequireInitialized();""",
        # ⚠️ 【§407 实测】T58 另起一个世界判「shutdown 之后 get 被门挡下」⇒ 稳定 collateral。
        {"T46", "T48", "T58"},
    ),
    (
        # M7 漏掉 working-directory set 那一格。
        "M7",
        SET_GATE,
        """        RequireInitialized();
        throw new NotSupportedException("working-directory set handler is not implemented (N016)");""",
        {"T46", "T48"},
    ),
    (
        # M8 把门收口进 RequireInitialized：wait 也被拦下。
        "M8",
        GATE_HELPER,
        GATE_HELPER + "\n        RequireNotShuttingDown();",
        {"T46", "T48", "T52", "T56"},
    ),
    (
        # M9 shutdown 静默返回 `{}`：既有四条逐字钉 NotSupportedException 的判据一起红。
        "M9",
        SHUTDOWN_BODY,
        """    public Task<JsonNode?> ShutdownAsync()
    {
        _shuttingDown = true;
        return Task.FromResult<JsonNode?>(new JsonObject());
    }""",
        {"T26", "T27", "T28", "T29"} | ALL_NEW | {"T52", "T56", "T58", "T63"},
    ),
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
            encoding="utf-8", errors="replace", timeout=60,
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
