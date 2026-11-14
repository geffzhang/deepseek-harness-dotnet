"""§395 定向变异：证明「initialize 路由校验」的判据各自能红。

同套纪律：锚点唯一 / `--no-incremental` / `finally` 按原始字节还原 /
显式 LF 读写 / 跑整个 `Dsh.Sdk.Tests.exe`（23 条）/ `[FAIL]` 未映射全名计入 `extra`。

⚠️ 变异目标是 `src/Dsh.Sdk/SdkInitializeHandler.cs`（单文件）。
⚠️ 判据族共享「Calls / 消息 / Initialized」三个观察面，部分变异天然宽红；
   按 §198 逐条点名补进 expected，不冒充窄证据。

⚠️ 【§396 时效标注】① §395 的 `if (_routeValidator is not null)` 可选守卫
   已删（校验器改成必填），`VALIDATE_CALL`／`GUARD_BLOCK` 全部按**新的 8 空格块体**
   重写，M1/M2/M3/M5/M6/M7 的锚点随行；② `Dsh.Sdk.Tests` 涨到 **23 条**
   （`SdkLlmRouteTests` 六条），`TESTS` 与还原基线 `Total: 17` → `Total: 23`；
   ③ 六条新判据全走 `SdkServer.CreateHandlers(ctx)` → 真实校验器的同一条 initialize 链，
   所以「删校验／挪顺序／吞异常／不等待／包异常／校验两次」这些变异会稳定连红，
   按 §198 逐条点名补进 expected；改 `cwd` 归一的 M8 不碰它们的观察面 ⇒ 不补。

用法：python porting/scripts/mut_sdk_route.py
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

VALIDATE_CALL = """        await _routeValidator.ValidateAsync(
            new SdkInitializeRoute(cwd, provider, model, reasoningEffort, maxTokens));"""

# §396 起校验器必填，守卫块就是这一条调用本身。
GUARD_BLOCK = VALIDATE_CALL

WRITE_BLOCK = """        _cwd = cwd;
        _provider = provider;
        _model = model;
        _reasoningEffort = reasoningEffort;
        _maxTokens = maxTokens;
        Initialized = true;"""

ALL_NEW = {"T40", "T41", "T42", "T43", "T44", "T45"}

# (label, anchor, replacement, expected)
MUTATIONS: list[tuple[str, str, str, set[str]]] = [
    (
        # M1 整段不校验（保留字段读取，避免 CS0414）。六条真实校验判据一起红。
        "M1",
        GUARD_BLOCK,
        "        _ = _routeValidator;",
        {"T35", "T36", "T37", "T38", "T39"} | ALL_NEW,
    ),
    (
        # M2 校验挪到写状态之后：上游 :170-181 的顺序被破坏。
        # T40 不读快照 ⇒ 绿；其余五条判「失败后 prompt 仍被闸门挡住」⇒ 红。
        "M2",
        GUARD_BLOCK + "\n\n" + WRITE_BLOCK,
        WRITE_BLOCK + "\n\n" + GUARD_BLOCK,
        {"T36", "T37", "T38", "T39", "T41", "T42", "T43", "T44", "T45"},
    ),
    (
        # M3 吞掉校验异常：失败仍写快照。
        # ⚠️ T39 按实测绿：它只判闸门顺序与 Calls，不判异常（§198「按实测收 expected」）。
        "M3",
        GUARD_BLOCK,
        """        try
        {
            await _routeValidator.ValidateAsync(
                new SdkInitializeRoute(cwd, provider, model, reasoningEffort, maxTokens));
        }
        catch (Exception)
        {
            // MUTATION: swallowed.
        }""",
        {"T36", "T37", "T38", "T41", "T42", "T43", "T44", "T45"},
    ),
    (
        # M4 漏传 reasoningEffort / maxTokens（属性组合两档）。
        # ⚠️ T39 不读这两个字段 ⇒ 绿；T44/T45 恰好靠这两个字段造失败 ⇒ 红。
        "M4",
        "            new SdkInitializeRoute(cwd, provider, model, reasoningEffort, maxTokens));",
        "            new SdkInitializeRoute(cwd, provider, model, null, null));",
        {"T35", "T44", "T45"},
    ),
    (
        # M5 校验跑两次。⚠️ T38 按实测绿：它的校验器每档第一次就抛，
        # 第二次根本没跑到（§198「改的行不在被判路径上 ⇒ 按实测收 expected」）。
        "M5",
        VALIDATE_CALL,
        VALIDATE_CALL + "\n" + VALIDATE_CALL,
        {"T35", "T36", "T39"} | ALL_NEW,
    ),
    (
        # M6 包装异常，破坏「原样透传」。
        "M6",
        VALIDATE_CALL,
        """        try
        {
            await _routeValidator.ValidateAsync(
                new SdkInitializeRoute(cwd, provider, model, reasoningEffort, maxTokens));
        }
        catch (Exception error)
        {
            throw new InvalidOperationException("wrapped", error);
        }""",
        {"T36", "T37", "T38", "T41", "T42", "T43", "T44", "T45"},
    ),
    (
        # M7 不等待校验（保留一个 await，避免 CS1998）。
        # ⚠️ 【§396 实测】T40 这一格**绿**：推模式夹具同步推进到 handler 时，
        # `SdkLlmRouteValidator` 的 HasAdapterFor／ResolveCallConfigAsync 前半段
        # 没有真正让出线程，适配器两次调用已经记下 ⇒ 「不等待」对「解析真的发生」
        # 这一格没有落差。按 §198 按实测从 expected 拿掉 T40，不冒充判别性证据；
        # 其余五条新判据靠「失败必须当场抛到 wire」仍全红。
        "M7",
        VALIDATE_CALL,
        """        await Task.Yield();
        _ = _routeValidator.ValidateAsync(
            new SdkInitializeRoute(cwd, provider, model, reasoningEffort, maxTokens));""",
        {"T36", "T37", "T38", "T39", "T41", "T42", "T43", "T44", "T45"},
    ),
    (
        # M8 丢掉 cwd 归一。⚠️ 稳定 collateral T28（§393 初始化档也逐字钉
        # Path.GetFullPath(".")），按 §198 点名补进 expected；六条新判据不读 cwd ⇒ 不补。
        "M8",
        '        var cwd = Path.GetFullPath(RequiredString(parameters, "cwd"));',
        '        var cwd = RequiredString(parameters, "cwd");',
        {"T25", "T28", "T35"},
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
