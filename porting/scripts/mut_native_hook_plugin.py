r"""§273 的变异测试（上游 `packages/core/agent-loop/tests/interception.spec.ts` 的
`:770`／`:797`／`:813`，`describe('worked example: a native hook plugin ...')` 整族三条）。

模板照 §272 的 `mut_derived_message_cache.py`，硬要求原样保留：
起手先 `rmtree` 再 `snapshot()`、基线前**无条件重建**、变异后 `--nologo --no-incremental`
重建、跑的是重建出来的那个 exe、输出走**文件重定向**而不是管道、每条变异的原始输出
另存一份（`TIMEOUT`／构建失败也另存）、脚本末尾从 pristine 还原并重建。

⚠️ **本片跨三份 pristine**：`src/Dsh.AgentLoop`（`ReactLoopAgent.cs`／
`AgentRegistry.cs`／`AgentEvents.cs`）、`src/Dsh.Tools`（`ToolRuntime.cs`）、
`src/Dsh.Cordis`（`EventService.cs`）。还原按子目录逐文件回写。
只跑 `Dsh.AgentLoop.Tests.exe` ⇒ `extra` 来源被限定在该工程内。

判据名字（各对应上游一条 `it`）：
  · T1 SEAMS  = AllFourSeamsFireForARealAllowedTurnWithAToolCall              (`:770`)
  · T2 BLOCK  = TheSamePluginBlocksADestructivePromptInsideANoStepTurn        (`:797`)
  · T3 HMR    = DisposingThePluginFiberRemovesAllFourListeners                (`:813`)

⚠️ 既有同因落点不少（pre-step 瀑布、post-execute contexts、fiber 卸载都是
全仓共用的接缝）⇒ 第一轮按实测把 `extra` 逐条抄进 `COLLATERAL`，
不删变异、不改宽 `expected` 去凑。
**判别性由 M1（只红 T1／T2）／M2（只红 T2）／M3（只红 T1）／M4（只红 T3）
这类窄变异证明。**

⚠️ **四层自愈沿用 §261–§272**：BASELINE／变异轮 `TIMEOUT`／RESTORE 各有一次自愈
重跑并另存首次真实输出；`FLAKY` 已知偶发族 ＋ **`c294_names(out)` 按症状族**
识别两种固定串。`extra` 全为偶发才自愈重跑，
**重跑后仍有 extra 如实记、真红抹不掉**。

⚠️ 不打 `if (false)`（`CS0162` 不可达代码，警告即错误）；变异片段不引入新的 `using`。
**构建失败只看退出码**并另存原始输出。
"""

import os
import re
import shutil
import subprocess
import sys
from pathlib import Path

REPO = Path(r"E:\GitHub\deepseek-harness-dotnet")
SOURCES = {
    "Dsh.AgentLoop": REPO / "src" / "Dsh.AgentLoop",
    "Dsh.Tools": REPO / "src" / "Dsh.Tools",
    "Dsh.Cordis": REPO / "src" / "Dsh.Cordis",
}
TEST = REPO / "test" / "Dsh.AgentLoop.Tests" / "Dsh.AgentLoop.Tests.csproj"
RUNNER = REPO / "test" / "Dsh.AgentLoop.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.AgentLoop.Tests.exe"
STEM = "mut-native-hook-plugin"
PRISTINE = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / (STEM + "-pristine")
LOCK = PRISTINE.parent / (STEM + ".lock")
OUT = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / (STEM + "-run.txt")

ARGS = sys.argv[1:]
CHECK_ONLY = "--check" in ARGS
ONLY = {name.upper() for name in ARGS if not name.startswith("--")}

REACT = "ReactLoopAgent.cs"
REGISTRY = "AgentRegistry.cs"
AGENT_EVENTS = "AgentEvents.cs"
TOOL_RUNTIME = "ToolRuntime.cs"
EVENT_SERVICE = "EventService.cs"
FILES = {
    REACT: SOURCES["Dsh.AgentLoop"] / REACT,
    REGISTRY: SOURCES["Dsh.AgentLoop"] / REGISTRY,
    AGENT_EVENTS: SOURCES["Dsh.AgentLoop"] / AGENT_EVENTS,
    TOOL_RUNTIME: SOURCES["Dsh.Tools"] / TOOL_RUNTIME,
    EVENT_SERVICE: SOURCES["Dsh.Cordis"] / EVENT_SERVICE,
}

T1 = "AllFourSeamsFireForARealAllowedTurnWithAToolCall"
T2 = "TheSamePluginBlocksADestructivePromptInsideANoStepTurn"
T3 = "DisposingThePluginFiberRemovesAllFourListeners"

# §272 收口后的 386 条存量（本片 +3 ⇒ 389）。
TOTAL_FLOOR = 386

UNSTABLE = {}

# ⚠️ 已知冷构建偶发落点（§261–§272 实测，跨工程沿用）；
# 真正的兜底是骨架里的 `c294_names(out)` **按症状族**识别。
FLAKY = {
    "SuppressesAConfiguredResumeFailureThatLandsAfterTeardown",
    "RendersACodedErrorThrownFromAPlugin",
    "ACompletedRecoveryWithoutAnActionLeavesTheFailedTurnTerminal",
    "WhenIdleResolvesForAWaiterWhoseAwaitedRunFails",
    "AFullFinishErrorReachesEveryObserverWithItsFiveFields",
    "AnAbortedFinishStillEndsTheTurnAsAnErrorCodedAborted",
    "AFinishErrorWithoutACodeEndsTheTurnAsUnknown",
    "RejectsADirectTurnInvocationWithoutADriverReservation",
    "ClosesAnEnteredTurnAsBlockedWhenItsNextStepIsRejected",
}

# ── 片段（缩进带全，避免子串命中） ────────────────────────────────────────

# M1：创建公告把 source 换成 Resume ⇒ policy 文案变成 `(started: resume)`。
CREATED_SOURCE = r"""                        Source = source,"""

# M2：前步否决之后不再以 blocked 收口。
BLOCKED_END = r"""                    turnEnds = new BlockedTurnEnd();"""

# M3：post-execute 的 AcceptContent 分支丢掉监听器带回来的附加上下文。
# ⚠️ 带 `var content = ...` 整段做唯一上下文：AcceptValue 分支也有一句
# `MergeContexts(ToolOutcomes.ContextsOf(result), accept.AdditionalContexts)`。
ACCEPT_CONTEXTS = r"""                var content = accept.Content ?? ToolOutcomes.ContentOf(result);
                return MarkCanonical(
                    run,
                    ToolOutcomes.WithContexts(
                        ToolOutcomes.WithContent(result, content),
                        MergeContexts(ToolOutcomes.ContextsOf(result), accept.AdditionalContexts)));"""

# M4：fiber 卸载时不再把 hook 从全局表摘掉（判断反转，不是 `if (false)`）。
UNREGISTER = r"""        var index = hooks.FindIndex(hook => ReferenceEquals(hook.Callback, callback));
        if (index >= 0)
        {
            hooks.RemoveAt(index);
        }"""

# M5：pre-execute 分发改到一个没人监听的事件名。
PRE_EXECUTE_DISPATCH = r"""            var gate = await SettleAsync<PreToolDecision>(DispatchTo(ToolEvents.PreExecute, run, [run.Execution], static () => Task.FromResult<object?>(PreToolDecisions.Allow)))"""

# M6：前步载荷里把认领的消息抹成空 ⇒ 监听器看到的文本消失，否决与计数都失效。
# ⚠️ 第一版是「瀑布直接走 next()」，两次有界跑都 TIMEOUT：整条跳过所有 pre-step
# 监听器会让既有夹具里的驱动器「再走一步」而脚本只一趟（§253 同族）⇒ 按
# 「TIMEOUT 收窄或换落点，不补夹具」换成只改载荷这一格，瀑布照常调用。
PRE_STEP_MESSAGES = r"""                Messages = messages,"""

# M7：post-execute 分发改到一个没人监听的事件名。
POST_EXECUTE_DISPATCH = r"""            DispatchTo(ToolEvents.PostExecute, run, [run.Execution, result], static () => Task.FromResult<object?>(PostToolDecisions.Accept())))"""

# M8：站位指令改成会唤醒驱动器。
INJECT_WAKEUP = r"""    public void Inject(UserMessage message) => Send(message, InboxTarget.NextStep, false);"""

MUTATIONS = [
    (
        # 创建公告的 source 逐字传下去：T1 的 startup 文案、T2 的 Sources 正对照都红。
        "M1 创建公告把来源换成 Resume",
        [(REGISTRY, CREATED_SOURCE,
          r"""                        Source = SessionStartSource.Resume,""")],
        [T1, T2],
    ),
    (
        # reject 之后落 CompletedTurnEnd：只 T2 的 reasons 与落盘两格红。
        "M2 前步否决改以 completed 收口",
        [(REACT, BLOCKED_END,
          r"""                    turnEnds = new CompletedTurnEnd();""")],
        [T2],
    ),
    (
        # post-execute 丢掉 additionalContexts ⇒ audited 不落盘、三条 user/message 少一条。
        "M3 post-execute 丢掉附加上下文",
        [(TOOL_RUNTIME, ACCEPT_CONTEXTS,
          r"""                var content = accept.Content ?? ToolOutcomes.ContentOf(result);
                return MarkCanonical(
                    run,
                    ToolOutcomes.WithContexts(
                        ToolOutcomes.WithContent(result, content),
                        MergeContexts(ToolOutcomes.ContextsOf(result), null)));""")],
        [T1],
    ),
    (
        # fiber 卸载不摘 hook ⇒ T3 的监听器快照回不到基线、四条缝计数不为零。
        "M4 fiber 卸载不再摘掉监听器",
        [(EVENT_SERVICE, UNREGISTER,
          r"""        var index = hooks.FindIndex(hook => ReferenceEquals(hook.Callback, callback));
        if (index < 0)
        {
            hooks.RemoveAt(index);
        }""")],
        [T3],
    ),
    (
        # pre-execute 门不再分发 ⇒ T1 的监听器计数为 0。
        "M5 pre-execute 改到无人监听的事件名",
        [(TOOL_RUNTIME, PRE_EXECUTE_DISPATCH,
          r"""            var gate = await SettleAsync<PreToolDecision>(DispatchTo("tools/pre-execute-mutated", run, [run.Execution], static () => Task.FromResult<object?>(PreToolDecisions.Allow)))""")],
        [T1],
    ),
    (
        # 前步载荷把认领消息抹成空 ⇒ T1 的「前步真看见了 please echo hi」、
        # T2 的「前步真看见了 rm -rf /」与随之而来的否决／零请求都红。
        "M6 前步载荷抹空认领消息",
        [(AGENT_EVENTS, PRE_STEP_MESSAGES,
          r"""                Messages = [],""")],
        [T1, T2],
    ),
    (
        # post-execute 不再分发 ⇒ T1 的监听器计数与 audited 都红。
        "M7 post-execute 改到无人监听的事件名",
        [(TOOL_RUNTIME, POST_EXECUTE_DISPATCH,
          r"""            DispatchTo("tools/post-execute-mutated", run, [run.Execution, result], static () => Task.FromResult<object?>(PostToolDecisions.Accept())))""")],
        [T1],
    ),
    (
        # inject 唤醒驱动器 ⇒ 站位指令自己先跑一趟，T1／T2 的请求与计数全乱。
        "M8 站位指令改成会唤醒驱动器",
        [(REACT, INJECT_WAKEUP,
          r"""    public void Inject(UserMessage message) => Send(message, InboxTarget.NextStep, true);""")],
        [T1, T2],
    ),
]

# ── 第一轮实测的 collateral：同一个因、既有落点 ─────────────────────────────
# /tmp/s273-mut1.log：7 红 0 绿 1 TIMEOUT（M6 第一版两次有界跑都挂住 ⇒ 换落点，
# 见 PRE_STEP_MESSAGES 的注释）。7 条 RED 的 `extra` 全是同因既有判据，逐条点名：
# · `AgentCreatedFiresStartupForCreateAndResumeForResume`：既有「创建公告起点」
#   判据 ⇒ M1 把 Startup 换成 Resume 同因。
# · `APreStepListenerCanRejectTheStepAndTheTurnEndsBlocked`／
#   `ClosesAnEnteredTurnAsBlockedWhenItsNextStepIsRejected`：既有两条
#   blocked 收口判据 ⇒ M2 同因。
# · `AppendsEachCallsContextsOnlyAfterAllToolResults`（§261）／
#   `ParksAResultContextUntilAnotherWakeupAfterAToolStepAbort`／
#   `RecordsBothResultsButNoInjectedContextWhenALaterCallAbortsTheBatch`（§262）：
#   都靠 post-execute 的 additionalContexts 落盘 ⇒ M3／M7 同因。
# · `DoesNotAnnounceInitialSameRouteEffortOnlyRejectedAbortedOrDisposedSteps`／
#   `SnapshotsPromptVariablesAndRequestRoutingTogetherThenDisposesItsListeners`／
#   `StopsAnsweringOnceTheRegisteringFiberIsDisposed`／`StopsFollowingAfterDispose`：
#   都判「fiber 卸载后监听器不再回答」⇒ M4 同因。
# · `DenyShortCircuitsDispatchIntoAnIsErrorResultTheModelSees`（§261）／
#   `PassesThroughNonJsonArgumentsWithoutCrashing`／
#   `UsesAnEmptyObjectWhenToolCallArgumentsAreEmpty`（§256）：
#   都挂 pre-execute 观察者 ⇒ M5 同因。
# · `ACancelDropsTheLatchedWakeSoItIsNotReplayed`／
#   `AnInjectedMessageDoesNotWakeTheDriver`：都判「Inject 不唤醒」⇒ M8 同因。
# ⚠️ M6 换了落点、第一轮没有实测红单 ⇒ 按实测不预判、不补；第二轮照日志收。
# ⚠️ M1／M2／M3／M4 是本片四条窄变异（各自只碰一条被测路），
#   宽变异 M5／M7／M8 如实记同因落点、不冒充判别性证明。
COLLATERAL = {
    "M1": ["AgentCreatedFiresStartupForCreateAndResumeForResume"],
    "M2": [
        "APreStepListenerCanRejectTheStepAndTheTurnEndsBlocked",
        "ClosesAnEnteredTurnAsBlockedWhenItsNextStepIsRejected",
    ],
    "M3": [
        "AppendsEachCallsContextsOnlyAfterAllToolResults",
        "ParksAResultContextUntilAnotherWakeupAfterAToolStepAbort",
        "RecordsBothResultsButNoInjectedContextWhenALaterCallAbortsTheBatch",
    ],
    "M4": [
        "DoesNotAnnounceInitialSameRouteEffortOnlyRejectedAbortedOrDisposedSteps",
        "SnapshotsPromptVariablesAndRequestRoutingTogetherThenDisposesItsListeners",
        "StopsAnsweringOnceTheRegisteringFiberIsDisposed",
        "StopsFollowingAfterDispose",
    ],
    "M5": [
        "DenyShortCircuitsDispatchIntoAnIsErrorResultTheModelSees",
        "PassesThroughNonJsonArgumentsWithoutCrashing",
        "UsesAnEmptyObjectWhenToolCallArgumentsAreEmpty",
    ],
    # /tmp/s273-mut2.log：M6 换落点后的 4 条同因既有落点，逐条点名
    # （§260 三条都读 `AgentPreStepPayload.Messages`；
    #  `PreservesEmptyNoCallDecisionsAndAnnouncesAnEmptyToolContinuation` 判空消息决定）。
    "M6": [
        "ADefaultNextEnterKeepsTheClaimedMessageUnchanged",
        "AnEnterWithAdditionalMessagesRecordsSeparateSources",
        "PreservesEmptyNoCallDecisionsAndAnnouncesAnEmptyToolContinuation",
        "ReportsTheCoordinatesOfInitialAndToolContinuationPreSteps",
    ],
    "M7": [
        "AppendsEachCallsContextsOnlyAfterAllToolResults",
        "ParksAResultContextUntilAnotherWakeupAfterAToolStepAbort",
        "RecordsBothResultsButNoInjectedContextWhenALaterCallAbortsTheBatch",
    ],
    "M8": [
        "ACancelDropsTheLatchedWakeSoItIsNotReplayed",
        "AnInjectedMessageDoesNotWakeTheDriver",
    ],
}

for _index, (_label, _patches, _expected) in enumerate(MUTATIONS):
    MUTATIONS[_index] = (_label, _patches, _expected + COLLATERAL.get(_label.split()[0], []))


def run(cmd, timeout=900, cwd=None):
    with open(OUT, "wb") as sink:
        try:
            done = subprocess.run(
                cmd, cwd=str(cwd or REPO), stdout=sink,
                stderr=subprocess.STDOUT, timeout=timeout)
        except subprocess.TimeoutExpired:
            for image in ("Dsh.AgentLoop.Tests.exe", "testhost.exe"):
                subprocess.run(["taskkill", "/F", "/IM", image], capture_output=True)
            partial = OUT.read_text(encoding="utf-8", errors="replace")
            return 124, f"<timeout after {timeout}s>\n{partial}"
    return done.returncode, OUT.read_text(encoding="utf-8", errors="replace")


def snapshot():
    if PRISTINE.exists():
        shutil.rmtree(PRISTINE)
    PRISTINE.mkdir(parents=True)
    for name, folder in SOURCES.items():
        destination = PRISTINE / name
        destination.mkdir(parents=True)
        for path in folder.glob("*.cs"):
            shutil.copy2(path, destination / path.name)


def restore():
    for name, folder in SOURCES.items():
        for path in folder.glob("*.cs"):
            shutil.copyfile(PRISTINE / name / path.name, path)
            os.utime(path, None)


def failed_tests(output):
    names = []
    for line in output.splitlines():
        stripped = line.strip()
        if stripped.endswith("[FAIL]"):
            names.append(stripped.split()[0].split("(")[0].split(".")[-1])
    return sorted(set(names))


def c294_names(output):
    """本次输出里以两个固定串为失败信息的 `[FAIL]` 判据名。

    ⚠️ `C294` 冷构建服务注册竞态的落点是随机的，按名字维护 `FLAKY` 永远补不全
    （§261 三轮、§263 三轮分别落在不同判据上）。改成**按症状**识别。
    """
    names = set()
    pending = None
    for line in output.splitlines():
        stripped = line.strip()
        if stripped.endswith("[FAIL]"):
            pending = stripped.split()[0].split("(")[0].split(".")[-1]
        elif pending is not None and (
                'service "llm" has no isolation label' in stripped
                or 'non-concurrent collections must have exclusive access' in stripped):
            names.add(pending)
            pending = None
        elif pending is not None and (
            stripped.startswith("Stack Trace:") or stripped.startswith("Finished:")):
            pending = None
    return names


def summary(output):
    for line in output.splitlines():
        match = re.search(r"Total:\s*(\d+), Errors:\s*(\d+), Failed:\s*(\d+), Skipped:\s*(\d+)", line)
        if match:
            total, errors, failed, skipped = (int(match.group(i)) for i in (1, 2, 3, 4))
            return f"Total: {total}, Errors: {errors}, Failed: {failed}, Skipped: {skipped}"
        match = re.search(r"失败:\s*(\d+)，通过:\s*(\d+)，已跳过:\s*(\d+)，总计:\s*(\d+)", line)
        if match:
            failed, passed, skipped, total = (int(match.group(i)) for i in (1, 2, 3, 4))
            return f"Total: {total}, Errors: 0, Failed: {failed}, Skipped: {skipped}"
    return None


def check_fragments():
    problems = 0
    for label, patches, _expected in MUTATIONS:
        for filename, old, _new in patches:
            path = FILES.get(filename)
            if path is None:
                print(f"{label}: UNKNOWN FILE {filename}", flush=True)
                problems += 1
                continue
            count = path.read_text(encoding="utf-8").count(old)
            if count != 1:
                print(f"{label}: fragment occurs {count}x: {old.strip()[:70]!r}", flush=True)
                problems += 1
    print(f"fragment check: {len(MUTATIONS)} mutations, {problems} problems", flush=True)
    return 0 if problems == 0 else 6


def main():
    if CHECK_ONLY:
        return check_fragments()
    try:
        handle = os.open(str(LOCK), os.O_CREAT | os.O_EXCL | os.O_WRONLY)
    except FileExistsError:
        print(f"ANOTHER RUN IN PROGRESS (lock: {LOCK}) -- 删掉锁文件再跑", flush=True)
        return 5
    os.write(handle, str(os.getpid()).encode("ascii"))
    os.close(handle)
    try:
        return run_all()
    finally:
        LOCK.unlink(missing_ok=True)


def run_all():
    for image in ("Dsh.AgentLoop.Tests.exe", "testhost.exe"):
        subprocess.run(["taskkill", "/F", "/IM", image], capture_output=True)
    subprocess.run(["dotnet", "build-server", "shutdown"], capture_output=True)

    snapshot()
    print(f"pristine snapshot: {sum(len(list((PRISTINE / n).iterdir())) for n in SOURCES)} files", flush=True)

    code, out = run(["dotnet", "build", str(TEST), "--nologo", "--no-incremental"])
    if code != 0:
        print("BASELINE BUILD FAILED -- aborting", flush=True)
        print(out[-3000:], flush=True)
        return 3

    code, out = run([str(RUNNER)], timeout=180, cwd=REPO)
    base = summary(out)

    def failed_count(text):
        match = re.search(r"Failed:\s*(\d+)", text or "")
        return int(match.group(1)) if match else None

    if code != 0 or base is None or failed_count(base) != 0:
        (OUT.parent / (STEM + "-baseline-first.txt")).write_text(
            out, encoding="utf-8", errors="replace")
        print("BASELINE RETRY -- 冷构建首跑偶发，重跑一次 exe（首次输出已另存）", flush=True)
        code, out = run([str(RUNNER)], timeout=180, cwd=REPO)
        base = summary(out)

    print(f"BASELINE TEST: {base or '<no summary line>'}", flush=True)
    if code != 0 or base is None or failed_count(base) != 0:
        print("BASELINE IS RED -- aborting", flush=True)
        print(out[-3000:], flush=True)
        return 4
    total = int(re.search(r"Total:\s*(\d+)", base).group(1))
    if total < TOTAL_FLOOR:
        print(f"BASELINE TOO SMALL: Total={total} < floor {TOTAL_FLOOR}", flush=True)
        return 7

    verdicts = []
    for label, patches, expected in MUTATIONS:
        if ONLY and label.split()[0] not in ONLY:
            continue
        restore()

        bad = None
        for filename, old, new in patches:
            target = FILES[filename]
            text = target.read_text(encoding="utf-8")
            count = text.count(old)
            if count != 1:
                bad = f"fragment occurs {count} times: {old.strip()[:70]!r}"
                break
            target.write_text(text.replace(old, new, 1), encoding="utf-8", newline="")
            os.utime(target, None)

        if bad is not None:
            print(f"{label}: INVALID -- {bad}", flush=True)
            verdicts.append((label, "INVALID", [], expected))
            continue

        code, out = run(["dotnet", "build", str(TEST), "--nologo", "--no-incremental"])
        if code != 0:
            errors = [line.strip() for line in out.splitlines() if "error" in line.lower()]
            (OUT.parent / (STEM + "-" + label.split()[0] + "-build.txt")).write_text(
                out, encoding="utf-8", errors="replace")
            print(f"{label}: BUILD FAILED -- {errors[:2]}", flush=True)
            verdicts.append((label, "BUILD-FAILED", [], expected))
            continue

        code, out = run([str(RUNNER)], timeout=180, cwd=REPO)
        if code == 124:
            tag = label.split()[0]
            (OUT.parent / (STEM + "-" + tag + "-timeout-first.txt")).write_text(
                out, encoding="utf-8", errors="replace")
            print(f"{label}: TIMEOUT RETRY -- 重跑一次 exe（首次输出已另存）", flush=True)
            code, out = run([str(RUNNER)], timeout=180, cwd=REPO)

        if code == 124:
            (OUT.parent / (STEM + "-" + label.split()[0] + "-timeout.txt")).write_text(
                out, encoding="utf-8", errors="replace")
            print(f"{label}: TIMEOUT -- 重跑仍挂住", flush=True)
            verdicts.append((label, "TIMEOUT", [], expected))
            continue

        tag = label.split()[0]

        def observed():
            return [name for name in failed_tests(out)
                    if name not in UNSTABLE.get(tag, set())]

        reds = observed()
        extra = [name for name in reds if name not in expected]
        # ⚠️ 按症状识别 `C294`：名字集合补不全随机落点（§261／§263 教训）。
        symptoms = c294_names(out)
        flaky = {name for name in extra if name in FLAKY or name in symptoms}
        if extra and len(flaky) == len(extra):
            (OUT.parent / (STEM + "-" + tag + "-flaky-first.txt")).write_text(
                out, encoding="utf-8", errors="replace")
            print(f"{label}: FLAKY RETRY -- extra 全为偶发 {sorted(flaky)}"
                  f"（症状命中 {len(symptoms)} 条），重跑一次 exe", flush=True)
            code, out = run([str(RUNNER)], timeout=180, cwd=REPO)
            reds = observed()
            extra = [name for name in reds if name not in expected]

        (OUT.parent / (STEM + "-" + tag + ".txt")).write_text(
            out, encoding="utf-8", errors="replace")

        state = "RED" if code != 0 or reds else "GREEN"
        missed = [name for name in expected if name not in reds]
        print(f"{label}: {state} | failed={reds} | missed={missed} | extra={extra}", flush=True)
        verdicts.append((label, state, reds, expected))

    restore()
    code, out = run(["dotnet", "build", str(TEST), "--nologo", "--no-incremental"])
    print(f"RESTORE BUILD: {'ok' if code == 0 else 'FAILED'}", flush=True)
    if code != 0:
        print(out[-3000:], flush=True)
        print("RESTORE TEST: skipped", flush=True)
    else:
        code, out = run([str(RUNNER)], timeout=180, cwd=REPO)
        restored = summary(out)
        if code != 0 or restored is None or failed_count(restored) != 0:
            (OUT.parent / (STEM + "-restore-first.txt")).write_text(
                out, encoding="utf-8", errors="replace")
            print("RESTORE RETRY -- 冷构建首跑偶发，重跑一次 exe（首次输出已另存）", flush=True)
            code, out = run([str(RUNNER)], timeout=180, cwd=REPO)
            restored = summary(out)
        print(f"RESTORE TEST: {restored or '<no summary line>'}", flush=True)

    print("\n===== VERDICT TABLE =====", flush=True)
    problems = 0
    for label, state, reds, expected in verdicts:
        missed = [name for name in expected if name not in reds]
        extra = [name for name in reds if name not in expected]
        if state != "RED" or missed or extra:
            problems += 1
        print(f"{label}: {state}", flush=True)
        print(f"    expected={expected}", flush=True)
        print(f"    missed={missed} extra={extra}", flush=True)

    reds = sum(1 for _label, state, _r, _e in verdicts if state == "RED")
    greens = sum(1 for _label, state, _r, _e in verdicts if state == "GREEN")
    print(f"\nRED={reds} GREEN={greens} OTHER={len(verdicts) - reds - greens}", flush=True)
    print(f"MUTATION SUITE: {'ALL DISCRIMINATING' if problems == 0 else f'{problems} PROBLEM(S)'}", flush=True)
    return 0 if problems == 0 else 8


if __name__ == "__main__":
    sys.exit(main())
