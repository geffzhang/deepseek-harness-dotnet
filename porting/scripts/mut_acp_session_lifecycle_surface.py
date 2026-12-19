r"""§1081 定向变异：AcpSession 生命周期方法面（prompt / cancel / close 编排 / 四个事件回调）。

判据：Dsh.Acp.Tests 609 条中的 6 条 §1081 判据（其余 512 条既有判据不回归）：

  T_PROMPT    AcpSessionTests.PromptLifecycleSurfaceRunsAdmissionRejectsInFlightAndClosing
  T_CANCEL    AcpSessionTests.CancelSurfaceStopsActivePromptAndDelegatesAutonomousWhenIdle
  T_CLOSE     AcpSessionTests.CloseSurfaceCancelsPromptFlushesDisposesAndSharesOneTeardown
  T_CLOSEFAIL AcpSessionTests.CloseSurfaceReportsFlushFailureButStillDisposesAgent
  T_EVENTS    AcpSessionTests.EventCallbacksRouteProjectionClaimsErrorsAndStatusThroughBoundLifecycle
  T_WPROMPT   AcpProcessHostTests.OwnedSessionPromptUsesTheBoundSessionControl

  M1081-A  PromptAsync 跳过 closing 门 → closing 后 prompt 仍执行。
  M1081-B  单飞槽改用 Start（不占槽）→ 同会话第二条在途 prompt 不被拒。
  M1081-C  准入后不置 MarkQueued → 入队后的 agent 错误/取消完成门不被认领。
  M1081-D  结算前不调 SettleDrainer → 只在排空时到达的输出失败漏判。
  M1081-E  取消后不等 cancellationDone → 代理未回 idle 就提前结算。
  M1081-F  不发 agent_message_chunk 帧 → 助手文本通知丢失。
  M1081-G  finally 不释放回合钉住 → 失败提示后配置变更被旧钉住覆盖。
  M1081-H  Cancel 不论有无在途都委派自主工作 → 在途取消串台。
  M1081-I  Cancel 不委派自主工作 → 空闲取消无人接。
  M1081-J  CloseAsync 不置 closing → 关闭期间 prompt 不被拒。
  M1081-K  CloseAsync 不保存选择快照 → resume 恢复丢最后选择。
  M1081-L  CloseAsync 不跑耐久屏障 → flush 不落盘。
  M1081-M  CloseAsync 不释放代理句柄 → 关闭后代理仍留在注册表。
  M1081-N  CloseAsync 不移出桥表记录 → 释放句柄后会话记录滞留。
  M1081-O  OnSessionEvent 不查会话引用归属 → 别会话事件混入本会话。
  M1081-P  OnSessionEvent 不记 turn/end 终局 → 结算拿不到回合结局。
  M1081-Q  OnSessionEvent 不释放模型选择钉住 → 回合结束仍钉在旧路由。
  M1081-R  OnSessionEvent 不把助手消息排到输出尾 → 通知帧丢失。
  M1081-S  OnInboxClaimed 不绑回合 → claim 落不到在途 prompt。
  M1081-T  OnAgentError 不认领错误 → 入队后的 agent 错误丢失。
  M1081-U  OnAgentStatus 无视状态一律完成取消门 → running 状态提前结算取消。
  M1081-V  桥的 session/prompt 不走会话模块 → prompt 重新向工厂要控制器。

用法：python porting/scripts/mut_acp_session_lifecycle_surface.py [M1081-A ...]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path("E:/GitHub/deepseek-harness-dotnet")
SESSION = REPO / "src/Dsh.Acp/AcpSession.cs"
HANDLERS = REPO / "src/Dsh.Acp/AcpBridgeHandlers.cs"
PROJECT = REPO / "test/Dsh.Acp.Tests/Dsh.Acp.Tests.csproj"

T_PROMPT = "AcpSessionTests.PromptLifecycleSurfaceRunsAdmissionRejectsInFlightAndClosing"
T_CANCEL = "AcpSessionTests.CancelSurfaceStopsActivePromptAndDelegatesAutonomousWhenIdle"
T_CLOSE = "AcpSessionTests.CloseSurfaceCancelsPromptFlushesDisposesAndSharesOneTeardown"
T_CLOSEFAIL = "AcpSessionTests.CloseSurfaceReportsFlushFailureButStillDisposesAgent"
T_EVENTS = "AcpSessionTests.EventCallbacksRouteProjectionClaimsErrorsAndStatusThroughBoundLifecycle"
T_WPROMPT = "AcpProcessHostTests.OwnedSessionPromptUsesTheBoundSessionControl"

PROMPT_CLOSING = """        ArgumentNullException.ThrowIfNull(parameters);
        AssertActive();
        var lifecycle = RequireLifecycle();
        return await RunPromptAsync(this, lifecycle, SessionId, parameters, cancellationToken)"""
PROMPT_CLOSING_OFF = """        ArgumentNullException.ThrowIfNull(parameters);
        var lifecycle = RequireLifecycle();  // 变异 M1081-A：跳过 closing 门
        return await RunPromptAsync(this, lifecycle, SessionId, parameters, cancellationToken)"""

SINGLE_FLIGHT = """        var promptToken = lifecycle.Cancellations.StartSingleFlight(
            sessionId, cancellationToken, promptDone.Task);"""
SINGLE_FLIGHT_OFF = """        var promptToken = lifecycle.Cancellations.Start(
            sessionId, cancellationToken);  // 变异 M1081-B：不占单飞槽"""

MARK_QUEUED = """                lifecycle.PromptErrors.MarkQueued(sessionId);
                lifecycle.CancelCompletions.MarkQueued(sessionId);"""
MARK_QUEUED_OFF = """                GC.KeepAlive(lifecycle);  // 变异 M1081-C：不入队标记"""

SETTLE_DRAIN = """            if (lifecycle.SettleDrainer is not null)
            {
                await lifecycle.SettleDrainer(sessionId).ConfigureAwait(false);
            }"""
SETTLE_DRAIN_OFF = """            if (lifecycle.SettleDrainer is not null)
            {
                GC.KeepAlive(lifecycle.SettleDrainer);  // 变异 M1081-D：不排在途投递
            }"""

CANCEL_WAIT = """            if (promptToken.IsCancellationRequested && lifecycle.AgentIdle is not null)
            {
                await lifecycle.CancelCompletions.WaitAsync(sessionId).ConfigureAwait(false);
            }"""
CANCEL_WAIT_OFF = """            if (promptToken.IsCancellationRequested && lifecycle.AgentIdle is not null
                && DateTime.UtcNow.Ticks < 0)  // 变异 M1081-E：不等取消完成
            {
                await lifecycle.CancelCompletions.WaitAsync(sessionId).ConfigureAwait(false);
            }"""

MESSAGE_CHUNK = "            if (result.MessageText is not null && lifecycle.SessionUpdateSink is not null)"
MESSAGE_CHUNK_OFF = (
    "            if (result.MessageText is not null && lifecycle.SessionUpdateSink is not null"
    + "\n                && DateTime.UtcNow.Ticks < 0)  // 变异 M1081-F：不发助手文本帧"
)

RELEASE_TURN = "            if (control is not null && pinnedTurn is int turn) control.ReleaseTurn(turn);"
RELEASE_TURN_OFF = (
    "            if (control is not null && pinnedTurn is int turn) GC.KeepAlive(turn);  // 变异 M1081-G"
)

CANCEL_BODY = """        var lifecycle = RequireLifecycle();
        if (!lifecycle.Cancellations.TryCancel(SessionId))
        {
            lifecycle.CancelAutonomousWork?.Invoke(SessionId);
        }"""
CANCEL_BODY_ALWAYS_DELEGATE = """        var lifecycle = RequireLifecycle();
        var cancelledActive = lifecycle.Cancellations.TryCancel(SessionId);
        GC.KeepAlive(cancelledActive);  // 变异 M1081-H：在途也委派自主工作取消
        lifecycle.CancelAutonomousWork?.Invoke(SessionId);"""
CANCEL_BODY_NO_DELEGATE = """        var lifecycle = RequireLifecycle();
        _ = lifecycle.Cancellations.TryCancel(SessionId);  // 变异 M1081-I：不交回自主工作取消"""

CLOSE_MARK = """    public Task CloseAsync(string detail)
    {
        MarkClosing();
        var lifecycle = RequireLifecycle();"""
CLOSE_MARK_OFF = """    public Task CloseAsync(string detail)
    {
        var lifecycle = RequireLifecycle();  // 变异 M1081-J：不置 closing"""

SAVE_SELECTION = """        lifecycle.SaveSelection?.Invoke(SessionId);
        await lifecycle.Cancellations.CancelAndWaitAsync(SessionId).ConfigureAwait(false);"""
SAVE_SELECTION_OFF = """        GC.KeepAlive(lifecycle);  // 变异 M1081-K：不存选择快照
        await lifecycle.Cancellations.CancelAndWaitAsync(SessionId).ConfigureAwait(false);"""

CLOSE_FLUSHER = """                try
                {
                    if (lifecycle.CloseFlusher is not null)
                    {
                        await lifecycle.CloseFlusher(id).ConfigureAwait(false);
                    }
                }
                finally"""
CLOSE_FLUSHER_OFF = """                try
                {
                    if (lifecycle.CloseFlusher is not null)
                    {
                        GC.KeepAlive(lifecycle.CloseFlusher);  // 变异 M1081-L：不跑耐久屏障
                    }
                }
                finally"""

DISPOSE_AGENT = """                finally
                {
                    lifecycle.ReleaseOwned?.Invoke(id);
                    await DisposeAsync().ConfigureAwait(false);
                }"""
DISPOSE_AGENT_OFF = """                finally
                {
                    lifecycle.ReleaseOwned?.Invoke(id);  // 变异 M1081-M：不释放句柄
                }"""

RELEASE_OWNED = """                finally
                {
                    lifecycle.ReleaseOwned?.Invoke(id);
                    await DisposeAsync().ConfigureAwait(false);
                }"""
RELEASE_OWNED_OFF = """                finally
                {
                    GC.KeepAlive(id);  // 变异 M1081-N：不移出桥表
                    await DisposeAsync().ConfigureAwait(false);
                }"""

OWNS_SESSION_GATE = """        if (!OwnsSession(session))
        {
            return;
        }"""
OWNS_SESSION_GATE_OFF = """        GC.KeepAlive(session);  // 变异 M1081-O：不查会话归属"""

OBSERVE_TURN_END = "                lifecycle.ClaimedTurns.ObserveTurnEnd(SessionId, turnEnd.Turn, turnEnd.Reason);"
OBSERVE_TURN_END_OFF = "                GC.KeepAlive(turnEnd);  // 变异 M1081-P：不记终局"

EVENT_RELEASE_TURN = "                ModelControl?.ReleaseTurn(unchecked((int)turnEnd.Turn));"
EVENT_RELEASE_TURN_OFF = "                GC.KeepAlive(ModelControl);  // 变异 M1081-Q：不释放钉住"

ASSISTANT_DELIVER = """            if (@event is AssistantMessageEvent assistant)
            {
                var tail = _outputTail ?? lifecycle.OutputTail;
                if (tail is not null) _ = tail.DeliverAsync(SessionId, assistant);
            }"""
ASSISTANT_DELIVER_OFF = """            if (@event is AssistantMessageEvent assistant)
            {
                GC.KeepAlive(assistant);  // 变异 M1081-R：不排输出尾
            }"""

CLAIM_TURN = "        RequireLifecycle().ClaimedTurns.Claim(SessionId, turn);"
CLAIM_TURN_OFF = "        GC.KeepAlive(turn);  // 变异 M1081-S：不绑回合"

AGENT_ERROR_OBSERVE = "        RequireLifecycle().PromptErrors.Observe(SessionId, AcpPromptErrorRegistry.Describe(error));"
AGENT_ERROR_OBSERVE_OFF = "        GC.KeepAlive(error);  // 变异 M1081-T：不认领错误"

AGENT_STATUS = """        RequireLifecycle().CancelCompletions.ObserveAgentStatus(
            SessionId, status == AgentStatus.Idle);"""
AGENT_STATUS_OFF = """        RequireLifecycle().CancelCompletions.ObserveAgentStatus(
            SessionId, true);  // 变异 M1081-U：无视状态一律完成"""

PROMPT_ROUTE = """            var stopReason = ownedSessions.TryGetValue(sessionId, out var promptOwned)
                && promptOwned.IsLifecycleBound
                ? await promptOwned.PromptAsync(parameters, cancellationToken).ConfigureAwait(false)"""
PROMPT_ROUTE_OFF = """            var stopReason = ownedSessions.TryGetValue(sessionId, out var promptOwned)
                && promptOwned.IsLifecycleBound
                && DateTime.UtcNow.Ticks < 0  // 变异 M1081-V：不走会话模块
                ? await promptOwned.PromptAsync(parameters, cancellationToken).ConfigureAwait(false)"""

MUTATIONS = [
    ("M1081-A", SESSION, PROMPT_CLOSING, PROMPT_CLOSING_OFF, {T_PROMPT}),
    ("M1081-B", SESSION, SINGLE_FLIGHT, SINGLE_FLIGHT_OFF, {T_PROMPT}),
    ("M1081-C", SESSION, MARK_QUEUED, MARK_QUEUED_OFF,
     {"AcpProcessHostTests.QueuedAgentErrorRejectsTheTurnThroughTheRealEvent"}),
    ("M1081-D", SESSION, SETTLE_DRAIN, SETTLE_DRAIN_OFF,
     {"AcpProcessHostTests.AFailureArrivingOnlyAtSettleDrainRejectsThePrompt"}),
    ("M1081-E", SESSION, CANCEL_WAIT, CANCEL_WAIT_OFF, {T_CANCEL}),
    ("M1081-F", SESSION, MESSAGE_CHUNK, MESSAGE_CHUNK_OFF,
     {T_PROMPT, "AcpBridgeHandlersTests.T279AssistantTextEmitsAnAgentMessageChunk"}),
    ("M1081-G", SESSION, RELEASE_TURN, RELEASE_TURN_OFF,
     {"AcpBridgeHandlersTests.T313AFailedPromptReleasesTheTurnPin"}),
    ("M1081-H", SESSION, CANCEL_BODY, CANCEL_BODY_ALWAYS_DELEGATE, {T_CANCEL}),
    ("M1081-I", SESSION, CANCEL_BODY, CANCEL_BODY_NO_DELEGATE, {T_CANCEL}),
    ("M1081-J", SESSION, CLOSE_MARK, CLOSE_MARK_OFF,
     {T_CLOSE, "AcpProcessHostTests.OwnedSessionConfigSurfaceRejectsSetConfigWhileClosing"}),
    ("M1081-K", SESSION, SAVE_SELECTION, SAVE_SELECTION_OFF, {T_CLOSE}),
    ("M1081-L", SESSION, CLOSE_FLUSHER, CLOSE_FLUSHER_OFF,
     {T_CLOSE, "AcpProcessHostTests.OwnedSessionConfigSurfaceRejectsSetConfigWhileClosing"}),
    ("M1081-M", SESSION, DISPOSE_AGENT, DISPOSE_AGENT_OFF, {T_CLOSE, T_CLOSEFAIL}),
    ("M1081-N", SESSION, RELEASE_OWNED, RELEASE_OWNED_OFF, {T_CLOSE, T_CLOSEFAIL}),
    ("M1081-O", SESSION, OWNS_SESSION_GATE, OWNS_SESSION_GATE_OFF, {T_EVENTS}),
    ("M1081-P", SESSION, OBSERVE_TURN_END, OBSERVE_TURN_END_OFF, {T_EVENTS}),
    ("M1081-Q", SESSION, EVENT_RELEASE_TURN, EVENT_RELEASE_TURN_OFF, {T_EVENTS}),
    ("M1081-R", SESSION, ASSISTANT_DELIVER, ASSISTANT_DELIVER_OFF, {T_EVENTS}),
    ("M1081-S", SESSION, CLAIM_TURN, CLAIM_TURN_OFF, {T_EVENTS}),
    ("M1081-T", SESSION, AGENT_ERROR_OBSERVE, AGENT_ERROR_OBSERVE_OFF, {T_EVENTS}),
    ("M1081-U", SESSION, AGENT_STATUS, AGENT_STATUS_OFF, {T_EVENTS}),
    ("M1081-V", HANDLERS, PROMPT_ROUTE, PROMPT_ROUTE_OFF, {T_WPROMPT}),
]

FAIL_RE = re.compile(r"失败\s+Dsh\.Acp\.Tests\.([A-Za-z0-9_]+)\.([A-Za-z0-9_]+)")


def replace_once(text: str, old: str, new: str) -> str:
    if text.count(old) != 1:
        raise SystemExit(f"anchor count {text.count(old)} for {old[:80]!r}")
    return text.replace(old, new, 1)


def build() -> tuple[int, str]:
    result = subprocess.run(
        ["dotnet", "build", str(PROJECT), "--nologo", "-m:1",
         "-nodeReuse:false", "-v", "quiet"],
        cwd=REPO, capture_output=True, text=True, encoding="utf-8", errors="replace",
        timeout=600, env={**os.environ, "MSBUILDDISABLENODEREUSE": "1"},
    )
    return result.returncode, result.stdout + result.stderr


def run() -> tuple[int, str]:
    try:
        result = subprocess.run(
            ["dotnet", "test", str(PROJECT), "--no-build", "--nologo",
             "-m:1", "-nodeReuse:false", "-v", "minimal"],
            cwd=REPO, capture_output=True, text=True, encoding="utf-8", errors="replace",
            timeout=180, env={**os.environ, "MSBUILDDISABLENODEREUSE": "1"},
        )
    except subprocess.TimeoutExpired:
        return -1, "TIMEOUT"
    return result.returncode, result.stdout + result.stderr


def red_cases(output: str) -> set[str]:
    found: set[str] = set()
    for line in output.splitlines():
        if "失败 " not in line and "[FAIL]" not in line:
            continue
        match = FAIL_RE.search(line)
        if match:
            cls, method = match.groups()
            found.add(f"{cls}.{method}")
    return found


def read(path: Path) -> tuple[str, str]:
    raw = path.read_bytes()
    newline = "\r\n" if b"\r\n" in raw else "\n"
    return raw.decode("utf-8").replace("\r\n", "\n"), newline


def write(path: Path, text: str, newline: str) -> None:
    payload = text.replace("\r\n", "\n").replace("\n", newline).encode("utf-8")
    tmp = path.with_name(path.name + ".muttmp")
    tmp.write_bytes(payload)
    os.replace(tmp, path)


def main() -> int:
    originals = {path: read(path) for path in {m[1] for m in MUTATIONS}}
    only = {arg for arg in sys.argv[1:] if arg.startswith("M1081")}
    rows = []
    try:
        for label, path, old, new, expected in MUTATIONS:
            if only and label not in only:
                continue
            base, newline = originals[path]
            write(path, replace_once(base, old, new), newline)
            try:
                code, out = build()
                if code != 0:
                    rows.append((label, "INVALID_BUILD", set(), expected, set()))
                    print(f"{label} INVALID_BUILD\n{out[-1200:]}")
                    continue
                run_code, output = run()
                actual = red_cases(output)
                verdict = "TIMEOUT" if run_code < 0 else "RED" if actual else "FAKE_GREEN"
                missed = expected - actual
                rows.append((label, verdict, actual, expected, missed))
                print(f"{label} {verdict} actual={sorted(actual)} missed={sorted(missed)}")
            finally:
                write(path, base, newline)
    finally:
        for path, (base, newline) in originals.items():
            write(path, base, newline)

    code, out = build()
    run_code, output = run() if code == 0 else (1, "")
    baseline_ok = (
        code == 0 and run_code == 0
        and "已通过!" in output
        and "失败:     0" in output
        and re.search(r"总计:\s*609", output) is not None
    )
    print(f"RESTORE build={code} run={run_code} baseline_ok={baseline_ok}")
    if not baseline_ok:
        print(out[-800:])
        print(output[-800:])

    ok = baseline_ok
    for label, verdict, actual, expected, missed in rows:
        good = verdict == "RED" and not missed
        ok &= good
        print(f"{label}: {verdict} missed={sorted(missed)} {'OK' if good else 'NOT-DISCRIMINATING'}")
    print("ALL DISCRIMINATING" if ok else "NEEDS WORK")
    return 0 if ok else 1


if __name__ == "__main__":
    raise SystemExit(main())
