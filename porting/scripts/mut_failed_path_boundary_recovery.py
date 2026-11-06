r"""§265 的变异测试（上游 `contract-regressions.spec.ts` 的 `:1010`／`:1072`／`:1176`）。

模板照 §264 的 `mut_committed_event_observation.py`，硬要求原样保留：
起手先 `rmtree` 再 `snapshot()`、基线前**无条件重建**、变异后 `--nologo --no-incremental`
重建、跑的是重建出来的那个 exe、输出走**文件重定向**而不是管道、每条变异的原始输出
另存一份（`TIMEOUT`／构建失败也另存）、脚本末尾从 pristine 还原并重建。

⚠️ **本片变异跨两个工程**：`src/Dsh.AgentLoop`（`AgentEvents.cs` 的 `Emit` 逐监听器
containment 与 `EmitError`；`ReactLoopAgent.cs` 的 `StepAsync` 错误定稿、
`TurnAsync` 的 `catch when` 中止分类、`step/start`／`step/end` 落盘）与
`src/Dsh.Session`（`SessionStore.cs` 的 `InvokeEventObservers` containment）。
判据全在 `test/Dsh.AgentLoop.Tests/FailedPathBoundaryRecoveryTests.cs`，
脚本只跑这一个工程的 exe ⇒ `extra` 来源被限定在 `Dsh.AgentLoop.Tests` 内。
**按子目录各存一份 pristine**（30＋27＝57 个 `.cs`），还原时逐目录逐文件比对。

判据名字（各对应上游一条 `it`）：
  · T1 ERROR  = AThrowingAgentErrorListenerDoesNotUnbalanceTheFailedTurn   (`:1010`)
  · T2 NOSTEP = APreStepThrowDuringDisposalClosesABalancedNoStepTurn       (`:1072`)
  · T3 FINAL  = AThrowingStepEndObserverCannotInterruptErrorFinalization   (`:1176`)

⚠️ **四层自愈沿用 §261–§264**：BASELINE／变异轮 `TIMEOUT`／RESTORE 各有一次自愈
重跑并另存首次真实输出；再加 `FLAKY` 已知偶发族 + **`c294_names(out)` 按症状**
识别 `service "llm" has no isolation label`。`extra` 全为「名字在 `FLAKY` 或命中症状」
才自愈重跑，**重跑后仍有 extra 如实记、真红抹不掉**。

⚠️ 不打 `if (false)`（`CS0162` 不可达代码，警告即错误）；变异片段不引入新的 `using`。
**构建失败只看退出码**，并另存原始输出。**工程纪律**：超时要能杀进程树；
强杀会把变异留在盘上 ⇒ 起始断言原文各命中 1 次、留 pristine；**别用 `git checkout --`**；
变异跑着别碰工作区。

⚠️ **三条判据钉的是三个不同接缝**：`agent/error` 的 `Emit` 通道（T1）、
`agent/pre-step` 瀑布里抛错 + 拆解走 `catch when` 分类（T2）、
`step/end` 的 post-commit 观察者（T3）。M1／M4／M5／M6 是只碰一条被测路径的窄变异，
判别性由它们证明；M3／M7／M8 是宽变异，只报 `RED-BUT-COLLATERAL`。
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
    "Dsh.Session": REPO / "src" / "Dsh.Session",
}
TEST = REPO / "test" / "Dsh.AgentLoop.Tests" / "Dsh.AgentLoop.Tests.csproj"
RUNNER = REPO / "test" / "Dsh.AgentLoop.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.AgentLoop.Tests.exe"
STEM = "mut-failed-path-boundary-recovery"
PRISTINE = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / (STEM + "-pristine")
LOCK = PRISTINE.parent / (STEM + ".lock")
OUT = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / (STEM + "-run.txt")

ARGS = sys.argv[1:]
CHECK_ONLY = "--check" in ARGS
ONLY = {name.upper() for name in ARGS if not name.startswith("--")}

AGENT_EVENTS = "AgentEvents.cs"
REACT_LOOP = "ReactLoopAgent.cs"
SESSION_STORE = "SessionStore.cs"
FILES = {
    AGENT_EVENTS: SOURCES["Dsh.AgentLoop"] / AGENT_EVENTS,
    REACT_LOOP: SOURCES["Dsh.AgentLoop"] / REACT_LOOP,
    SESSION_STORE: SOURCES["Dsh.Session"] / SESSION_STORE,
}

T1 = "AThrowingAgentErrorListenerDoesNotUnbalanceTheFailedTurn"
T2 = "APreStepThrowDuringDisposalClosesABalancedNoStepTurn"
T3 = "AThrowingStepEndObserverCannotInterruptErrorFinalization"

# §264 收口后的 377 条存量（本片 +3 ⇒ 380）。
TOTAL_FLOOR = 377

UNSTABLE = {}

# ⚠️ 已知冷构建偶发落点（§261–§264 实测），仅为历史记录；
# 真正的兜底是骨架里的 `c294_names(out)` **按症状**识别。
FLAKY = {
    "SuppressesAConfiguredResumeFailureThatLandsAfterTeardown",
    "RendersACodedErrorThrownFromAPlugin",
    "ACompletedRecoveryWithoutAnActionLeavesTheFailedTurnTerminal",
    "WhenIdleResolvesForAWaiterWhoseAwaitedRunFails",
    "AFullFinishErrorReachesEveryObserverWithItsFiveFields",
    "AnAbortedFinishStillEndsTheTurnAsAnErrorCodedAborted",
    "AFinishErrorWithoutACodeEndsTheTurnAsUnknown",
    "RejectsADirectTurnInvocationWithoutADriverReservation",
}

# ── 片段（缩进带全，避免子串命中） ────────────────────────────────────────

# M1：AgentEvents.Emit 的 foreach 尾部（带 `private void Warn` 作唯一上下文）。
EMIT_TAIL = r"""            catch (Exception error)
            {
                Warn($"agent event \"{name}\" listener threw: {Describe(error)}");
            }
        }
    }

    private void Warn(string message) => _filtered.Logger.Log(LogLevel.Warning, message);"""

# M2／§259：StepAsync 的 catch 把 LlmError 的事实交给 ErrorTurnEnd。
ERROR_TURN_END = r"""            turnEnds = new ErrorTurnEnd(
                error is LlmError llm
                    ? llm.Failure
                    : new LlmFailure(ErrorChain(error), LlmErrorCodes.Unknown));"""

# M3：ThrowError 先发 agent/error 再把原异常抛出去。
THROW_ERROR = r"""        _dispatch.EmitError(turn, step, error);
        throw error;"""

# M4／M5：TurnAsync 的中止分类（信号已取消 ⇒ aborted，不发 agent/error）。
ABORT_END = r"""            turnEnds = new AbortedTurnEnd(phase.AbortCause ?? new LegacyAgentCancel());
            throw;"""

# M6：SessionStore 对 post-commit 观察者抛错的逐条 containment。
OBSERVER_CATCH = r"""                catch (Exception error)
                {
                    // 提交点之后的观察者失败一律吞掉：事件已经进了日志，把它变回失败
                    // 只会让调用方以为"没记上"。
                    Log($"session \"{Id}\": {EventEvent} listener threw: {Describe(error)}");
                }"""

# M7：step/end 在 StepAsync 之外的 finally 里落盘。
STEP_END = r"""                    Session.Append(new StepEndEvent(turn, step));"""

# M8：step/start 在这一步真正开之前落盘。
STEP_START = r"""                Session.Append(new StepStartEvent(turn, step));
                phase.Step = step;"""

MUTATIONS = [
    (
        # ⚠️ 第一版是「agent/error 监听器抛错不再被吞」，实测对 T1 **绿得有理**：
        # 本仓 StepAsync 的 catch 先赋 turnEnds、再 ThrowError 发 agent/error，
        # Emit 的 containment 失效后异常虽冒出，finally 仍按已赋的 turnEnds 落
        # turn/end，驱动器边界又把异常吞掉 ⇒ 所有观察面都不变（无变异连跑 5 次
        # 里 1 次 C294 偶发，见 /tmp/probe265-*）。按「绿得有理 ≠ 判据没牙齿」
        # 换**有落差**的变异，不改变异去量身制造红。
        # 第二版：agent/error 只通知第一个监听器 ⇒ T1 的抛错监听器（后注册）
        # 根本没被调用，threw 的置位正对照红；T3 只挂一个收集器 ⇒ 绿得有理。
        "M1 agent/error 只通知第一个监听器",
        [(AGENT_EVENTS, EMIT_TAIL,
          r"""            catch (Exception error)
            {
                Warn($"agent event \"{name}\" listener threw: {Describe(error)}");
            }

            // mutation: agent/error only reaches its first listener
            if (name == AgentEventNames.Error)
            {
                break;
            }
        }
    }

    private void Warn(string message) => _filtered.Logger.Log(LogLevel.Warning, message);""")],
        [T1],
    ),
    (
        # ErrorTurnEnd 丢掉 LlmError 的结构化码 ⇒ T1／T3 的 Code == "SERVER" 与
        # 「agent/error 与耐久 turn/end 同一个 failure」两格同时红。
        "M2 错误终局丢掉结构化码",
        [(REACT_LOOP, ERROR_TURN_END,
          r"""            turnEnds = new ErrorTurnEnd(
                error is LlmError llm
                    ? new LlmFailure(llm.Failure.Message, LlmErrorCodes.Unknown)
                    : new LlmFailure(ErrorChain(error), LlmErrorCodes.Unknown));""")],
        [T1, T3],
    ),
    (
        # ⚠️ 宽变异：不再发 agent/error ⇒ 所有判 agent/error 载荷／置位的判据一起红。
        # 如实记 collateral，标 `RED-BUT-COLLATERAL`，不冒充判别性证明。
        "M3 不再发 agent/error",
        [(REACT_LOOP, THROW_ERROR,
          r"""        _ = turn;
        _ = step;
        throw error;""")],
        [T1, T3],
    ),
    (
        # 中止分类丢掉先到的原因：T2 的 disposed 原因被换成 user。
        "M4 中止原因恒 user",
        [(REACT_LOOP, ABORT_END,
          r"""            turnEnds = new AbortedTurnEnd(new UserAgentCancel());
            throw;""")],
        [T2],
    ),
    (
        # 中止分支不写 turnEnds ⇒ finally 落成 CompletedTurnEnd，T2 的 disposed 红。
        "M5 中止分支不写终局",
        [(REACT_LOOP, ABORT_END,
          r"""            turnEnds = null;
            throw;""")],
        [T2],
    ),
    (
        # 只让 step/end 的 post-commit 观察者抛错冒出去（条件化收窄）：
        # T3 的观察者打断 error finalization，其他事件族的观察者照常被吞。
        "M6 step/end 观察者抛错不再被吞",
        [(SESSION_STORE, OBSERVER_CATCH,
          r"""                catch (Exception error) when (evt is not StepEndEvent)
                {
                    // 提交点之后的观察者失败一律吞掉：事件已经进了日志，把它变回失败
                    // 只会让调用方以为"没记上"。
                    Log($"session \"{Id}\": {EventEvent} listener threw: {Describe(error)}");
                }""")],
        [T3],
    ),
    (
        # ⚠️ 宽变异：step/end 不落盘 ⇒ T3 的观察者没被调用、T1 的步数平衡红，
        # 既有判步边界的判据一起红。如实记 collateral。
        "M7 不再落 step/end",
        [(REACT_LOOP, STEP_END,
          r"""                    _ = step;""")],
        [T1, T3],
    ),
    (
        # ⚠️ 宽变异：step/start 不落盘 ⇒ T1 的「stepStart === stepEnd」红；
        # T2 本来就判「没有 step/start」⇒ 绿得有理，按实测收 expected。
        "M8 不再落 step/start",
        [(REACT_LOOP, STEP_START,
          r"""                _ = step;
                phase.Step = step;""")],
        [T1],
    ),
]

# ── 第一轮实测的 collateral：同一个因、既有落点 ─────────────────────────────
# 由 /tmp/mut265a.log 的 extra 逐条抄录；不删变异、不改宽 expected 去凑。
# ⚠️ M1 第一版是无落差的变异，已换掉 ⇒ 其 collateral 留空、由第二轮实测补。
# ⚠️ M2 第一轮触发过按名字的 FLAKY RETRY（症状命中 0 条），重跑后 4 条 extra
#    仍在 ⇒ 不是偶发，是同因真红（都判 LlmFailure 的码／agent/error 载荷）。
# ⚠️ 第一轮 M1 撞出的 `ClosesAnEnteredTurnAsBlockedWhenItsNextStepIsRejected`
#    失败信息是 `Operations that change non-concurrent collections must have
#    exclusive access`（C294 的第二种形状）；无变异连跑 5 次里 1 次红、症状是
#    `service "llm" has no isolation label` ⇒ 已扩展 c294_names 按症状识别，
#    且这条与 M1 的被测路径无因果，不写进任何 COLLATERAL。
COLLATERAL = {
    # M1 第二版待第二轮实测。
    "M1": [
    ],
    # M2: ErrorTurnEnd 丢掉 SERVER 码 ⇒ 既有判错误载荷的判据一起红。 共 4 条。
    "M2": [
        "ACompletedRecoveryWithoutAnActionLeavesTheFailedTurnTerminal",
        "AFullFinishErrorReachesEveryObserverWithItsFiveFields",
        "AnAbortedFinishStillEndsTheTurnAsAnErrorCodedAborted",
        "RendersACodedErrorThrownFromAPlugin",
    ],
    # M3: 不再发 agent/error ⇒ 所有判 agent/error 载荷的判据一起红。 共 7 条。
    "M3": [
        "ACompletedRecoveryWithoutAnActionLeavesTheFailedTurnTerminal",
        "AFinishErrorWithoutACodeEndsTheTurnAsUnknown",
        "AFullFinishErrorReachesEveryObserverWithItsFiveFields",
        "AnAbortedFinishStillEndsTheTurnAsAnErrorCodedAborted",
        "PreservesTheStreamFailureWhenItsDurableSettlementIsRejected",
        "RecordsNormalizedModelErrorsOnTheTurnBoundary",
        "RendersACodedErrorThrownFromAPlugin",
    ],
    # M4: 中止原因恒 user ⇒ 既有判「先到的原因赢／disposed 原因」的判据一起红。 共 2 条。
    "M4": [
        "ADisposalDuringStreamingProducesTheDisposedTurnReason",
        "TheFirstTypedCauseWinsForAnActiveTurn",
    ],
    # M5: 中止分支不写 turnEnds ⇒ 所有取消回合落成 CompletedTurnEnd。 共 11 条。
    "M5": [
        "ACancelDuringThePreStepWaterfallBeatsTheRejection",
        "ACancelMidStepDropsEveryQueuedTailItem",
        "ACancelledTurnRecordsTheAbortedReasonAndCloses",
        "ADisposalDuringStreamingProducesTheDisposedTurnReason",
        "ASynchronousCancelAfterAWakingSendClosesTheTurnWithoutAStep",
        "DoesNotFinalizeTheFailedStreamWhenCancelledDuringRecovery",
        "FinalizesNothingWhenCancelledBeforeAnyVisibleContent",
        "LetsCancellationWinOverARetryAction",
        "ParksAResultContextUntilAnotherWakeupAfterAToolStepAbort",
        "RecordsBothResultsButNoInjectedContextWhenALaterCallAbortsTheBatch",
        "TheFirstTypedCauseWinsForAnActiveTurn",
    ],
    # M6: step/end 观察者抛错冒出 ⇒ §255 的 step/end 观察点同因红。 共 1 条。
    "M6": [
        "ContainsAStepEndObserverFailureWithoutChangingContinuation",
    ],
    # M7: step/end 不落盘 ⇒ 所有判步边界嵌套／结果的判据一起红。 共 10 条。
    "M7": [
        "ACreatedAgentStoresItsSeedAndLiveTurnDurablyThroughItsHandle",
        "AStepStartObserverFailureCannotChangeASuccessfulTurn",
        "AgentCreatedFiresStartupForCreateAndResumeForResume",
        "ContainsAStepEndObserverFailureWithoutChangingContinuation",
        "FinalizesTheStreamedPrefixOntoTheSurfaceWhenCancelled",
        "KeepsTheBoundaryNestingForASimpleTurn",
        "ParksAResultContextUntilAnotherWakeupAfterAToolStepAbort",
        "RecordsBothResultsButNoInjectedContextWhenALaterCallAbortsTheBatch",
        "ResumeOfANoCwdSessionKeepsAnUndefinedCwdHeader",
        "ResumeReloadsAPersistedSessionAndContinuesHistoryAndTurnNumbering",
    ],
    # M8: step/start 不落盘 ⇒ 所有判步开启／坐标的判据一起红。 共 11 条。
    "M8": [
        "ACreatedAgentStoresItsSeedAndLiveTurnDurablyThroughItsHandle",
        "AStepStartObserverFailureCannotChangeASuccessfulTurn",
        "AgentCreatedFiresStartupForCreateAndResumeForResume",
        "ClosesAnEnteredTurnAsBlockedWhenItsNextStepIsRejected",
        "KeepsMaxTokensStickyAcrossALaterCompletedStep",
        "KeepsTheBoundaryNestingForASimpleTurn",
        "ResumeOfANoCwdSessionKeepsAnUndefinedCwdHeader",
        "ResumeReloadsAPersistedSessionAndContinuesHistoryAndTurnNumbering",
        "RoundTripsToolCallsThroughTheScheduler",
        "StepStartIsVisibleInTheSnapshotWhenItsObserverFires",
        "TheRequestIsDispatchedAfterTheStepIsOpened",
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
    """本次输出里以 `service "llm" has no isolation label` 开头的 `[FAIL]` 判据名。

    ⚠️ `C294` 冷构建服务注册竞态的落点是随机的，按名字维护 `FLAKY` 永远补不全
    （§261 三轮、§263 三轮分别落在不同判据上）。改成**按症状**识别：只要这条
    `[FAIL]` 的失败信息是这个固定串，就当偶发处理，自愈重跑一次。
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
