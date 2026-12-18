r"""§1074 定向变异：AcpSession 会话模块本体（组合期 setup 装模型选择＋MCP 挂载、句柄所有权）。

判据：Dsh.Acp.Tests 518 条中的 8 条 §1074 判据。

  T_CREATE_MCP  AcpSessionTests.CreateMountsDeclaredMcpServerIntoAgentScopeBeforePublish
  T_CREATE_BAD  AcpSessionTests.CreateRejectsInvalidMcpDeclarationWithoutPublishingAnAgent
  T_COMPOSE     AcpSessionTests.ComposeSetupIsAbsentOnlyWhenBothRouteAndServersAreAbsent
  T_DISPOSE     AcpSessionTests.DisposeReleasesTheOwnedAgentAndOwnsOnlyThatInstance
  T_CLI_MOUNT   AcpCliHostTests.CliHostSessionNewMountsDeclaredMcpServerInsideAgentSetup
  T_CLI_BAD     AcpCliHostTests.CliHostSessionNewRejectsInvalidMcpDeclarationWithoutPublishingAnAgent
  T_CLI_CLOSE   AcpCliHostTests.CliHostSessionCloseDisposesTheOwnedAgent
  T_HANDOFF     AcpProcessHostTests.SessionNewHandsParsedMcpServersToCreator

  M1074-A create 组合不传 Setup（MCP 与选择都不装配） → MCP/选择判据红。
  M1074-B setup 跳过 MCP 挂载（只装模型选择） → MCP 判据红。
  M1074-C MCP 端点拿到替代 ctx 而非 agentCtx → 作用域断言红。
  M1074-D session/close 不释放会话模块句柄 → 关闭释放判据红。
  M1074-E session/new 交给工厂的 mcpServers 是空表 → 手递/挂载/拒绝判据红。
  M1074-F AcpSession.DisposeAsync 变 no-op → 释放判据红。
  M1074-G AcpSession.Owns 恒真 → owns 判据红。
  M1074-H resume 组合不传 Setup → 无 resume 端到端判据覆盖（§1072 同因），不列。

用法：python porting/scripts/mut_acp_mcp_setup.py [M1074-A ...]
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

T_CREATE_MCP = "AcpSessionTests.CreateMountsDeclaredMcpServerIntoAgentScopeBeforePublish"
T_CREATE_BAD = "AcpSessionTests.CreateRejectsInvalidMcpDeclarationWithoutPublishingAnAgent"
T_COMPOSE = "AcpSessionTests.ComposeSetupIsAbsentOnlyWhenBothRouteAndServersAreAbsent"
T_DISPOSE = "AcpSessionTests.DisposeReleasesTheOwnedAgentAndOwnsOnlyThatInstance"
T_CLI_MOUNT = "AcpCliHostTests.CliHostSessionNewMountsDeclaredMcpServerInsideAgentSetup"
T_CLI_BAD = "AcpCliHostTests.CliHostSessionNewRejectsInvalidMcpDeclarationWithoutPublishingAnAgent"
T_CLI_CLOSE = "AcpCliHostTests.CliHostSessionCloseDisposesTheOwnedAgent"
T_HANDOFF = "AcpProcessHostTests.SessionNewHandsParsedMcpServersToCreator"
T_SCOPE = "AcpCliHostTests.FactorySetupInstallsProfileSelectionIntoAgentScope"

CREATE_SETUP = (
    "                SessionId = new SessionId(sessionId),\n"
    "                Meta = new SessionCreationMeta { Cwd = cwd },\n"
    "                AgentOptions = agentOptions,\n"
    "                Setup = ComposeSetup(agentOptions, mcpServers, cwd, mcpPlugin, selection),"
)
CREATE_SETUP_OFF = (
    "                SessionId = new SessionId(sessionId),\n"
    "                Meta = new SessionCreationMeta { Cwd = cwd },\n"
    "                AgentOptions = agentOptions,"
)

MOUNT_CALL = (
    "                AcpMcpPlugin plugin = mcpPlugin ?? (static (_, _) => default);\n"
    "                await AcpMcp.MountAcpMcpServersAsync(\n"
    "                    config => plugin(agentCtx, config), mcpServers, cwd).ConfigureAwait(false);"
)
MOUNT_CALL_OFF = "                _ = mcpPlugin;"

PLUGIN_CTX = "                    config => plugin(agentCtx, config), mcpServers, cwd).ConfigureAwait(false);"
PLUGIN_CTX_OFF = "                    config => plugin(new Context(), config), mcpServers, cwd).ConfigureAwait(false);"

OWNS = "    public bool Owns(IAgent agent) => ReferenceEquals(Agent, agent);"
OWNS_OFF = "    public bool Owns(IAgent agent) => true;"

DISPOSE = "    public Task DisposeAsync() => _disposeAgent();"
DISPOSE_OFF = "    public Task DisposeAsync() => DateTime.UtcNow.Ticks > 0 ? Task.CompletedTask : _disposeAgent();"

CLOSE_DISPOSE = "                        await DisposeOwnedAsync(ownedSessions, id).ConfigureAwait(false);"
CLOSE_DISPOSE_OFF = "                        GC.KeepAlive(ownedSessions);"

CREATOR_SERVERS = (
    "                    owned = await agentCreator(\n"
    "                        sessionId, cwd, agentOptions, mcpServers, control?.SelectionRef)"
    "\n                        .ConfigureAwait(false);"
)
CREATOR_SERVERS_OFF = (
    "                    owned = await agentCreator(\n"
    "                        sessionId, cwd, agentOptions, [], control?.SelectionRef)"
    "\n                        .ConfigureAwait(false);"
)

MUTATIONS = [
    ("M1074-A", SESSION, CREATE_SETUP, CREATE_SETUP_OFF, {T_CREATE_MCP, T_CREATE_BAD, T_CLI_MOUNT, T_CLI_BAD, T_SCOPE}),
    ("M1074-B", SESSION, MOUNT_CALL, MOUNT_CALL_OFF, {T_CREATE_MCP, T_CREATE_BAD, T_CLI_MOUNT, T_CLI_BAD}),
    ("M1074-C", SESSION, PLUGIN_CTX, PLUGIN_CTX_OFF, {T_CREATE_MCP, T_CLI_MOUNT}),
    ("M1074-D", HANDLERS, CLOSE_DISPOSE, CLOSE_DISPOSE_OFF, {T_CLI_CLOSE}),
    ("M1074-E", HANDLERS, CREATOR_SERVERS, CREATOR_SERVERS_OFF, {T_HANDOFF, T_CLI_MOUNT, T_CLI_BAD}),
    ("M1074-F", SESSION, DISPOSE, DISPOSE_OFF, {T_DISPOSE, T_CLI_CLOSE}),
    ("M1074-G", SESSION, OWNS, OWNS_OFF, {T_DISPOSE}),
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
    result = subprocess.run(
        ["dotnet", "test", str(PROJECT), "--no-build", "--nologo",
         "-m:1", "-nodeReuse:false", "-v", "minimal"],
        cwd=REPO, capture_output=True, text=True, encoding="utf-8", errors="replace",
        timeout=600, env={**os.environ, "MSBUILDDISABLENODEREUSE": "1"},
    )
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
    only = {arg for arg in sys.argv[1:] if arg.startswith("M1074")}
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
        and re.search(r"总计:\s*518", output) is not None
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
    sys.exit(main())
