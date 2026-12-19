r"""§1072 定向变异：生产 acp 入口装真 agent-loop 工厂并接 create/resume。

判据：Dsh.Acp.Tests 612 条中的 3 条 §1072 判据。

  T_CREATE  CliHostSessionNewCreatesAgentThroughTheRealFactory
  T_WIRE    WireFactoryResumerReachesTheRealAgentLoop
  T_THIN    CliHostWithoutFactoryLeavesSessionWithoutAnAgent

  M1072-A bootstrap 不装 AgentLoop.Plugin（工厂没注册） → create/resume 判据红。
  M1072-B bootstrap 跳过 ToolRuntime.Plugin（agent-loop 静默 PENDING） → 同上。
  M1072-C WireFactory 不接 create 委托 → create 判据红。
  M1072-D WireFactory 不接 resume 委托 → resume 判据红。
  M1072-E create 工厂收到空 agentOptions → create 的 provider/model 断言红。
  M1072-F resume 工厂收到空 agentOptions → resume 的工厂入口判据仍红（缺选项不改变错误来源）→ 语义等价，移除。
  M1072-G DshCli 不打开 installAgentFactory 开关 → 无生产端到端判据覆盖，等价，移除。

用法：python porting/scripts/mut_acp_agent_factory_bootstrap.py [M1072-A ...]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path("E:/GitHub/deepseek-harness-dotnet")
BOOTSTRAP = REPO / "src/Dsh.AgentLoop/AgentFactoryBootstrap.cs"
CLIHOST = REPO / "src/Dsh.Acp/AcpCliHost.cs"
SESSION = REPO / "src/Dsh.Acp/AcpSession.cs"
PROJECT = REPO / "test/Dsh.Acp.Tests/Dsh.Acp.Tests.csproj"

T_CREATE = "AcpCliHostTests.CliHostSessionNewCreatesAgentThroughTheRealFactory"
T_WIRE = "AcpCliHostTests.WireFactoryResumerReachesTheRealAgentLoop"
T_THIN = "AcpCliHostTests.CliHostWithoutFactoryLeavesSessionWithoutAnAgent"

BOOT_AGENTLOOP = "        return await ctx.Plugin(AgentLoop.Plugin, EmptyConfig).AwaitAsync().ConfigureAwait(false);"
BOOT_AGENTLOOP_OFF = "        return null; // mutated: no agent-loop factory"
BOOT_TOOLS = "            await ctx.Plugin(ToolRuntime.Plugin).AwaitAsync().ConfigureAwait(false);"
BOOT_TOOLS_OFF = "            _ = 0; // mutated: skip tools readiness gate"

# C/D：§1074 起委托经 AcpSession 组合；变异成不组合的 null 会话（不放行创建，避免 CS0162）。
CREATE_CALL = (
    "            AgentCreator = options.AgentCreator ?? (async (sessionId, cwd, agentOptions, mcpServers, selection) =>\n"
    "                await AcpSession.CreateAsync(\n"
    "                    ctx, agents, sessionId, cwd, agentOptions, mcpServers, mcpPlugin, selection)\n"
    "                    .ConfigureAwait(false)),"
)
CREATE_CALL_OFF = (
    "            AgentCreator = options.AgentCreator ?? (static (_, _, _, _, _) =>\n"
    "                Task.FromResult<AcpSession?>(null)),"
)
RESUME_CALL = (
    "            AgentResumer = options.AgentResumer ?? (async (sessionId, cwd, agentOptions, mcpServers, selection) =>\n"
    "                await AcpSession.ResumeAsync(\n"
    "                    ctx, agents, sessionId, cwd, agentOptions, mcpServers, mcpPlugin, selection)\n"
    "                    .ConfigureAwait(false)),"
)
RESUME_CALL_OFF = (
    "            AgentResumer = options.AgentResumer ?? (static (_, _, _, _, _) =>\n"
    "                Task.FromResult<AcpSession?>(null)),"
)

CREATE_OPTIONS = (
    "                Meta = new SessionCreationMeta { Cwd = cwd },\n"
    "                AgentOptions = agentOptions,"
)
CREATE_OPTIONS_EMPTY = (
    "                Meta = new SessionCreationMeta { Cwd = cwd },\n"
    "                AgentOptions = new Dsh.AgentLoop.AgentOptions(),"
)

EXTRA_NEW = {
    "AcpCliHostTests.CliHostSessionNewMountsDeclaredMcpServerInsideAgentSetup",
    "AcpCliHostTests.CliHostSessionNewRejectsInvalidMcpDeclarationWithoutPublishingAnAgent",
    "AcpCliHostTests.FactorySetupInstallsProfileSelectionIntoAgentScope",
    "AcpCliHostTests.FactorySetupLeavesRequestUntouchedWithoutARoute",
}
EXTRA_SESSION = {
    "AcpSessionTests.CreateMountsDeclaredMcpServerIntoAgentScopeBeforePublish",
    "AcpSessionTests.CreateRejectsInvalidMcpDeclarationWithoutPublishingAnAgent",
    "AcpSessionTests.DisposeReleasesTheOwnedAgentAndOwnsOnlyThatInstance",
}

MUTATIONS = [
    ("M1072-A", BOOTSTRAP, BOOT_AGENTLOOP, BOOT_AGENTLOOP_OFF, {T_CREATE, T_WIRE} | EXTRA_NEW | EXTRA_SESSION | {
        "AcpCliHostTests.CliHostSessionCloseDisposesTheOwnedAgent",
    }),
    ("M1072-B", BOOTSTRAP, BOOT_TOOLS, BOOT_TOOLS_OFF, {T_CREATE, T_WIRE} | EXTRA_NEW | EXTRA_SESSION | {
        "AcpCliHostTests.CliHostSessionCloseDisposesTheOwnedAgent",
    }),
    ("M1072-C", CLIHOST, CREATE_CALL, CREATE_CALL_OFF, {T_CREATE} | EXTRA_NEW),
    ("M1072-D", CLIHOST, RESUME_CALL, RESUME_CALL_OFF, {T_WIRE}),
    ("M1072-E", SESSION, CREATE_OPTIONS, CREATE_OPTIONS_EMPTY, {T_CREATE}),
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
    only = {arg for arg in sys.argv[1:] if arg.startswith("M1072")}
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
    sys.exit(main())
