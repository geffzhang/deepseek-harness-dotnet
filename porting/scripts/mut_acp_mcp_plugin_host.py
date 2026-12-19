r"""§1084 定向变异：MCP 客户端插件真挂载（作用域预约／真连接／初始工具同步／卸载释放／首连失败处置）。

判据：Dsh.Acp.Tests 612 条中的 11 条 §1084 判据（其余 546 条既有判据不回归）：

  T_CONNECT        AcpMcpPluginHostTests.PluginConnectsSyncsAndRegistersToolsInAgentScope
  T_DUP            AcpMcpPluginHostTests.PluginRejectsDuplicateServerNameWithinSameScopeAndKeepsFirst
  T_SCOPES         AcpMcpPluginHostTests.DifferentScopesCanPublishTheSameServerName
  T_FIBER          AcpMcpPluginHostTests.FiberDisposalUnregistersToolsAndDisposesTransport
  T_STRICT_CONNECT AcpMcpPluginHostTests.StrictStartupRejectsConnectFailureAndReleasesReservation
  T_CONTAIN        AcpMcpPluginHostTests.ContainedStartupFailureLogsAndLeavesNoPartialMount
  T_RECONNECT      AcpMcpPluginHostTests.InvalidReconnectIsRejectedBeforeTransportFactoryRuns
  T_STRICT_SYNC    AcpMcpPluginHostTests.StrictStartupTurnsToolSyncFailureIntoFatalMountFailure
  T_STRICT_CONFLICT AcpMcpPluginHostTests.StrictStartupUsesThrowForRegistrationConflictsButLooseStartupContains
  T_COMPOSE        AcpMcpPluginHostTests.ComposeSetupCanMountTheRealPluginFromAcpServerDeclarations
  T_WIRE           AcpMcpPluginHostTests.WireFactoryDefaultsToTheRealPluginAndPreservesExplicitEndpoints

  M1084-A  重连策略解析挪到预约之后 → 错配置先占住服务名，改对后同作用域再挂被拒。
  M1084-B  命名空间预约按进程根而不是按作用域 → 两个 Agent 不能再挂同名服务。
  M1084-C  重名预约不拒绝 → 同一作用域第二个实例照常连接并注册工具。
  M1084-D  重名错误话术的破折号换成连字符 → 与上游文案不一致。
  M1084-E  首连失败回滚不释放预约 → 同名服务无法再挂。
  M1084-F  failOnStartupError 的致命分支失效 → 严格启动失败被静默容纳。
  M1084-G  容纳分支不记错误日志 → 失败没有可观察痕迹。
  M1084-H  注册冲突策略恒为 Contain → 严格启动下冲突不再致命。
  M1084-J  effect 里的停止动作被抹掉 → fiber 卸载不再释放连接／工具。
  （无 M1084-K：effect 与 internal/plugin 两条卸载路径并存，抹掉任一条另一条仍完成释放；
  两条都抹掉已由 M1084-J 覆盖，不硬造重复判据。）
  M1084-L  停止时不释放连接 → 传输没有 Dispose。
  （无 M1084-M：fiber 卸载时 ToolRuntime 的作用域层自带撤销，generation disposer 在当前
  首挂管线上不可单独观察——它服务的是后续 listChanged/resync 换代，留到那一刀再钉。）
  M1084-N  WireFactory 不再给默认插件 → 宿主默认只做声明校验。
  M1084-O  WireFactory 覆盖显式插件 → 调用方给的端点不被尊重。
  M1084-P  首连失败致命错误文案漂移 → 消息不再对齐上游。

用法：python porting/scripts/mut_acp_mcp_plugin_host.py [M1084-A ...]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path("E:/GitHub/deepseek-harness-dotnet")
HOST = REPO / "src/Dsh.Acp/AcpMcpPluginHost.cs"
SUPERVISOR = REPO / "src/Dsh.Acp/AcpMcpConnectionSupervisor.cs"
CLI = REPO / "src/Dsh.Acp/AcpCliHost.cs"
PROJECT = REPO / "test/Dsh.Acp.Tests/Dsh.Acp.Tests.csproj"

T_CONNECT = "AcpMcpPluginHostTests.PluginConnectsSyncsAndRegistersToolsInAgentScope"
T_DUP = "AcpMcpPluginHostTests.PluginRejectsDuplicateServerNameWithinSameScopeAndKeepsFirst"
T_SCOPES = "AcpMcpPluginHostTests.DifferentScopesCanPublishTheSameServerName"
T_FIBER = "AcpMcpPluginHostTests.FiberDisposalUnregistersToolsAndDisposesTransport"
T_STRICT_CONNECT = "AcpMcpPluginHostTests.StrictStartupRejectsConnectFailureAndReleasesReservation"
T_CONTAIN = "AcpMcpPluginHostTests.ContainedStartupFailureLogsAndLeavesNoPartialMount"
T_RECONNECT = "AcpMcpPluginHostTests.InvalidReconnectIsRejectedBeforeTransportFactoryRuns"
T_STRICT_SYNC = "AcpMcpPluginHostTests.StrictStartupTurnsToolSyncFailureIntoFatalMountFailure"
T_STRICT_CONFLICT = "AcpMcpPluginHostTests.StrictStartupUsesThrowForRegistrationConflictsButLooseStartupContains"
T_COMPOSE = "AcpMcpPluginHostTests.ComposeSetupCanMountTheRealPluginFromAcpServerDeclarations"
T_WIRE = "AcpMcpPluginHostTests.WireFactoryDefaultsToTheRealPluginAndPreservesExplicitEndpoints"

POLICY_FIRST = """        // 上游在预约之前解析重连策略：程序化构造的错配置先让本实例失败，不动已有实例。
        var policy = AcpMcpClient.ResolveReconnectPolicy(
            config.Reconnect, $"mcp-client({config.ServerName}): reconnect");

        var owner = ScopeGraph.Of(agentCtx) ?? agentCtx.Root;
        Reserve(owner, config.ServerName);"""
POLICY_LAST = """        var owner = ScopeGraph.Of(agentCtx) ?? agentCtx.Root;
        Reserve(owner, config.ServerName);
        var policy = AcpMcpClient.ResolveReconnectPolicy(
            config.Reconnect, $"mcp-client({config.ServerName}): reconnect");  // 变异 M1084-A"""

SCOPED_OWNER = "        var owner = ScopeGraph.Of(agentCtx) ?? agentCtx.Root;"
SCOPED_OWNER_OFF = "        var owner = agentCtx.Root;  // 变异 M1084-B"

RESERVE = "            if (!names.Add(serverName))"
RESERVE_OFF = "            if (!names.Add(serverName) && DateTime.UtcNow.Ticks < 0)  // 变异 M1084-C"

RESERVE_MESSAGE = '                $"mcp-client: serverName \\"{serverName}\\" is already in use by another mcp-client instance — pick a unique serverName in cordis.yml");'
RESERVE_MESSAGE_OFF = '                $"mcp-client: serverName \\"{serverName}\\" is already in use by another mcp-client instance - pick a unique serverName in cordis.yml");  // 变异 M1084-D'

ROLLBACK_RELEASE = "                _ = names.Remove(serverName);"
ROLLBACK_RELEASE_OFF = "                _ = serverName;  // 变异 M1084-E：预约不释放"

FATAL = """            if (config.FailOnStartupError)
            {
                throw new InvalidOperationException("""
FATAL_OFF = """            if (config.FailOnStartupError && DateTime.UtcNow.Ticks < 0)  // 变异 M1084-F
            {
                throw new InvalidOperationException("""

CONTAIN_LOG = """            agentCtx.Logger.Log(
                LogLevel.Error,
                $"mcp-client({config.ServerName}): initial connection or tool synchronization failed: {error.Message}");"""
CONTAIN_LOG_OFF = """            _ = error.Message;  // 变异 M1084-G：容纳分支不记日志"""

REGISTRATION_POLICY = """        _startupBridgeOptions = config.FailOnStartupError
            ? _bridgeOptions with { RegistrationFailure = AcpMcpRegistrationFailure.Throw }
            : _bridgeOptions;"""
REGISTRATION_POLICY_OFF = """        _startupBridgeOptions = _bridgeOptions;  // 变异 M1084-H"""

EFFECT_STOP = "                () => new Effect.Disposer(() => new ValueTask(stop.Value)),"
EFFECT_STOP_OFF = "                () => new Effect.Disposer(() => default),  // 变异 M1084-J"

STOP_CONNECTION = """            if (supervisor is not null)
            {
                await supervisor.DisposeAsync().ConfigureAwait(false);
            }
        }
        finally
        {
            Release(owner, serverName);"""
STOP_CONNECTION_OFF = """            _ = supervisor;  // 变异 M1084-L：停止时不释放连接
        }
        finally
        {
            Release(owner, serverName);"""

WIRE_DEFAULT = "        var mcpPlugin = options.McpPlugin ?? AcpMcpPluginHost.Create();"
WIRE_DEFAULT_OFF = "        var mcpPlugin = options.McpPlugin;  // 变异 M1084-N"

WIRE_EXPLICIT = "            McpPlugin = mcpPlugin,"
WIRE_EXPLICIT_OFF = "            McpPlugin = AcpMcpPluginHost.Create(),  // 变异 M1084-O"

FATAL_MESSAGE = """                throw new InvalidOperationException(
                    $"mcp-client({config.ServerName}): initial connection or tool synchronization failed",
                    outcome.Error);"""
FATAL_MESSAGE_OFF = """                throw new InvalidOperationException(
                    $"mcp-client({config.ServerName}): initial connection or tool sync failed",
                    outcome.Error);  // 变异 M1084-P"""

MUTATIONS = [
    ("M1084-A", HOST, POLICY_FIRST, POLICY_LAST, {T_RECONNECT}),
    ("M1084-B", HOST, SCOPED_OWNER, SCOPED_OWNER_OFF, {T_SCOPES}),
    ("M1084-C", HOST, RESERVE, RESERVE_OFF, {T_DUP}),
    ("M1084-D", HOST, RESERVE_MESSAGE, RESERVE_MESSAGE_OFF, {T_DUP}),
    ("M1084-E", HOST, ROLLBACK_RELEASE, ROLLBACK_RELEASE_OFF, {T_STRICT_CONNECT, T_CONTAIN}),
    ("M1084-F", HOST, FATAL, FATAL_OFF, {T_STRICT_CONNECT, T_STRICT_SYNC, T_STRICT_CONFLICT}),
    ("M1084-G", HOST, CONTAIN_LOG, CONTAIN_LOG_OFF, {T_CONTAIN}),
    ("M1084-H", SUPERVISOR, REGISTRATION_POLICY, REGISTRATION_POLICY_OFF, {T_STRICT_CONFLICT}),
    ("M1084-J", HOST, EFFECT_STOP, EFFECT_STOP_OFF, {T_FIBER}),
    ("M1084-L", HOST, STOP_CONNECTION, STOP_CONNECTION_OFF, {T_FIBER}),
    ("M1084-N", CLI, WIRE_DEFAULT, WIRE_DEFAULT_OFF, {T_WIRE}),
    ("M1084-O", CLI, WIRE_EXPLICIT, WIRE_EXPLICIT_OFF, {T_WIRE}),
    ("M1084-P", HOST, FATAL_MESSAGE, FATAL_MESSAGE_OFF, {T_STRICT_CONNECT}),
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
    only = {arg for arg in sys.argv[1:] if arg.startswith("M1084")}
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
        and re.search(r"总计:\s*612", output) is not None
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
