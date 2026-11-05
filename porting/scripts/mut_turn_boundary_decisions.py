r"""§258 的变异测试（上游 `coverage-edges.spec.ts` 的 `:202`／`:482`／`:490`）。

模板照 §257 的 `mut_failed_turn_settlement.py`，硬要求原样保留：
起手先 `rmtree` 再 `snapshot()`、基线前**无条件重建**、变异后 `--nologo --no-incremental`
重建、跑的是重建出来的那个 exe、输出走**文件重定向**而不是管道、每条变异的原始输出
另存一份（`TIMEOUT` 也另存）、脚本末尾从 pristine 还原并重建。

⚠️ **本片变异全在 `src/Dsh.AgentLoop` 一个工程**（`AgentLoop.cs` 的拆解取消／摘代理、
`ReactLoopAgent.cs` 的入口守卫／abort 收口／blocked 收口／turn-stopping、
`PreparedStep.cs` 的 `Rejected`）。判据全在
`test/Dsh.AgentLoop.Tests/TurnBoundaryDecisionsTests.cs`，脚本只跑这一个工程的 exe。

判据名字（各对应上游一条 `it`）：
  · T1 DISPOSED = ADisposalDuringStreamingProducesTheDisposedTurnReason              (`:202`)
  · T2 GUARD    = RejectsADirectTurnInvocationWithoutADriverReservation             (`:482`)
  · T3 BLOCKED  = ClosesAnEnteredTurnAsBlockedWhenItsNextStepIsRejected             (`:490`)

⚠️ **T1 的两个接缝**：M1 打拆解那一侧的 `Cancel(new DisposedAgentCancel())`，
M2 打 abort catch 里「用 `phase.AbortCause` 还是兜底 `Legacy`」的那一格。
M8 是 `RED-BUT-COLLATERAL` 宽变异（`detachAgent` 是所有「拆解后注册表为空」判据的
公共落点，§255 M8 实测过 15 条、本片 16 条），只用来钉 T1 的补格，不冒充判别性证明。

⚠️ **T2 的两条窄变异都不碰状态机**：M3 换文案、M4 换异常类型，
反射调 `private TurnAsync()` 时守卫立即抛，不会挂。

⚠️ **T3 的三条各打一环**：M5 打 `BlockedTurnEnd` 的赋值，M6 打
`SerialTurnStoppingAsync`（不给它就无法触发第二次 pre-step），
M7 打 `PreparedStep.Rejected` 的判定（反转后 `prepared.Enter!` 为 null ⇒ 回合 error 收口）。

⚠️ **不打 `if (false)`**（`CS0162` 不可达代码，警告即错误）；改条件一律写"判断反转"
或"换掉那一格的值"。变异片段不引入新的 `using`。
⚠️ **被替换掉的局部变量要 `_ = x;` 消耗**，否则 CS0219（警告即错误）。

⚠️ **冷构建首跑偶发**：第一轮 `/tmp/mut258a.log` 的基线红在**既有判据**
`FailedTurnSettlementTests.WhenIdleResolvesForAWaiterWhoseAwaitedRunFails`
（`service "llm" has no isolation label`），而不是本片新增的任何一条；
紧接着全工程 exe 359 全绿、两个单类分别 3/3 全绿 ⇒ 是 `--no-incremental`
冷构建后 `ctx.Plugin` 服务注册竞态的偶发（C294 同形），按「偶发红不 A/B 不归因」
给基线一次自愈重跑并另存首次输出；真红两次都红，仍会 abort。

**工程纪律**：超时要能杀进程树（输出进临时文件 ＋ `taskkill /F /T`）；强杀会把变异留在盘上
⇒ 起始断言原文各命中 1 次、留 pristine；**别用 `git checkout --`**；变异跑着别碰工作区。
**构建失败只看退出码**（§257 M1 的子串误报教训），并另存原始输出。
"""

import os
import re
import shutil
import subprocess
import sys
from pathlib import Path

REPO = Path(r"E:\GitHub\deepseek-harness-dotnet")
SOURCES = {"Dsh.AgentLoop": REPO / "src" / "Dsh.AgentLoop"}
TEST = REPO / "test" / "Dsh.AgentLoop.Tests" / "Dsh.AgentLoop.Tests.csproj"
RUNNER = REPO / "test" / "Dsh.AgentLoop.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.AgentLoop.Tests.exe"
PRISTINE = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / "mut-turn-boundary-decisions-pristine"
LOCK = PRISTINE.parent / "mut-turn-boundary-decisions.lock"
OUT = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / "mut-turn-boundary-decisions-run.txt"

ARGS = sys.argv[1:]
CHECK_ONLY = "--check" in ARGS
ONLY = {name.upper() for name in ARGS if not name.startswith("--")}

AGENT_LOOP = "AgentLoop.cs"
REACT_LOOP = "ReactLoopAgent.cs"
PREPARED_STEP = "PreparedStep.cs"
FILES = {
    AGENT_LOOP: SOURCES["Dsh.AgentLoop"] / AGENT_LOOP,
    REACT_LOOP: SOURCES["Dsh.AgentLoop"] / REACT_LOOP,
    PREPARED_STEP: SOURCES["Dsh.AgentLoop"] / PREPARED_STEP,
}

# ── 本片三条 ──────────────────────────────────────────────────────────────
T1 = "ADisposalDuringStreamingProducesTheDisposedTurnReason"
T2 = "RejectsADirectTurnInvocationWithoutADriverReservation"
T3 = "ClosesAnEnteredTurnAsBlockedWhenItsNextStepIsRejected"

# 整个测试工程的规模下限：§257 收口后的 356 条存量（本片 +3 ⇒ 359）。
TOTAL_FLOOR = 356

# 时序依赖的既有落点：第一轮先留空，若两轮不一致先查夹具竞态再按 §252 口径写。
UNSTABLE = {}

# ── 片段（缩进带全，避免子串命中） ────────────────────────────────────────

# M1：拆解就是一次 disposed 原因的取消。
DISPOSED_CANCEL = r"""                    machine.Cancel(new DisposedAgentCancel());"""

# M2：abort catch 用 phase.AbortCause，缺省才是 Legacy。
ABORT_REASON = r"""            turnEnds = new AbortedTurnEnd(phase.AbortCause ?? new LegacyAgentCancel());"""

# M3/M4：没有驱动器预留时的入口守卫（两个变异打同一行，每次只应用一条）。
GUARD_THROW = r"""            throw new InvalidOperationException($"agent \"{Id.Value}\": turn without driver reservation");"""

# M5：前步否决之后的回合结局。
BLOCKED_END = r"""                    turnEnds = new BlockedTurnEnd();"""

# M6：收口时的 turn-stopping 串行通知（上游靠它注入下一步）。
TURN_STOPPING = r"""                    await _dispatch.SerialTurnStoppingAsync(turn, signal).ConfigureAwait(false);"""

# M7：被否决的那一步没有 Enter。
REJECTED = r"""    public bool Rejected => Enter is null;"""

# M8：拆解时从注册表摘代理（宽变异，§255 M8 同形）。
DETACH_AGENT = r"""                detachAgent?.Invoke();
                detachSession?.Invoke();"""

MUTATIONS = [
    (
        # 拆解改发 legacy cause ⇒ turn/end.reason 变成 legacy，T1 的 record 相等不成立。
        "M1 拆解时取消原因换成 legacy",
        [(AGENT_LOOP, DISPOSED_CANCEL,
          r"""                    machine.Cancel(new LegacyAgentCancel());""")],
        [T1],
    ),
    (
        # abort catch 不再读 AbortCause ⇒ 所有 aborted 判据一起退化成 legacy，含 T1。
        "M2 abort 收口不再沿用 AbortCause",
        [(REACT_LOOP, ABORT_REASON,
          r"""            turnEnds = new AbortedTurnEnd(new LegacyAgentCancel());""")],
        [T1],
    ),
    (
        # 守卫文案换掉 ⇒ `Assert.Contains("turn without driver reservation")` 红。
        "M3 入口守卫换了错误文案",
        [(REACT_LOOP, GUARD_THROW,
          r"""            throw new InvalidOperationException($"agent \"{Id.Value}\": no reservation");""")],
        [T2],
    ),
    (
        # 异常类型换掉 ⇒ `Assert.ThrowsAsync<InvalidOperationException>` 红。
        "M4 入口守卫换了异常类型",
        [(REACT_LOOP, GUARD_THROW,
          r"""            throw new ArgumentException($"agent \"{Id.Value}\": turn without driver reservation");""")],
        [T2],
    ),
    (
        # 前步否决改以 completed 收口 ⇒ T3 的 `Assert.Equal(new BlockedTurnEnd(), ...)` 红。
        "M5 前步否决不再以 blocked 收口",
        [(REACT_LOOP, BLOCKED_END,
          r"""                    turnEnds = new CompletedTurnEnd();""")],
        [T3],
    ),
    (
        # 不发 turn-stopping ⇒ 注入不发生、第二次 pre-step 不出现 ⇒ proposals 变 1。
        "M6 收口时不再发 turn-stopping",
        [(REACT_LOOP, TURN_STOPPING,
          r"""                    _ = turn;""")],
        [T3],
    ),
    (
        # Rejected 恒假 ⇒ prepared.Enter! 为 null，被否决的一步会走进模型分支并失败。
        "M7 被否决的一步不再被识别",
        [(PREPARED_STEP, REJECTED,
          r"""    public bool Rejected => false;""")],
        [T3],
    ),
    (
        # 宽变异：拆解时 machine 已存在就不摘代理 ⇒ T1 补格 `Agents.Get == null` 红。
        # ⚠️ 所有「拆解后注册表为空」的既有判据共用这道缝，extra 按实测补。
        "M8 拆解时跳过从注册表摘代理",
        [(AGENT_LOOP, DETACH_AGENT,
          r"""                if (machine is null)
                {
                    detachAgent?.Invoke();
                }

                detachSession?.Invoke();""")],
        [T1],
    ),
]


# ── 第一轮实测的 collateral：同一个因、既有落点 ─────────────────────────────
# §254／§255／§256／§257 口径：按实测补进 expected 并逐条注明；不删变异、
# 不改宽 expected 去凑、不把变异收窄成只为判据定做的形状。
# 第一轮 `/tmp/mut258b.log`：`RED=8 GREEN=0 OTHER=0`，基线／还原都 `Total: 359`，
# 5 条带 extra。逐格核原始输出确认**没有一处是夹具后果**：
#   · M2 把 abort catch 的 `AbortCause` 换成兜底 Legacy ⇒ 八条既有取消判据的
#     `AbortedTurnEnd.Reason` 一起从 user／parent／disposed 退化成 legacy；
#   · M5／M7 都打到 `APreStepListenerCanRejectTheStepAndTheTurnEndsBlocked`
#     （它也判 `BlockedTurnEnd`／pre-step reject 的识别）；
#   · M6 打到 `KeepsMaxTokensStickyAcrossALaterCompletedStep`（第二次 step 同样靠
#     `agent/turn-stopping` 的 steer，红在 `Expected: 2 / Actual: 1`）；
#   · M8（`RED-BUT-COLLATERAL` 宽变异）16 条全是 `Assert.Null(Agents.Get(...))`
#     变非空或「拆解后注册表为空」的顺序表 —— `detachAgent` 是公共落点，
#     §255 M8 已逐格核过同一族。**不冒充判别性证明**。
# M1／M3／M4 三条零 collateral 窄变异分别独立证明 T1／T2 判别性。
COLLATERAL = {
    "M2": [
        "ACancelDuringThePreStepWaterfallBeatsTheRejection",
        "ACancelMidStepDropsEveryQueuedTailItem",
        "ACancelledTurnRecordsTheAbortedReasonAndCloses",
        "ASynchronousCancelAfterAWakingSendClosesTheTurnWithoutAStep",
        "DoesNotFinalizeTheFailedStreamWhenCancelledDuringRecovery",
        "FinalizesNothingWhenCancelledBeforeAnyVisibleContent",
        "LetsCancellationWinOverARetryAction",
        "TheFirstTypedCauseWinsForAnActiveTurn",
    ],
    "M5": ["APreStepListenerCanRejectTheStepAndTheTurnEndsBlocked"],
    "M6": ["KeepsMaxTokensStickyAcrossALaterCompletedStep"],
    "M7": ["APreStepListenerCanRejectTheStepAndTheTurnEndsBlocked"],
    "M8": [
        "AConfigCreatePublishFailureSwallowsARejectingClose",
        "ARejectingFinalWriterCloseReleasesTheRegistriesThenRejectsDisposal",
        "AResumedSessionStoresItsRepairSuffixDurablyBeforePublication",
        "AThrowingSessionCreatedListenerDisposesTheScope",
        "AnUnloadIsAStructuralCoOwnerOfEveryLiveAgent",
        "CancelsAnExactIdReloadWhileThePriorLifecycleIsStillDraining",
        "CombinesAMachineTeardownFailureWithACloseFailureIntoOneRejection",
        "DisposingTheLoopFiberMidTurnStopsTheLoop",
        "LetsTheFinalEnterArbitrateConcurrentSameIdCreation",
        "OwnerUnloadDrainsBeforeUnregisteringAndBeforeDetachingTheSession",
        "PairsAnnouncementsWhenCreationAbortsPublication",
        "ReopensIdsOnlyAfterThePriorPrivateScopeFinishesQuiescing",
        "RestoresAMaterializedExactIdAcrossAnAgentLoopOnlyReload",
        "RollsBackBothRegistriesAndTheScopeWhenCreationFailsAsynchronously",
        "RollsBackWhenPublicationThrows",
        "WaitsForADrainingExactIdLifecycleDuringAnOverlappingReload",
    ],
}

for _index, (_label, _patches, _expected) in enumerate(MUTATIONS):
    MUTATIONS[_index] = (_label, _patches, _expected + COLLATERAL.get(_label.split()[0], []))


def run(cmd, timeout=900, cwd=None):
    with open(OUT, "wb") as sink:
        try:
            done = subprocess.run(
                cmd,
                cwd=str(cwd or REPO),
                stdout=sink,
                stderr=subprocess.STDOUT,
                timeout=timeout,
            )
        except subprocess.TimeoutExpired:
            for image in ("Dsh.AgentLoop.Tests.exe", "testhost.exe"):
                subprocess.run(["taskkill", "/F", "/IM", image], capture_output=True)
            return 124, f"<timeout after {timeout}s>"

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

    # ⚠️ 基线前**无条件重建**：判据是 mtime，源码比 DLL 新就是脏。
    code, out = run(["dotnet", "build", str(TEST), "--nologo", "--no-incremental"])
    if code != 0:
        print("BASELINE BUILD FAILED -- aborting", flush=True)
        print(out[-3000:], flush=True)
        return 3

    code, out = run([str(RUNNER)], timeout=180, cwd=REPO)
    base = summary(out)

    # ⚠️ `--no-incremental` 冷构建后的**首跑**偶发 `service "llm" has no isolation label`
    # （C294 同形：`ctx.Plugin` 的服务注册竞态），紧接着单跑／整份重跑都全绿。
    # 按「偶发红不 A/B 不归因」给基线一次自愈重跑；真红两次都红，仍会 abort。
    def failed_count(text):
        match = re.search(r"Failed:\s*(\d+)", text or "")
        return int(match.group(1)) if match else None

    if code != 0 or base is None or failed_count(base) != 0:
        (OUT.parent / "mut-turn-boundary-decisions-baseline-first.txt").write_text(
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
        print(f"BASELINE TOO SMALL: Total={total} < floor {TOTAL_FLOOR} -- 报数口径可疑，先查 exe", flush=True)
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

        # ⚠️ 构建失败只看退出码（§257 M1：`" error " in out` 会子串误报）。
        code, out = run(["dotnet", "build", str(TEST), "--nologo", "--no-incremental"])
        if code != 0:
            errors = [line.strip() for line in out.splitlines() if "error" in line.lower()]
            (OUT.parent / f"mut-turn-boundary-decisions-{label.split()[0]}-build.txt").write_text(
                out, encoding="utf-8", errors="replace")
            print(f"{label}: BUILD FAILED -- {errors[:2]}", flush=True)
            verdicts.append((label, "BUILD-FAILED", [], expected))
            continue

        code, out = run([str(RUNNER)], timeout=180, cwd=REPO)
        if code == 124:
            (OUT.parent / f"mut-turn-boundary-decisions-{label.split()[0]}-timeout.txt").write_text(
                out, encoding="utf-8", errors="replace")
            print(f"{label}: TIMEOUT -- 某条用例挂住了（不是红灯，也不是绿）", flush=True)
            verdicts.append((label, "TIMEOUT", [], expected))
            continue

        # ⚠️ 只记判据名会丢掉"红在哪一格"：每条变异的原始输出另存一份。
        (OUT.parent / f"mut-turn-boundary-decisions-{label.split()[0]}.txt").write_text(
            out, encoding="utf-8", errors="replace")

        reds = [
            name for name in failed_tests(out)
            if name not in UNSTABLE.get(label.split()[0], set())
        ]
        state = "RED" if code != 0 or reds else "GREEN"
        missed = [name for name in expected if name not in reds]
        extra = [name for name in reds if name not in expected]
        print(f"{label}: {state} | failed={reds} | missed={missed} | extra={extra}", flush=True)
        verdicts.append((label, state, reds, expected))

    restore()
    code, out = run(["dotnet", "build", str(TEST), "--nologo", "--no-incremental"])
    print(f"RESTORE BUILD: {'ok' if code == 0 else 'FAILED'}", flush=True)
    if code != 0:
        print(out[-3000:], flush=True)
        print("RESTORE TEST: skipped（源码已还原，但产物是空的）", flush=True)
    else:
        code, out = run([str(RUNNER)], timeout=180, cwd=REPO)
        print(f"RESTORE TEST: {summary(out) or '<no summary line>'}", flush=True)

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
