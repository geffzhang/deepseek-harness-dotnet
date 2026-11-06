r"""§266 的变异测试（上游 `contract-regressions.spec.ts` 的 `:319`／`:346`／`:406`）。

模板照 §265 的 `mut_failed_path_boundary_recovery.py`，硬要求原样保留：
起手先 `rmtree` 再 `snapshot()`、基线前**无条件重建**、变异后 `--nologo --no-incremental`
重建、跑的是重建出来的那个 exe、输出走**文件重定向**而不是管道、每条变异的原始输出
另存一份（`TIMEOUT`／构建失败也另存）、脚本末尾从 pristine 还原并重建。

⚠️ **本片变异只在 `src/Dsh.AgentLoop` 一个工程**（30 个 `.cs` 一份 pristine）：
`AgentEvents.cs` 的 `SerialTurnStoppingAsync` / `EmitStatus` / `EmitError`、
`ReactLoopAgent.cs` 的 `Steer` / 收口再检查 / `ErrorChain` / `SetPhase` / `ThrowError`、
`AgentRegistry.cs` 的拆除清理。判据全在
`test/Dsh.AgentLoop.Tests/LateExtensionPointContainmentTests.cs`，
脚本只跑这一个工程的 exe ⇒ `extra` 来源被限定在 `Dsh.AgentLoop.Tests` 内。

判据名字（各对应上游一条 `it`）：
  · T1 STEER  = ASteerFromATurnStoppingListenerContinuesTheSameTurn                        (`:319`)
  · T2 THROW  = AThrowingTurnStoppingListenerEndsTheTurnWithAnErrorAndTheLoopSurvives    (`:346`)
  · T3 STATUS = AThrowingStatusListenerCannotBreakDisposalOrLeakTheRegistryEntry         (`:406`)

⚠️ **四层自愈沿用 §261–§265**：BASELINE／变异轮 `TIMEOUT`／RESTORE 各有一次自愈
重跑并另存首次真实输出；`FLAKY` 已知偶发族 ＋ **`c294_names(out)` 按症状族**
识别两种形状（`service "llm" has no isolation label` 与
`non-concurrent collections must have exclusive access`）。
`extra` 全为偶发才自愈重跑，**重跑后仍有 extra 如实记、真红抹不掉**。

⚠️ 不打 `if (false)`（`CS0162` 不可达代码，警告即错误）；变异片段不引入新的 `using`。
**构建失败只看退出码**并另存原始输出。**工程纪律**：超时要能杀进程树；
强杀会把变异留在盘上 ⇒ 起始断言原文各命中 1 次、留 pristine；**别用 `git checkout --`**；
变异跑着别碰工作区。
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
}
TEST = REPO / "test" / "Dsh.AgentLoop.Tests" / "Dsh.AgentLoop.Tests.csproj"
RUNNER = REPO / "test" / "Dsh.AgentLoop.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.AgentLoop.Tests.exe"
STEM = "mut-late-extension-point-containment"
PRISTINE = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / (STEM + "-pristine")
LOCK = PRISTINE.parent / (STEM + ".lock")
OUT = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / (STEM + "-run.txt")

ARGS = sys.argv[1:]
CHECK_ONLY = "--check" in ARGS
ONLY = {name.upper() for name in ARGS if not name.startswith("--")}

AGENT_EVENTS = "AgentEvents.cs"
REACT_LOOP = "ReactLoopAgent.cs"
AGENT_REGISTRY = "AgentRegistry.cs"
FILES = {
    AGENT_EVENTS: SOURCES["Dsh.AgentLoop"] / AGENT_EVENTS,
    REACT_LOOP: SOURCES["Dsh.AgentLoop"] / REACT_LOOP,
    AGENT_REGISTRY: SOURCES["Dsh.AgentLoop"] / AGENT_REGISTRY,
}

T1 = "ASteerFromATurnStoppingListenerContinuesTheSameTurn"
T2 = "AThrowingTurnStoppingListenerEndsTheTurnWithAnErrorAndTheLoopSurvives"
T3 = "AThrowingStatusListenerCannotBreakDisposalOrLeakTheRegistryEntry"

# §265 收口后的 380 条存量（本片 +3 ⇒ 383）。
TOTAL_FLOOR = 380

# ⚠️ 第二轮实测：M6 的 `AFinishErrorWithoutACodeEndsTheTurnAsUnknown` 失败信息是
# `service "llm" has no isolation label`、堆栈在 `ReflectService.Register`
# ⇒ `C294` 冷构建竞态，与 M6 的被测路径（`AgentEvents.Emit` 的 catch）无因果；
# 基线／还原 383 全绿、§265 已做过无变异连跑 5 次红 1 次的同族验证。
# 按 §252 按变异标号剔除（第二层）；`c294_names(out)` 的按症状自愈仍是兜底。
UNSTABLE = {"M6": {"AFinishErrorWithoutACodeEndsTheTurnAsUnknown"}}

# ⚠️ 已知冷构建偶发落点（§261–§265 实测），仅为历史记录；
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
}

# ── 片段（缩进带全，避免子串命中） ────────────────────────────────────────

# M1：agent/turn-stopping 的串行分发（上游两条都从这一条链进来）。
SERIAL_STOP = r"""        object?[] args = [new AgentTurnStoppingPayload { Agent = _agent, Turn = turn, Signal = signal }];
        return _filtered.SerialAsync(AgentEventNames.TurnStopping, args);"""

# M2：Steer 投递目标（§264 M6 同款）。
STEER = r"""    public void Steer(UserMessage message) => Send(message, InboxTarget.NextStep, true);"""

# M3：收口之后**再看一次队列**的那一格（上游注释点明不能与上一处合并）。
BREAK_CHECK = r"""                if (turnEnds is not null && Inbox.NextStep.Count == 0)
                {
                    break;
                }

                target = InboxTarget.NextStep;"""

# M4：错误定稿把非 LlmError 压成 UNKNOWN 码时取的文案。
ERROR_CHAIN = r"""                    : new LlmFailure(ErrorChain(error), LlmErrorCodes.Unknown));"""

# M5：ThrowError 先发 agent/error 再把原异常抛出去。
THROW_ERROR = r"""        _dispatch.EmitError(turn, step, error);
        throw error;"""

# M6（第二版）：AgentEvents.Emit 对监听器抛错的逐条 containment。
# ⚠️ 第一版（改 EmitStatus 载荷／SetPhase 不发通知）两版都让整份 TIMEOUT ——
# `agent/status` 通知被 `ResumeLineageAndReloadTests` 等夹具当**状态机输入**
# 等 Idle，改内容或干脆不发会永远等不到（§? 「只读 getter 也可能被当状态机输入」）。
# 按 §253 **换落点**：只让 status 通道的监听器抛错冒出去，通知本身照发。
EMIT_CATCH = r"""            catch (Exception error)
            {
                Warn($"agent event \"{name}\" listener threw: {Describe(error)}");
            }"""

# M7：SetPhase 只在对外可见状态真的变了才发通知。
SET_PHASE = r"""        if (status != previousStatus)
        {
            _dispatch.EmitStatus(status);
        }"""

# M8：注册表拆除时按条目身份删除。
REGISTRY_REMOVE = r"""            _store.Remove(entry.Id);"""

MUTATIONS = [
    (
        # turn-stopping 串行链彻底不分发 ⇒ T1 的 steer 不发生、T2 的抛错不发生。
        "M1 不再分发 turn-stopping",
        [(AGENT_EVENTS, SERIAL_STOP,
          r"""        object?[] args = [new AgentTurnStoppingPayload { Agent = _agent, Turn = turn, Signal = signal }];
        _ = args;
        return Task.CompletedTask;""")],
        [T1, T2],
    ),
    (
        # Steer 改投 next-turn ⇒ 第二次请求不会在**同一个回合**带走那条文本。
        "M2 steer 改投 next-turn",
        [(REACT_LOOP, STEER,
          r"""    public void Steer(UserMessage message) => Send(message, InboxTarget.NextTurn, true);""")],
        [T1],
    ),
    (
        # 把「收口之后再看一次队列」那一格与上一处合并：steer 出来的 next-step
        # 不再让同一回合续步（上游 :488 注释明写不能合并）。
        "M3 收口后不再看队列",
        [(REACT_LOOP, BREAK_CHECK,
          r"""                if (turnEnds is not null)
                {
                    break;
                }

                target = InboxTarget.NextStep;""")],
        [T1],
    ),
    (
        # 错误文案不再来自抛出的异常 ⇒ T2 的 message 字面量红。
        "M4 错误终局丢掉异常文案",
        [(REACT_LOOP, ERROR_CHAIN,
          r"""                    : new LlmFailure("mutated error chain", LlmErrorCodes.Unknown));""")],
        [T2],
    ),
    (
        # ⚠️ 宽变异：不再发 agent/error ⇒ T2 的载荷置位与既有判据一起红。
        "M5 不再发 agent/error",
        [(REACT_LOOP, THROW_ERROR,
          r"""        _ = turn;
        _ = step;
        throw error;""")],
        [T2],
    ),
    (
        # 只让 agent/status 这一条通道的监听器抛错冒出去（条件化收窄）：
        # T3 的监听器在 SetPhase(Idle)（TurnAsync 的 finally）里抛错不再被吞，
        # driver.TrySetResult() 走不到 ⇒ Promptly(WhenIdleAsync()) 有界超时变红，
        # 不会像第一版那样让整份无限挂住。通知内容照常发，状态机输入没被改坏。
        "M6 status 监听器抛错不再被吞",
        [(AGENT_EVENTS, EMIT_CATCH,
          r"""            catch (Exception error) when (name != AgentEventNames.Status)
            {
                Warn($"agent event \"{name}\" listener threw: {Describe(error)}");
            }""")],
        [T3],
    ),
    (
        # T2 的另一格：错误终局的 UNKNOWN 码被换掉（与 M4 的文案互补，
        # 两条分别钉 message 与 code）。
        "M7 错误终局丢掉 UNKNOWN 码",
        [(REACT_LOOP, ERROR_CHAIN,
          r"""                    : new LlmFailure(ErrorChain(error), LlmErrorCodes.Aborted));""")],
        [T2],
    ),
    (
        # ⚠️ 宽变异：拆除时不删条目 ⇒ T3 的注册表泄漏，所有生命周期判据一起红。
        "M8 拆除不删注册表条目",
        [(AGENT_REGISTRY, REGISTRY_REMOVE,
          r"""            // mutation: keep the entry""")],
        [T3],
    ),
]

# ── 第一轮实测的 collateral：同一个因、既有落点 ─────────────────────────────
# 由 /tmp/mut266a.log 的 extra 逐条抄录；不删变异、不改宽 expected 去凑。
# ⚠️ M6／M7 第一版两版都 TIMEOUT，已按 §253 **换落点**（不改夹具、不删变异），
#    其 collateral 留空、由第二轮实测补。
# ⚠️ M3 首跑 TIMEOUT、自愈重跑稳定 RED（首次输出已另存）⇒ 按 §252 保留变异，
#    不改宽 expected；第二轮继续观察是否稳定。
COLLATERAL = {
    # M1: turn-stopping 串行链不分发 ⇒ 既有依赖它的判据一起红。 共 3 条。
    "M1": [
        "ClosesAnEnteredTurnAsBlockedWhenItsNextStepIsRejected",
        "DispatchesSerialListenersWithTheFusedAgentSubject",
        "KeepsMaxTokensStickyAcrossALaterCompletedStep",
    ],
    # M2: steer 改投 next-turn ⇒ §264 的 splice 载荷／claim 判据与黏性判据一起红。 共 3 条。
    "M2": [
        "DurableInboxSplicesCarryExactMessagesAndClaimedSteerKeepsItsSource",
        "KeepsMaxTokensStickyAcrossALaterCompletedStep",
        "RecordsEachAdmittedNextStepBatchBeforeTheFollowingClaim",
    ],
    # M3: 收口后不看队列 ⇒ 既有 turn-stopping steer 族一起红。 共 2 条。
    "M3": [
        "ClosesAnEnteredTurnAsBlockedWhenItsNextStepIsRejected",
        "KeepsMaxTokensStickyAcrossALaterCompletedStep",
    ],
    # M4: 错误文案换成固定串 ⇒ 所有判 errorChain 文案的判据一起红。 共 4 条。
    "M4": [
        "AnAgentWithoutProviderOrModelFailsWithAClearError",
        "DoesNotEmitAnEndFrameWhenDispatchThrowsBeforeStart",
        "DoesNotRetryWhenTheRecoveryListenerFails",
        "ThrowsWhenToolCallsArriveWithoutTheToolsService",
    ],
    # M5: 不再发 agent/error ⇒ 所有判 agent/error 载荷的判据一起红。 共 9 条。
    "M5": [
        "ACompletedRecoveryWithoutAnActionLeavesTheFailedTurnTerminal",
        "AFinishErrorWithoutACodeEndsTheTurnAsUnknown",
        "AFullFinishErrorReachesEveryObserverWithItsFiveFields",
        "AThrowingAgentErrorListenerDoesNotUnbalanceTheFailedTurn",
        "AThrowingStepEndObserverCannotInterruptErrorFinalization",
        "AnAbortedFinishStillEndsTheTurnAsAnErrorCodedAborted",
        "PreservesTheStreamFailureWhenItsDurableSettlementIsRejected",
        "RecordsNormalizedModelErrorsOnTheTurnBoundary",
        "RendersACodedErrorThrownFromAPlugin",
    ],
    # M6: status 监听器抛错冒出 ⇒ `AgentEventsTests` 直接喂 `EmitStatus` 的那条
    # 同步抛错监听器也一起冒（堆栈就在 `AgentEvents.Emit`），同一个因。 共 1 条。
    "M6": [
        "ContainsEachSynchronousThrowAndReturnedTaskFailure",
    ],
    # M7 第二版待第二轮实测。
    "M7": [
    ],
    # M8: 拆除不删注册表条目 ⇒ 所有生命周期／注册表判据一起红（最宽变异，
    #     RED-BUT-COLLATERAL，不冒充判别性证明）。 共 24 条。
    "M8": [
        "AConfigCreatePublishFailureSwallowsARejectingClose",
        "ADisposalDuringStreamingProducesTheDisposedTurnReason",
        "ARejectingFinalWriterCloseReleasesTheRegistriesThenRejectsDisposal",
        "AResumedSessionStoresItsRepairSuffixDurablyBeforePublication",
        "AThrowingSessionCreatedListenerDisposesTheScope",
        "AnUnloadIsAStructuralCoOwnerOfEveryLiveAgent",
        "CancelsAnExactIdReloadWhileThePriorLifecycleIsStillDraining",
        "CombinesAMachineTeardownFailureWithACloseFailureIntoOneRejection",
        "DefersADetachRequestedByACreationListenerUntilThatDispatchUnwinds",
        "DisposingTheLoopFiberMidTurnStopsTheLoop",
        "LetsTheFinalEnterArbitrateConcurrentSameIdCreation",
        "OwnerUnloadDrainsBeforeUnregisteringAndBeforeDetachingTheSession",
        "PairsAnnouncementsWhenCreationAbortsPublication",
        "RegistersExactEntriesEmitsThePairedLifecycleAndRejectsADuplicateId",
        "ReopensIdsOnlyAfterThePriorPrivateScopeFinishesQuiescing",
        "ResolvesTheSameLiveAgentForBothLookupsAndWithdrawsThemWithTheOwner",
        "RestoresAMaterializedExactIdAcrossAnAgentLoopOnlyReload",
        "RollsBackAnAsynchronousCreationRejectionAndContainsEveryDisposalListenerFailure",
        "RollsBackBothRegistriesAndTheScopeWhenCreationFailsAsynchronously",
        "RollsBackTheEntryAndPairsAPartiallyDeliveredCreationWhenAListenerThrows",
        "RollsBackWhenPublicationThrows",
        "SeparatesEntryFromAnnouncementAndAStaleDetachCannotRemoveAReplacement",
        "TracksRuntimeCreatorOwnershipSeparatelyFromRegistryOrder",
        "WaitsForADrainingExactIdLifecycleDuringAnOverlappingReload",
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
