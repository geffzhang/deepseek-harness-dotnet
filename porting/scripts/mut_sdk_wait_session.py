"""§400 定向变异：证明「session/wait 的 unknown SDK session 准入」四条判据各自能红。

同套纪律：锚点唯一 / `--no-incremental` / `finally` 按原始字节还原 /
显式 LF 读写 / 跑整个 `Dsh.Sdk.Tests.exe`（31 条）/ `[FAIL]` 未映射全名计入 `extra`。

⚠️ 本片跨**三个**生产文件：`SdkInitializeHandler.cs`（准入块）、
   `SdkSessionDirectory.cs`（生产目录）、`SdkServer.cs`（宿主装配根）。
   每条变异只改其中一个，`finally` 把三个文件一起按原始字节还原。
⚠️ 既有 27 条判据用 `SdkSessionDirectoryStub { Present = true }` 固定在「已知会话」档；
   只改「在场」分支的变异会连它们一起红，按 §198 逐条点名补进 expected。
⚠️ M1 整块删掉要让 `_sessions` 仍被读到（否则 CS0414，警告即错误）。
   但**不能**写 `_ = _sessions;`：`wait` 的参数名就叫 `_` 且是 `string`，
   那一行会被解析成给参数赋 `ISdkSessionDirectory` ⇒ **CS0029**（首轮实测）。
   换成 `GC.KeepAlive(_sessions);`：只读字段、不碰参数、不调 `Has`。
   与 §398 M1 撞 CS0649、§396 M3 撞 CS0219 同属「变异片段自己撞编译诊断」一族。

用法：python porting/scripts/mut_sdk_wait_session.py
"""

from __future__ import annotations

import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {
    "handler": REPO / "src/Dsh.Sdk/SdkInitializeHandler.cs",
    "directory": REPO / "src/Dsh.Sdk/SdkSessionDirectory.cs",
    "server": REPO / "src/Dsh.Sdk/SdkServer.cs",
}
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

LOOKUP_BLOCK = """        if (!_sessions.Has(_))
        {
            throw new InvalidOperationException("unknown SDK session: " + _);
        }"""
MESSAGE = '"unknown SDK session: " + _'
GATE_THEN_LOOKUP = """        RequireInitialized();
""" + LOOKUP_BLOCK
REGISTRY_LOOKUP = """        return _ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)
            ?.Get(new SessionId(sessionId)) is not null;"""
HOST_WIRING = "            new AgentRegistrySessionDirectory(ctx),"

ALL_NEW = {"T50", "T51", "T52", "T53", "T56", "T57"}

# (label, file_key, anchor, replacement, expected)
MUTATIONS: list[tuple[str, str, str, str, set[str]]] = [
    (
        # M1 整块不查目录（保留一次读，避免 CS0414）⇒ 四条新判据全红。
        "M1", "handler",
        LOOKUP_BLOCK,
        "        GC.KeepAlive(_sessions);",
        ALL_NEW | {"T66"},
    ),
    (
        # M2 改掉上游 :243 的逐字消息。
        "M2", "handler",
        MESSAGE,
        '"missing SDK session: " + _',
        ALL_NEW,
    ),
    (
        # M3 查错 sessionId：stub 逐位记录的两档会红，宿主空表两档仍绿。
        "M3", "handler",
        "if (!_sessions.Has(_))",
        'if (!_sessions.Has("other"))',
        {"T50", "T51", "T56", "T66"},
    ),
    (
        # M4 把准入挪到 initialized 闸门之前：只有 T50 读「未初始化档先抛」。
        "M4", "handler",
        GATE_THEN_LOOKUP,
        LOOKUP_BLOCK + "\n        RequireInitialized();",
        {"T50"},
    ),
    (
        # M5 生产目录恒 true：T53 的两档 Assert.False 与宿主真入口一起红。
        "M5", "directory",
        REGISTRY_LOOKUP,
        "        _ = sessionId;\n        return true;",
        {"T53", "T57", "T62", "T67"},
    ),
    (
        # M6 生产目录在 `agents` 服务缺席时抛，而不是返回 false。
        "M6", "directory",
        REGISTRY_LOOKUP,
        """        var registry = _ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)
            ?? throw new InvalidOperationException("no agents service");
        return registry.Get(new SessionId(sessionId)) is not null;""",
        {"T53"},
    ),
    (
        # M7 宿主装配根不注入目录：`ThrowIfNull(sessions)` 会在构造时抛，
        # 六条走 CreateHandlers 的 §396 判据与 T53 一起红（宽变异，按 §198 点名）。
        "M7", "server",
        HOST_WIRING,
        "            null!,",
        {"T40", "T41", "T42", "T43", "T44", "T45", "T53", "T57", "T62", "T67"},
    ),
]

# 【§416】新增五条判据带来的稳定 collateral：这批判据走
# `SdkServer.CreateHandlers(ctx)` 真入口，于是改装配根／路由校验器／
# 初始化闸门的宽变异会连带红 T83–T87。逐条按实测 `extra` 补，
# `missed=[]` ⇒ 原始 expected 一条都不收窄（§198），不冒充窄证据。
COLLATERAL_416 = {
    "M1": {"T83", "T84", "T85", "T87"},
    "M2": {"T83", "T84", "T85", "T87"},
    "M3": {"T83", "T84", "T85", "T87"},
    "M5": {"T83", "T84", "T85", "T86", "T87"},
    "M6": {"T87"},
    "M7": {"T83", "T84", "T85", "T86", "T87"},
}
MUTATIONS = [
    (label, key, anchor, replacement, expected | COLLATERAL_416.get(label, set()))
    for label, key, anchor, replacement, expected in MUTATIONS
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
                actual = reds(output)
                verdict = "TIMEOUT" if run_code == -1 else "RED" if actual else "GREEN"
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
