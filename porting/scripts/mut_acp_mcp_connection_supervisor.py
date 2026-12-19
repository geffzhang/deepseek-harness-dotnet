r"""§1085 定向变异：MCP 客户端连接监督器（重连退避／世代保护／预算耗尽／关闭屏障）。

判据：Dsh.Acp.Tests 596 条中的 14 条 §1085 判据 + 11 条 §1084 挂载判据（其余不回归）：

  T1  AcpMcpConnectionSupervisorTests.ReconnectAfterDropResyncsToolsRecomputesDelayAndIgnoresLateClose
  T2  AcpMcpConnectionSupervisorTests.GivesUpAtCapUnregistersToolsAndStopsRetrying
  T3  AcpMcpConnectionSupervisorTests.StabilityWindowResetsAttemptBudgetOnNextDisconnect
  T4  AcpMcpConnectionSupervisorTests.BrieflySuccessfulConnectDoesNotLaunderTheAttemptBudget
  T5  AcpMcpConnectionSupervisorTests.ReconnectDisabledAfterDropKeepsToolsAndReportsManualRecovery
  T6  AcpMcpConnectionSupervisorTests.ReconnectDisabledAfterInitialFailureReportsNoRegisteredTools
  T7  AcpMcpConnectionSupervisorTests.ToolListChangedResyncsAndFailedResyncKeepsPreviousGeneration
  T8  AcpMcpConnectionSupervisorTests.DisposeDuringInitialDiscoveryWithdrawsInstructionsAndClearsLateTools
  T9  AcpMcpConnectionSupervisorTests.DisposeCancelsPendingBackoffAndUnregistersTools
  T10 AcpMcpConnectionSupervisorTests.FailedGenerationCloseBarrierTimeoutStopsReconnect
  T11 AcpMcpConnectionSupervisorTests.InitialContainedFailureRetriesUntilServerRecovers
  T12 AcpMcpConnectionSupervisorTests.GiveUpCleanupRunsBehindInFlightResyncAndRemovesLateTools
  T13 AcpMcpConnectionSupervisorTests.FailedResyncDuringDisposeStaysSilent
  T14 AcpMcpConnectionSupervisorTests.PendingNotificationDuringNegotiationRunsContainedRefreshBeforeStrictStartupSync
  T_CONTAIN        AcpMcpPluginHostTests.ContainedStartupFailureLogsAndLeavesNoPartialMount
  T_STRICT_CONNECT AcpMcpPluginHostTests.StrictStartupRejectsConnectFailureAndReleasesReservation
  T_STRICT_SYNC    AcpMcpPluginHostTests.StrictStartupTurnsToolSyncFailureIntoFatalMountFailure

  M1085-A  lost 标志恒假 → 断线日志降级成失败重试文案、disabled 文案也报错分支。
  M1085-B  退避去掉指数翻倍 → 连续重试延迟不再 2→4。
  M1085-C  预算比较 > 改成 >= → 少一次重连尝试、稳定性窗口用例直接放弃。
  M1085-D  稳定性窗口条件失效 → 长期稳定连接后仍继承旧预算并放弃。
  M1085-E  连接成功时清空失败计数 → 短暂成功的崩溃循环洗掉预算、不再封顶。
  M1085-F  耗尽时不排队清场 → 工具留在注册表里。
  （无 M1085-G：真实 SDK 在连接关闭时取消在途 tools/list，迟到的换代工具无法发布，
  清场是否排在同步链尾在真连接夹具上不可单独观察；保留上游同形的链尾排队，不硬造判据。）
  M1085-H  disabled 分支两种文案对调 → 已建连断线与首连失败报告反了。
  M1085-I  忽略 list_changed 通知 → 工具表不再重同步。
  M1085-J  重同步失败不记错误日志 → 失败不可观察。
  M1085-K  去掉 disposed 静默守卫 → 卸载导致的在途同步失败被报成重同步错误。
  M1085-L  卸载不取消待定退避 → 退避等待未被取消。
  M1085-M  退避唤醒不检查 disposed/世代 → 卸载后仍新建一代连接尝试。
  M1085-N  成功连接不记录 connectedAt → 丢失 lost 语义与稳定性窗口。
  M1085-O  成功连接不发布归属指令 → Instructions 恒空。
  M1085-P  尝试失败不记 warning → 诊断缺失。
  M1085-Q  关闭屏障超时判成功 → 不记不完整拆卸且失败世代照常重连。
  M1085-R  settleFailedGeneration 把未确认关闭当已静默 → 照常重连并缺停止日志。
  M1085-S  握手期间的待办刷新被忽略 → 少跑一轮 contain 重同步。
  M1085-T  重同步改用严格启动选项 → 待办刷新冲突被抛成重同步错误。
  M1085-U  ready 恒成功 → 首连失败不再进入错误路径（挂载也不抛）。
  M1085-V  宿主非致命首连失败也回滚 → 监督器被停、命名空间预约被释放。

用法：python porting/scripts/mut_acp_mcp_connection_supervisor.py [M1085-A ...]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path("E:/GitHub/deepseek-harness-dotnet")
SUPERVISOR = REPO / "src/Dsh.Acp/AcpMcpConnectionSupervisor.cs"
HOST = REPO / "src/Dsh.Acp/AcpMcpPluginHost.cs"
PROJECT = REPO / "test/Dsh.Acp.Tests/Dsh.Acp.Tests.csproj"

T1 = "AcpMcpConnectionSupervisorTests.ReconnectAfterDropResyncsToolsRecomputesDelayAndIgnoresLateClose"
T2 = "AcpMcpConnectionSupervisorTests.GivesUpAtCapUnregistersToolsAndStopsRetrying"
T3 = "AcpMcpConnectionSupervisorTests.StabilityWindowResetsAttemptBudgetOnNextDisconnect"
T4 = "AcpMcpConnectionSupervisorTests.BrieflySuccessfulConnectDoesNotLaunderTheAttemptBudget"
T5 = "AcpMcpConnectionSupervisorTests.ReconnectDisabledAfterDropKeepsToolsAndReportsManualRecovery"
T6 = "AcpMcpConnectionSupervisorTests.ReconnectDisabledAfterInitialFailureReportsNoRegisteredTools"
T7 = "AcpMcpConnectionSupervisorTests.ToolListChangedResyncsAndFailedResyncKeepsPreviousGeneration"
T8 = "AcpMcpConnectionSupervisorTests.DisposeDuringInitialDiscoveryWithdrawsInstructionsAndClearsLateTools"
T9 = "AcpMcpConnectionSupervisorTests.DisposeCancelsPendingBackoffAndUnregistersTools"
T10 = "AcpMcpConnectionSupervisorTests.FailedGenerationCloseBarrierTimeoutStopsReconnect"
T11 = "AcpMcpConnectionSupervisorTests.InitialContainedFailureRetriesUntilServerRecovers"
T12 = "AcpMcpConnectionSupervisorTests.GiveUpCleanupRunsBehindInFlightResyncAndRemovesLateTools"
T13 = "AcpMcpConnectionSupervisorTests.FailedResyncDuringDisposeStaysSilent"
T14 = "AcpMcpConnectionSupervisorTests.PendingNotificationDuringNegotiationRunsContainedRefreshBeforeStrictStartupSync"
T_CONTAIN = "AcpMcpPluginHostTests.ContainedStartupFailureLogsAndLeavesNoPartialMount"
T_STRICT_CONNECT = "AcpMcpPluginHostTests.StrictStartupRejectsConnectFailureAndReleasesReservation"
T_STRICT_SYNC = "AcpMcpPluginHostTests.StrictStartupTurnsToolSyncFailureIntoFatalMountFailure"

MUTATIONS = [
    (
        "M1085-A",
        SUPERVISOR,
        "            lost = _connectedAt is not null;",
        "            lost = _connectedAt is null && DateTime.UtcNow.Ticks < 0;  // 变异 M1085-A",
        {T1, T5},
    ),
    (
        "M1085-B",
        SUPERVISOR,
        "                        _policy.InitialDelayMs * Math.Pow(2, _failedAttempts - 1));",
        "                        _policy.InitialDelayMs);  // 变异 M1085-B",
        {T2},
    ),
    (
        "M1085-C",
        SUPERVISOR,
        "                if (_failedAttempts > _policy.MaxAttempts)",
        "                if (_failedAttempts >= _policy.MaxAttempts)  // 变异 M1085-C",
        {T2, T3, T4},
    ),
    (
        "M1085-D",
        SUPERVISOR,
        "                if (_connectedAt is { } connectedAt && NowMs() - connectedAt >= _policy.MaxDelayMs)",
        "                if (_connectedAt is { } connectedAt && connectedAt < 0)  // 变异 M1085-D",
        {T3},
    ),
    (
        "M1085-E",
        SUPERVISOR,
        """                attempt.Connected = true;
                failedAttempts = _failedAttempts;""",
        """                attempt.Connected = true;
                _failedAttempts = 0;  // 变异 M1085-E
                failedAttempts = _failedAttempts;""",
        {T1, T4, T11},
    ),
    (
        "M1085-F",
        SUPERVISOR,
        """                    giveUp = true;
                    EnqueueGiveUpCleanupLocked();""",
        """                    giveUp = true;  // 变异 M1085-F：不排清场""",
        {T2, T4, T12},
    ),
    (
        "M1085-H",
        SUPERVISOR,
        """            var message = lost
                ? "connection lost and reconnect is disabled — registered tools will fail until an HMR reload or Host restart"
                : "connection failed and reconnect is disabled — no tools were registered; reload the plugin or restart the Host to connect";""",
        """            var message = !lost  // 变异 M1085-H
                ? "connection lost and reconnect is disabled — registered tools will fail until an HMR reload or Host restart"
                : "connection failed and reconnect is disabled — no tools were registered; reload the plugin or restart the Host to connect";""",
        {T5, T6},
    ),
    (
        "M1085-I",
        SUPERVISOR,
        """        _ = RefreshToolsAsync(attempt);
    }

    private async Task RefreshToolsAsync(GenerationAttempt attempt)""",
        """        _ = attempt.Settled;  // 变异 M1085-I：忽略通知
    }

    private async Task RefreshToolsAsync(GenerationAttempt attempt)""",
        {T7},
    ),
    (
        "M1085-J",
        SUPERVISOR,
        """            if (!IsDisposed())
            {
                _ctx.Logger.Log(LogLevel.Error, $"{_label}: tool re-sync failed: {error}");
            }""",
        """            if (!IsDisposed())
            {
                _ = error;  // 变异 M1085-J：不记重同步失败
            }""",
        {T7},
    ),
    (
        "M1085-K",
        SUPERVISOR,
        """            if (!IsDisposed())
            {
                _ctx.Logger.Log(LogLevel.Error, $"{_label}: tool re-sync failed: {error}");
            }""",
        """            _ctx.Logger.Log(LogLevel.Error, $"{_label}: tool re-sync failed: {error}");  // 变异 M1085-K""",
        {T13},
    ),
    (
        "M1085-L",
        SUPERVISOR,
        "        CancelQuietly(reconnectCts);",
        "        _ = reconnectCts;  // 变异 M1085-L：不取消待定退避",
        {T9},
    ),
    (
        "M1085-M",
        SUPERVISOR,
        """            if (_disposed || !ReferenceEquals(_reconnectCts, cts))
            {
                return;
            }

            _reconnectCts = null;
            var attempt = new GenerationAttempt();""",
        """            if (DateTime.UtcNow.Ticks < 0)  // 变异 M1085-M
            {
                return;
            }

            _ = cts;
            _reconnectCts = null;
            var attempt = new GenerationAttempt();""",
        {T9},
    ),
    (
        "M1085-N",
        SUPERVISOR,
        "                _connectedAt = NowMs();",
        "                _connectedAt = null;  // 变异 M1085-N",
        {T1, T3, T5},
    ),
    (
        "M1085-O",
        SUPERVISOR,
        "                _serverInstructions = connection.Instructions;",
        "                _serverInstructions = string.Empty;  // 变异 M1085-O",
        {T11},
    ),
    (
        "M1085-P",
        SUPERVISOR,
        """            if (IsCurrent(attempt))
            {
                _ctx.Logger.Log(LogLevel.Warning, $"{_label}: connection attempt failed: {error}");
            }""",
        """            if (IsCurrent(attempt))
            {
                _ = error;  // 变异 M1085-P：不记尝试失败
            }""",
        {T2},
    ),
    (
        "M1085-Q",
        SUPERVISOR,
        """        catch (TimeoutException)
        {
            return false;
        }
        catch (Exception)
        {
            // 上游：attached 世代 close 抛错后仍继续等待关闭信号，不立即判失败。
        }""",
        """        catch (TimeoutException)
        {
            return true;  // 变异 M1085-Q
        }
        catch (Exception)
        {
            // 上游：attached 世代 close 抛错后仍继续等待关闭信号，不立即判失败。
        }""",
        {T8, T10},
    ),
    (
        "M1085-R",
        SUPERVISOR,
        "        if (!quiesced)",
        "        if (!quiesced && DateTime.UtcNow.Ticks < 0)  // 变异 M1085-R",
        {T10},
    ),
    (
        "M1085-S",
        SUPERVISOR,
        """            if (pendingRefresh)
            {
                // 连接握手期间到达的 list_changed 通知按普通重同步（contain）排在前面，
                // 不消耗当前尝试的严格启动语义。
                _ = RefreshToolsAsync(attempt);
            }""",
        """            if (pendingRefresh && DateTime.UtcNow.Ticks < 0)  // 变异 M1085-S
            {
                // 连接握手期间到达的 list_changed 通知按普通重同步（contain）排在前面，
                // 不消耗当前尝试的严格启动语义。
                _ = RefreshToolsAsync(attempt);
            }""",
        {T14},
    ),
    (
        "M1085-T",
        SUPERVISOR,
        "            await EnqueueSyncAsync(attempt, _bridgeOptions).ConfigureAwait(false);",
        "            await EnqueueSyncAsync(attempt, _startupBridgeOptions).ConfigureAwait(false);  // 变异 M1085-T",
        {T14},
    ),
    (
        "M1085-U",
        SUPERVISOR,
        "            connected = attempt.Connected && ReferenceEquals(_current, attempt) && !_disposed;",
        "            connected = true;  // 变异 M1085-U",
        {T6, T11, T14, T_CONTAIN, T_STRICT_CONNECT, T_STRICT_SYNC},
    ),
    (
        "M1085-V",
        HOST,
        """            // 非致命首连失败：监督器保留并进入重连循环；这里只留一条可检索的启动错误。
            agentCtx.Logger.Log(""",
        """            // 变异 M1085-V：非致命首连失败也回滚释放预约。
            await RollbackAsync(owner, config.ServerName, connectionEffect, unloadListener, supervisor)
                .ConfigureAwait(false);
            agentCtx.Logger.Log(""",
        {T_CONTAIN},
    ),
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
    only = {arg for arg in sys.argv[1:] if arg.startswith("M1085")}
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
        and re.search(r"总计:\s*596", output) is not None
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
