r"""§235（`ReactLoopAgent` 本体：相位机＋驱动道＋五入口＋`turn` 边界）的变异。

用法：python porting/scripts/mut_react_loop_agent.py [--check] [--restore] [--only M7]

上游那个类 705 行里有两半。这一片判的是**边界**那半边（相位机／驱动道／五个入站入口／
`runMaintenance`／`wakeDriver`／`whenIdle`／`turn` 的边界部分），模型那半边（`step`／
`prepareRequest`／`buildRequest`）经 `IAgentTurnRunner` 这道缝接进来，留给 §236。

变异打在这几个落点上：

  M1  唤醒式发送后不按"被中止过"重新分类目标   ⇒ 唤醒插进了一个已被中止的活动
  M2  取消时把收件箱也一起清掉（即使 keepInbox）⇒ keepInbox 不再保留排队输入
  M3  取消时不清掉闩                             ⇒ 闩住的那次唤醒被重放
  M4  "先到的原因赢"改成"后到的赢"             ⇒ 第二次取消改写了日志里的原因
  M5  维护中也闩住 disposed                      ⇒ 拆卸时闩住一次唤醒，拆卸等一个模型回合
  M6  维护收敛时不重放闩住的那次唤醒           ⇒ 维护期间的唤醒丢了
  M7  驱动收敛时不重放闩住的那次唤醒           ⇒ 被中止后的唤醒丢了
  M8  `whenIdle` 的双读改成单读                 ⇒ 等待期间被替换掉的那一个活动被漏掉
  M9  状态没变也发 `agent/status`               ⇒ 进维护（对外仍是 idle）也发通知
  M10 空消息的第一批不占住回合边界             ⇒ 空批次也花一次模型调用
  M11 前步被拒不收口成 blocked                  ⇒ 被拒的那一步照常跑
  M12 claim 之后不复查信号                    ⇒ 重入的取消照样进了前步瀑布
  M13 瀑布之后不复查信号                        ⇒ 中止不再赢过"被策略拦住"
  M14 中止的分类看异常类型而不是看信号         ⇒ 被中止的回合记成"错误回合"，还多发一条 `agent/error`

⚠️ M5 那条"disposed 从不闩"在源码里写成 `AbortCause is not { Kind: "disposed" }`——
   **同一处规则**在 `WakeDriver`（M5）与 `RunMaintenanceAsync` 的 finally（M6）各写了一遍，
   改任何一处都只动一半 ⇒ M5 两处一起改。

⚠️ M4 的第一版把"只写一次"整个反转（`is not null` → `is null`），那是**宽变异**：
   第一次取消干脆不写原因了，连带打红对照那条只取消一次的判据。窄落点是
   "已写过 user 原因就不再改写，但别的原因能改写它" ⇒ 只打"第二次取消改写原因"这一支。

⚠️ M3 与 M4 打的是同一条判据（`CancelWithoutKeepInbox…` 与 `TheFirstTypedCauseWins…`
   是两条不同的，但 M3 的对照与 M4 的对照必须各自绿）。

⚠️ **M14 的判别力一半在夹具里。** 上游那个 mock 适配器在中止时抛的是**普通**
   `Error('aborted')`——不是取消异常——而上游 `turn()` 的 catch 问的是"**信号有没有
   被中止**"。所以判据的假 runner 必须用 `Hang(asPlainError: true)`：用默认形状
   （取消异常）的话，两种 catch 都命中，变异打不红。

⚠️ 跑的是 `-method`：每条变异跑目标 ＋ 对照两个方法（对照必须绿）。
"""

import subprocess
import sys
import tempfile
import time
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]

FILES = {
    "agent": REPO / "src" / "Dsh.AgentLoop" / "ReactLoopAgent.cs",
}
PROJECT = REPO / "test" / "Dsh.AgentLoop.Tests" / "Dsh.AgentLoop.Tests.csproj"
EXE = REPO / "test" / "Dsh.AgentLoop.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.AgentLoop.Tests.exe"

PREFIX = "Dsh.AgentLoop.Tests.ReactLoopAgentTests."
NAMES = {
    "followup": PREFIX + "AFollowupOpensOneTurnAndOneStep",
    "idlecancel": PREFIX + "CancelOnAnIdleAgentIsANoOpAndTheNextPromptStillRuns",
    "aborted": PREFIX + "ACancelledTurnRecordsTheAbortedReasonAndCloses",
    "firstcause": PREFIX + "TheFirstTypedCauseWinsForAnActiveTurn",
    "keepinbox": PREFIX + "CancelWithoutKeepInboxClearsTheQueueAndDropsTheLatch",
    "park": PREFIX + "KeepInboxParksQueuedWorkAfterAnActiveTurnAborts",
    "synccancel": PREFIX + "ASynchronousCancelAfterAWakingSendClosesTheTurnWithoutAStep",
    "maintrun": PREFIX + "MaintenanceRunsFromTheIdlePhaseAndLeavesTheStatusIdle",
    "maintrefuse": PREFIX + "MaintenanceRefusesToStartWhileAnotherMaintenanceOwnsTheAgent",
    "maintlatch": PREFIX + "AMaintenanceWakeIsLatchedAndReplayedAtConvergence",
    "inject": PREFIX + "AnInjectedMessageDoesNotWakeTheDriver",
    "reject": PREFIX + "APreStepListenerCanRejectTheStepAndTheTurnEndsBlocked",
    "rewrite": PREFIX + "APreStepListenerCanRewriteTheMessages",
    "status": PREFIX + "TheDriverReportsTheStatusTransitionOnlyWhenItChanges",
    "afterabort": PREFIX + "AWakeAfterAnAbortStartsTheNextTurnInsteadOfJoiningTheAbortedOne",
    "droplatch": PREFIX + "ACancelDropsTheLatchedWakeSoItIsNotReplayed",
    "disposed": PREFIX + "ADisposalNeverLatchesAWake",
    "abortlatch": PREFIX + "ALatchedWakeAfterAnAbortIsReplayedAtConvergence",
    "double": PREFIX + "WhenIdleWaitsForTheActivityThatReplacedTheOneItStartedWaitingOn",
    "emptybatch": PREFIX + "AnEmptyFirstBatchOwnsTheTurnBoundaryWithoutSpendingAModelCall",
    "reentrant": PREFIX + "AReentrantCancelAtClaimTimeStopsTheStepBeforeItStarts",
    "abortbeats": PREFIX + "ACancelDuringThePreStepWaterfallBeatsTheRejection",
    "statuscancel": PREFIX + "ARunningStatusListenerCanCancelBeforeTheTurnOpens",
    "midstep": PREFIX + "ACancelMidStepDropsEveryQueuedTailItem",
}

PRISTINE_DIR = REPO / "porting" / "scripts" / ".mut_react_loop_agent_pristine"

ONLY = {arg for arg in sys.argv[1:] if arg.startswith("M") and arg[1:].isdigit()}
TIMEOUT = 240

# —— 锚点（每一条都要带**唯一的缩进上下文**，别让子串命中）——

# M1：唤醒式发送后不按"被中止过"重新分类目标。
CLASSIFY = r"""        var wakingAfterAbort = wakeup
            && _phase is not IdleAgentPhase
            && _phase.Signal is { IsCancellationRequested: true };

        var resolvedTarget = wakingAfterAbort ? InboxTarget.NextTurn : target;
"""

# M2：取消时不管 keepInbox 都清收件箱。
KEEP_INBOX = r"""        if (options?.KeepInbox != true)
        {
            Inbox.Clear();
            if (_phase is not IdleAgentPhase)
            {
                _phase.WakeRequested = false;
            }
        }
"""

# M3：取消时不清掉闩。
DROP_LATCH = r"""            if (_phase is not IdleAgentPhase)
            {
                _phase.WakeRequested = false;
            }
"""

# M4："先到的原因赢"改成"后到的赢"。
# ⚠️ 判据抄的是上游字面量：**先给 parent，再给 user**，断言日志里是 parent。
#   所以这里的窄落点是"已写过 **parent** 原因就不再改写，但别的**原因**能改写它"
#   ——写"user"就落空了（第一次给的是 parent，不是 user）。
FIRST_CAUSE = r"""        if (phase.AbortCause is not null)
        {
            return;
        }

        phase.AbortCause = cause;
"""

# M5：维护中也闩住 disposed（只动 WakeDriver 这一处）。
LATCH_DISPOSED = r"""            if (_phase.AbortCause is not { Kind: "disposed" }
                && (_phase is MaintenanceAgentPhase || wakeAfterAbort))
            {
                _phase.WakeRequested = true;
            }
"""

# M6：维护收敛时不重放闩住的那次唤醒。
MAINT_REPLAY = r"""            if (maintenance.AbortCause is not { Kind: "disposed" }
                && maintenance.WakeRequested
                && Inbox.HasPending)
            {
                WakeDriver();
            }
"""

# M7：驱动收敛时不重放闩住的那次唤醒。
DRIVER_REPLAY = r"""                SetPhase(new IdleAgentPhase(turn));
                if (wakeRequested && Inbox.HasPending)
                {
                    WakeDriver();
                }
"""

# M8：`whenIdle` 的双读改成单读。
DOUBLE_READ = r"""        Task activity;
        do
        {
            await (activity = _activityDone).ConfigureAwait(false);
        }
        while (activity != _activityDone);
"""

# M9：状态没变也发 `agent/status`。
STATUS_GATE = r"""        if (status != previousStatus)
        {
            _dispatch.EmitStatus(status);
        }
"""

# M10：空消息的第一批不占住回合边界（于是它也花一次模型调用）。
EMPTY_TAKES_BOUNDARY = r"""                if (phase.Step == 0 && messages.Count == 0)
                {
                    turnEnds = new CompletedTurnEnd();
                    return false;
                }
"""

# M11：前步被拒不收口成 blocked。
BLOCKED = r"""                if (decision is RejectPreStep)
                {
                    turnEnds = new BlockedTurnEnd();
                    return false;
                }
"""

# M12：claim 之后不复查信号。
POST_CLAIM_CHECK = r"""                signal.ThrowIfCancellationRequested();

                var decision = await DecideStepAsync(turn, step, claimed, signal).ConfigureAwait(false);
"""

# M13：瀑布之后那一次信号检查（上游 `preStep` 末尾那一次）。
POST_WATERFALL_CHECK = r"""                // ⚠️ 瀑布之后还要查一次信号。上游 `preStep` 末尾就是这么写的：
                // `signal.throwIfAborted()` 落在 `decision.kind === 'reject'` **之前**。
                // 没有这一次检查，"中止"与"被策略拦住"就分不清了——前步监听器一边否决
                // 一边把回合取消时，回合会以 blocked 收口，而**中止**的那一格被吞掉。
                signal.ThrowIfCancellationRequested();

                if (decision is RejectPreStep)
"""

# M6 的锚点：维护收敛时重放闩住的那次唤醒（带 disposed 那道闸门）。
MAINT_REPLAY_ORIG = r"""            if (maintenance.AbortCause is not { Kind: "disposed" }
                && maintenance.WakeRequested
                && Inbox.HasPending)
            {
                WakeDriver();
            }
"""

# M14：中止的分类看异常类型，而不是看"信号有没有被中止"。
ABORT_CLASSIFICATION = r"""        catch (Exception) when (signal.IsCancellationRequested)
        {
            // ⚠️ 上游 `turn()` 的 catch 看的是"**信号有没有被中止**"，不是"抛的是什么异常"：
            // 上游那个 `abortedCancelCause(signal)` 只问 `signal.aborted`，而上游那个 mock
            // 适配器在中止时抛的是**普通** `Error('aborted')`（不是 AbortError），
            // 上游那条判据同时断言 `agent/error` 为空。
            //
            // 按异常类型分类（只把 `OperationCanceledException` 当中止）会把这一格记成
            // "错误回合"，还多发一条上游没有的 `agent/error`。
            turnEnds = new AbortedTurnEnd(phase.AbortCause ?? new LegacyAgentCancel());
            throw;
        }
"""

# M15：回合开之前那一次信号检查（上游 `turn()` 开头那句 `signal.throwIfAborted()`）。
# 少了它，"状态监听器里的取消"就挡不住回合 ⇒ 回合照样开。
PRE_TURN_CHECK = r"""        var signal = phase.Abort.Token;
        signal.ThrowIfCancellationRequested();
        var turn = phase.Turn + 1;
"""

MUTATIONS = [
    (
        "M1",
        "唤醒式发送后不按「被中止过」重新分类目标",
        [("agent", CLASSIFY, r"""        var wakingAfterAbort = false;

        var resolvedTarget = target;
""")],
        NAMES["afterabort"],
        NAMES["park"],
    ),
    (
        "M2",
        "取消时不管 keepInbox 都清收件箱",
        [("agent", KEEP_INBOX, r"""        {
            Inbox.Clear();
            if (_phase is not IdleAgentPhase)
            {
                _phase.WakeRequested = false;
            }
        }
""")],
        NAMES["park"],
        NAMES["aborted"],
    ),
    (
        "M3",
        "取消时不清掉闩",
        [("agent", DROP_LATCH, r"""            if (_phase is not IdleAgentPhase && false)
            {
                _phase.WakeRequested = false;
            }
""")],
        NAMES["droplatch"],
        NAMES["aborted"],
    ),
    (
        "M4",
        "「先到的原因赢」改成「后到的赢」",
        [("agent", FIRST_CAUSE, r"""        if (phase.AbortCause is not null && phase.AbortCause.Kind != "parent")
        {
            return;
        }

        phase.AbortCause = cause;
""")],
        NAMES["firstcause"],
        NAMES["aborted"],
    ),
    (
        "M5",
        "维护中也闩住 disposed（**两处一起改**：闩住处 ＋ 收敛重放处）",
        [
            ("agent", LATCH_DISPOSED, r"""            if (_phase is MaintenanceAgentPhase || wakeAfterAbort)
            {
                _phase.WakeRequested = true;
            }
"""),
            ("agent", MAINT_REPLAY, r"""            if (maintenance.WakeRequested
                && Inbox.HasPending)
            {
                WakeDriver();
            }
"""),
        ],
        NAMES["disposed"],
        NAMES["maintlatch"],
    ),
    (
        "M6",
        "维护收敛时不重放闩住的那次唤醒",
        [("agent", MAINT_REPLAY_ORIG, "")],
        NAMES["maintlatch"],
        NAMES["maintrun"],
    ),
    (
        "M7",
        "驱动收敛时不重放闩住的那次唤醒",
        [("agent", DRIVER_REPLAY, r"""                SetPhase(new IdleAgentPhase(turn));
""")],
        NAMES["abortlatch"],
        NAMES["followup"],
    ),
    (
        "M8",
        "`whenIdle` 的双读改成单读",
        [("agent", DOUBLE_READ, r"""        await _activityDone.ConfigureAwait(false);
""")],
        NAMES["double"],
        NAMES["followup"],
    ),
    (
        "M9",
        "状态没变也发 `agent/status`",
        [("agent", STATUS_GATE, r"""        {
            _dispatch.EmitStatus(status);
        }
""")],
        NAMES["maintrun"],
        NAMES["status"],
    ),
    (
        "M10",
        "空消息的第一批不占住回合边界",
        [("agent", EMPTY_TAKES_BOUNDARY, "")],
        NAMES["emptybatch"],
        NAMES["rewrite"],
    ),
    (
        "M11",
        "前步被拒不收口成 blocked",
        [("agent", BLOCKED, "")],
        NAMES["reject"],
        NAMES["rewrite"],
    ),
    (
        "M12",
        "claim 之后不复查信号（重入的取消照样进了前步瀑布）",
        [("agent", POST_CLAIM_CHECK, r"""                var decision = await DecideStepAsync(turn, step, claimed, signal).ConfigureAwait(false);
""")],
        NAMES["reentrant"],
        NAMES["followup"],
    ),
    (
        "M13",
        "前步瀑布之后不复查信号（中止不再赢过被拒）",
        [("agent", POST_WATERFALL_CHECK, r"""                if (decision is RejectPreStep)
""")],
        NAMES["abortbeats"],
        NAMES["reject"],
    ),
    (
        "M14",
        "中止的分类看异常类型而不是看信号（被中止的回合记成错误回合，还多发一条 agent/error）",
        [("agent", ABORT_CLASSIFICATION, r"""        catch (OperationCanceledException) when (signal.IsCancellationRequested)
        {
            turnEnds = new AbortedTurnEnd(phase.AbortCause ?? new LegacyAgentCancel());
            throw;
        }
""")],
        NAMES["aborted"],
        NAMES["followup"],
    ),
    (
        "M15",
        "回合开之前不复查信号（状态监听器里的取消挡不住回合）",
        [("agent", PRE_TURN_CHECK, r"""        var signal = phase.Abort.Token;
        var turn = phase.Turn + 1;
""")],
        NAMES["statuscancel"],
        NAMES["followup"],
    ),
    (
        "M16",
        "取消时不把排队的尾巴丢掉（上游那条判据的盲区：它只判『尾巴没跑』，看不出队列清没清）",
        [("agent", KEEP_INBOX, r"""        if (options?.KeepInbox != true)
        {
            if (_phase is not IdleAgentPhase)
            {
                _phase.WakeRequested = false;
            }
        }
""")],
        NAMES["midstep"],
        NAMES["park"],
    ),
]


def log(message):
    print(message, flush=True)


def build():
    started = time.time()
    result = subprocess.run(
        ["dotnet", "build", str(PROJECT), "-v", "q", "--nologo"],
        cwd=str(REPO), capture_output=True, text=True)
    ok = result.returncode == 0
    log(f"    构建{'通过' if ok else '失败'}（{time.time() - started:.1f} 秒）")
    if not ok:
        log(result.stdout[-3000:])
    return ok


def run_method(method):
    out_path = Path(tempfile.gettempdir()) / f"mut235_{method.split('.')[-1][:28]}.log"
    with out_path.open("wb") as sink:
        process = subprocess.Popen(
            [str(EXE), "-method", method, "-noColor"],
            cwd=str(REPO), stdout=sink, stderr=subprocess.STDOUT)
        try:
            process.wait(timeout=TIMEOUT)
        except subprocess.TimeoutExpired:
            subprocess.run(["taskkill", "/F", "/T", "/PID", str(process.pid)],
                           capture_output=True, check=False)
            try:
                process.wait(timeout=20)
            except subprocess.TimeoutExpired:
                pass
            return 0, 0, [f"<TIMEOUT {method.split('.')[-1][:24]}>"], True

    out = out_path.read_text(encoding="utf-8", errors="replace")
    total = failed = 0
    for line in out.splitlines():
        if "Total: " in line and "Failed: " in line:
            parts = line.split(",")
            total = int(parts[0].split("Total:")[1].strip())
            failed = int(parts[2].split("Failed:")[1].strip())
    return total, failed, [line.strip() for line in out.splitlines() if "[FAIL]" in line], False


def shape(method):
    total, failed, reds, hung = run_method(method)
    if hung:
        return "TIMEOUT", reds
    if total == 0:
        return "NO-TESTS", reds
    return ("RED" if failed else "GREEN"), reds


def main():
    originals = {key: path.read_text(encoding="utf-8") for key, path in FILES.items()}

    if "--check" in sys.argv:
        bad = 0
        for number, _, sites, _, _ in MUTATIONS:
            for key, old, _ in sites:
                hits = originals[key].count(old)
                head = old.strip().splitlines()[0][:48] if old.strip() else "<整块>"
                log(f"  {number}（{key}）[{head}]: 命中 {hits} 次")
                bad += 0 if hits == 1 else 1
        return 0 if bad == 0 else 3

    if "--restore" in sys.argv:
        if not PRISTINE_DIR.exists():
            log("没有 pristine 副本，无法还原")
            return 7
        for key, path in FILES.items():
            path.write_text((PRISTINE_DIR / f"{key}.cs").read_text(encoding="utf-8"),
                            encoding="utf-8")
            log(f"已从 pristine 副本还原 {path.relative_to(REPO)}")
        return 0

    offenders = [number for number, _, sites, _, _ in MUTATIONS
                 for key, old, _ in sites if originals[key].count(old) != 1]
    if offenders:
        log(f"源码不是原始状态（{offenders}）：先跑 `--restore`，别在这一份上算变异")
        return 6

    PRISTINE_DIR.mkdir(exist_ok=True)
    for key, path in FILES.items():
        (PRISTINE_DIR / f"{key}.cs").write_text(originals[key], encoding="utf-8")

    # ⚠️ 基线必须先重建：上一轮被中断时 `finally` 只还原**源码**，DLL 还留着变异（§231 踩过）。
    log("\n===== 起始重建 =====")
    if not build():
        log("‼️ 起始重建失败")
        return 5

    log("\n===== 起始基线（目标与对照都该是 GREEN）=====")
    for method in sorted(set(NAMES.values())):
        verdict, _ = shape(method)
        log(f"    {method.split('.')[-1][:60]}: {verdict}")
        if verdict != "GREEN":
            log("‼️ 基线不是全绿，先修判据再谈变异")
            return 8

    verdicts = []
    log(f"\n===== 第 {time.strftime('%H:%M:%S')} 轮 =====")
    try:
        for number, what, sites, target, control in MUTATIONS:
            if ONLY and number not in ONLY:
                continue
            if any(originals[key].count(old) != 1 for key, old, _ in sites):
                verdicts.append((number, "BAD-PATTERN", target))
                continue

            mutated = dict(originals)
            for key, old, new in sites:
                mutated[key] = mutated[key].replace(old, new)
            for key in {key for key, _, _ in sites}:
                FILES[key].write_text(mutated[key], encoding="utf-8")

            log(f"{number}: {what}")
            if not build():
                verdicts.append((number, "BUILD-FAIL", target))
                for key in {key for key, _, _ in sites}:
                    FILES[key].write_text(originals[key], encoding="utf-8")
                continue

            target_verdict, reds = shape(target)
            control_verdict, _ = shape(control)

            if target_verdict != "RED":
                verdict = f"NOT-RED({target_verdict})"
            elif control_verdict != "GREEN":
                verdict = f"RED-BUT-COLLATERAL({control.split('.')[-1][:24]}={control_verdict})"
            else:
                verdict = f"RED（对照 {control_verdict}）"

            log(f"    目标 {target.split('.')[-1][:52]} ⇒ {target_verdict}；"
                f"对照 {control.split('.')[-1][:52]} ⇒ {control_verdict}")
            if reds:
                log("      · " + " / ".join(line.split("  ")[0].strip() for line in reds))
            verdicts.append((number, verdict, target))
            for key in {key for key, _, _ in sites}:
                FILES[key].write_text(originals[key], encoding="utf-8")
    finally:
        for key, path in FILES.items():
            path.write_text(originals[key], encoding="utf-8")
        if not build():
            log("‼️ 还原后的重建失败")
            return 5

    log("\n===== 变异表 =====")
    for number, verdict, _ in verdicts:
        log(f"{number}: {verdict}")
    good = sum(1 for _, verdict, _ in verdicts if verdict.startswith("RED"))
    log(f"\n红 {good} / 共 {len(verdicts)}")
    return 0 if good == len(verdicts) else 4


if __name__ == "__main__":
    sys.exit(main())
