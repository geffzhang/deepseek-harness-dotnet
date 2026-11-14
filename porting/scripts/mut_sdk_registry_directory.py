"""§416 定向变异：证明「真 AgentRegistry 在场档」五条判据各自能红。

同套纪律：锚点唯一 / `--no-incremental` / `finally` 按原始字节还原 /
显式 LF 读写 / 跑整个 `Dsh.Sdk.Tests.exe`（65 条）/ `[FAIL]` 未映射全名计入 `extra`。

⚠️ 跨**两个**生产文件：`SdkSessionDirectory.cs`（被判的 `Has`）、
   `SdkServer.cs`（宿主装配根）。每条变异只改其中一个，
   `finally` 一起按原始字节还原。
⚠️ 五条新判据全部走 `SdkServer.CreateHandlers(ctx)` 真入口 + 真
   `AgentRegistry.Register(IAgent)`；夹具只注册/摘除真条目，不注入任何 stub。
   §400／§407／§408 的四个宿主真入口只跑过空表档，这一族补的是**在场档**。
⚠️ ★ M3（读错 id）与 M5（缓存服务引用）是两条最窄的互补证据：
   前者只有多 id 那两格能抓到，后者只有「服务在 handler 装配之后才挂载」
   的 T87 能抓到（其余世界里服务在装配前就挂好，全绿）。
   M6（缓存查询结果）与 M5 是同一「活引用」纪律的两个不同缓存点。
⚠️ M1/M2 用 `GC.KeepAlive(_ctx)` 保留一次字段读取，避免整段换成
   `return false/true` 时撞「字段只赋值未读取」的编译诊断（§396/§398 同款坑）。

用法：python porting/scripts/mut_sdk_registry_directory.py
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {
    "directory": REPO / "src/Dsh.Sdk/SdkSessionDirectory.cs",
    "server": REPO / "src/Dsh.Sdk/SdkServer.cs",
}
PROJECT = REPO / "test/Dsh.Sdk.Tests/Dsh.Sdk.Tests.csproj"
EXE = REPO / "test/Dsh.Sdk.Tests/bin/Debug/net11.0/Dsh.Sdk.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

# T23–T82 是既有 60 条服务层判据的历史编号，T83–T87 是 §416 新增五条。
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
    "T54": "SdkResumeSessionTests.AKnownSessionIsRejectedWithTheUpstreamAlreadyOpenMessage",
    "T55": "SdkResumeSessionTests.AnAbsentSessionReachesTheNotImplementedBranchWithoutReturningAnEmptyResult",
    "T56": "SdkResumeSessionTests.ResumeAndWaitReadTheSameDirectoryInOppositeDirections",
    "T57": "SdkResumeSessionTests.TheHostEntryWiresTheRegistryBackedDirectoryForResume",
    "T58": "SdkGetWorkingDirectoryTests.AnUnknownSessionIsRejectedBeforeTheReaderIsConsulted",
    "T59": "SdkGetWorkingDirectoryTests.AnInSessionReturnsTheUpstreamWireShapeAndStillFailsLoudWithoutAService",
    "T60": "SdkGetWorkingDirectoryTests.TheReaderIsConsultedOnEveryCallRatherThanCachedAtHandshake",
    "T61": "SdkGetWorkingDirectoryTests.OnlyTheGetMethodIsReroutedToTheNewReader",
    "T62": "SdkGetWorkingDirectoryTests.TheHostEntryWiresTheRegistryBackedReader",
    "T63": "SdkPromptLiveAgentTests.TheEntranceCheckRejectsADetachedAgentBeforeAnyImageAdmission",
    "T64": "SdkPromptLiveAgentTests.ThePostAdmissionRecheckCatchesADetachAcrossTheAsyncBoundary",
    "T65": "SdkPromptLiveAgentTests.EveryPromptConsultsTheDirectoryTwiceRatherThanCachingAtHandshake",
    "T66": "SdkPromptLiveAgentTests.OnlyThePromptMethodIsReroutedToTheLiveAgentChecks",
    "T67": "SdkPromptLiveAgentTests.TheHostEntryWiresTheRegistryBackedDirectoryForPrompt",
    "T68": "SdkEventBridgeTests.ACommittedEventProducesTheUpstreamEnvelopeVerbatim",
    "T69": "SdkEventBridgeTests.TwoSessionsMapTheirOwnIdsAndSeqsVerbatim",
    "T70": "SdkEventBridgeTests.TheHostEntryWiresTheRealJsonRpcSink",
    "T71": "SdkEventBridgeTests.DisposingTheBridgeStopsNotificationsAndUnknownShapesAreIgnored",
    "T72": "SdkEventBridgeTests.OnlyTheSessionEventMethodIsBridged",
    "T73": "SdkSubagentStartedTests.AChildSessionWithParentLineageProducesTheUpstreamNotification",
    "T74": "SdkSubagentStartedTests.TwoChildrenMapBothIdsVerbatim",
    "T75": "SdkSubagentStartedTests.TheHostEntryWiresTheRealJsonRpcSink",
    "T76": "SdkSubagentStartedTests.DisposingTheBridgeStopsNotificationsAndUnknownShapesAreIgnored",
    "T77": "SdkSubagentStartedTests.OnlyCreatedSessionsWithParentLineageAreBridged",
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
}
BY_FULL = {"Dsh.Sdk.Tests." + name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(r"^\s+(Dsh\.Sdk\.Tests\.[A-Za-z0-9_.]+) \[FAIL\]", re.M)

HAS_BODY = """        return _ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)
            ?.Get(new SessionId(sessionId)) is not null;"""
FALSE_BODY = """        GC.KeepAlive(_ctx);
        return false;"""
TRUE_BODY = """        GC.KeepAlive(_ctx);
        return true;"""
ID_KEY = "?.Get(new SessionId(sessionId)) is not null;"
BAD_ID_KEY = "?.Get(new SessionId(\"s\")) is not null;"
NULL_CHECK = " is not null;"
BAD_NULL_CHECK = " is null;"
HOST_DIRECTORY = "            new AgentRegistrySessionDirectory(ctx),"
BAD_HOST_DIRECTORY = "            new AgentRegistrySessionDirectory(new Context()),"

CLASS = """public sealed class AgentRegistrySessionDirectory : ISdkSessionDirectory
{
    private readonly Context _ctx;

    /// <summary>绑定宿主上下文。</summary>
    /// <param name="ctx">能读到 `agents` 服务的上下文。</param>
    public AgentRegistrySessionDirectory(Context ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        _ctx = ctx;
    }

    /// <inheritdoc />
    public bool Has(string sessionId)
    {
        ArgumentNullException.ThrowIfNull(sessionId);
        return _ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)
            ?.Get(new SessionId(sessionId)) is not null;
    }
}
"""

CACHED_SERVICE = """public sealed class AgentRegistrySessionDirectory : ISdkSessionDirectory
{
    private readonly Context _ctx;
    private readonly AgentRegistry? _registry;

    /// <summary>绑定宿主上下文。</summary>
    /// <param name="ctx">能读到 `agents` 服务的上下文。</param>
    public AgentRegistrySessionDirectory(Context ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        _ctx = ctx;
        _registry = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName);
    }

    /// <inheritdoc />
    public bool Has(string sessionId)
    {
        ArgumentNullException.ThrowIfNull(sessionId);
        GC.KeepAlive(_ctx);
        return _registry?.Get(new SessionId(sessionId)) is not null;
    }
}
"""

CACHED_RESULT = """public sealed class AgentRegistrySessionDirectory : ISdkSessionDirectory
{
    private readonly Context _ctx;
    private bool? _cached;

    /// <summary>绑定宿主上下文。</summary>
    /// <param name="ctx">能读到 `agents` 服务的上下文。</param>
    public AgentRegistrySessionDirectory(Context ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        _ctx = ctx;
    }

    /// <inheritdoc />
    public bool Has(string sessionId)
    {
        ArgumentNullException.ThrowIfNull(sessionId);
        return _cached ??= (_ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)
            ?.Get(new SessionId(sessionId)) is not null);
    }
}
"""

ALL_FIVE = {"T83", "T84", "T85", "T86", "T87"}

# (label, file_key, anchor, replacement, expected)
MUTATIONS: list[tuple[str, str, str, str, set[str]]] = [
    (
        # M1 恒 false：所有在场档断言一起红（宽变异，按实测收）。
        "M1", "directory", HAS_BODY, FALSE_BODY, ALL_FIVE,
    ),
    (
        # M2 恒 true：所有空表档断言一起红（宽变异）。
        # ⚠️ 按 §198 点名的稳定 collateral：T53／T57／T62／T67 四个既有宿主
        # 真入口的空表档也会红（它们的 stub 正对照不受影响）。`missed=[]`，
        # 所以只把这四条补进 expected、不收窄任何一条，也不冒充窄证据。
        "M2", "directory", HAS_BODY, TRUE_BODY,
        ALL_FIVE | {"T53", "T57", "T62", "T67"},
    ),
    (
        # M3 读错 id（恒用 "s"）：只有含 t/u 的两格能抓到。★ 最窄证据之一。
        "M3", "directory", ID_KEY, BAD_ID_KEY, {"T84", "T85"},
    ),
    (
        # M4 反转在场判定：五格全红（宽变异，与 M2 同一组既有真入口
        # 空表档 collateral，按 §198 逐条补 expected）。
        "M4", "directory", NULL_CHECK, BAD_NULL_CHECK,
        ALL_FIVE | {"T53", "T57", "T62", "T67"},
    ),
    (
        # M5 构造时缓存服务引用：只有「服务晚挂载」的 T87 会红。★ 最窄证据。
        # 其余世界里 `AgentRegistry` 在 handler 装配之前就挂好，缓存与否无差别。
        "M5", "directory", CLASS, CACHED_SERVICE, {"T87"},
    ),
    (
        # M6 缓存查询结果：与 M5 互补的另一个缓存点（宽变异）。
        "M6", "directory", CLASS, CACHED_RESULT, ALL_FIVE,
    ),
    (
        # M7 宿主装配根把目录绑到另一个空 ctx：真表在场档全部看不见（宽变异）。
        "M7", "server", HOST_DIRECTORY, BAD_HOST_DIRECTORY, ALL_FIVE,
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
            encoding="utf-8", errors="replace", timeout=90,
        )
    except subprocess.TimeoutExpired:
        return -1, "TIMEOUT"
    return 0, proc.stdout + proc.stderr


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
                (RAWS / f"mut416_{label}.log").write_text(output, encoding="utf-8")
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
