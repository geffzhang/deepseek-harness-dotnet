r"""§1071 定向变异：agentOptions 交给 create/resume 工厂调用点。

判据：Dsh.Acp.Tests 526 条中的 4 条 §1071 真 wire 判据。

  M1071-A session/new 不调 create 工厂 → New/Hands 判据红。
  M1071-B session/resume 不调 resume 工厂 → Resume/Hands 判据红。
  M1071-C create 工厂收到空 agentOptions（丢 profile 投影） → New provider/model + empty 判据红。
  M1071-D create 工厂收到错 cwd → New 判据 cwd 断言红。
  M1071-E ProcessHost 透传给 runtime 的 agentOptions 换成空 → New/Resume/empty 判据红。
  M1071-F resume 工厂收到错 cwd → Resume 判据 cwd 断言红。

用法：python porting/scripts/mut_acp_agent_options_factory.py [M1071-A ...]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path("E:/GitHub/deepseek-harness-dotnet")
HANDLERS = REPO / "src/Dsh.Acp/AcpBridgeHandlers.cs"
HOST = REPO / "src/Dsh.Acp/AcpProcessHost.cs"
PROJECT = REPO / "test/Dsh.Acp.Tests/Dsh.Acp.Tests.csproj"

T_NEW = "AcpProcessHostTests.SessionNewHandsProfileAgentOptionsToCreator"
T_RESUME = "AcpProcessHostTests.SessionResumeHandsProfileAgentOptionsToResumer"
T_NULL = "AcpProcessHostTests.MissingRouteHandsNullAgentOptionsToCreator"
T_EMPTY = "AcpProcessHostTests.ExplicitEmptyRouteHandsEmptyAgentOptionsToCreator"
T_CLI_CREATE = "AcpCliHostTests.CliHostSessionNewCreatesAgentThroughTheRealFactory"
T_CLI_MOUNT = "AcpCliHostTests.CliHostSessionNewMountsDeclaredMcpServerInsideAgentSetup"
T_CLI_BAD = "AcpCliHostTests.CliHostSessionNewRejectsInvalidMcpDeclarationWithoutPublishingAnAgent"
T_HANDOFF_MCP = "AcpProcessHostTests.SessionNewHandsParsedMcpServersToCreator"

NEW_CALL = (
    "                    owned = await agentCreator(\n"
    "                        sessionId, cwd, agentOptions, mcpServers, control?.SelectionRef)"
"\n"
    "                        .ConfigureAwait(false);"
)
NEW_CALL_OFF = (
    "                    await Task.CompletedTask.ConfigureAwait(false);"
)
NEW_CALL_EMPTY = (
    "                    owned = await agentCreator(\n"
    "                        sessionId, cwd, new Dsh.AgentLoop.AgentOptions(), mcpServers, control?.SelectionRef)"
    "\n                        .ConfigureAwait(false);"
)
NEW_CALL_CWD = (
    "                    owned = await agentCreator(\n"
    "                        sessionId, cwd + \"mut\", agentOptions, mcpServers, control?.SelectionRef)"
    "\n                        .ConfigureAwait(false);"
)
RESUME_CALL = (
    "                        ownedResume = await agentResumer(\n"
    "                            sessionId, resumeCwd, agentOptions, mcpServers, control?.SelectionRef)"
    "\n                            .ConfigureAwait(false);"
)
RESUME_CALL_OFF = (
    "                        await Task.CompletedTask.ConfigureAwait(false);"
)
RESUME_CALL_CWD = (
    "                        ownedResume = await agentResumer(\n"
    "                            sessionId, resumeCwd + \"mut\", agentOptions, mcpServers, control?.SelectionRef)"
    "\n                            .ConfigureAwait(false);"
)
HOST_OPTIONS = (
    "            agentOptions: profileAgentOptions,\n"
    "            closeFlusher: FlushSessionAsync,\n"
    "            // §1079：上游 listSessions / resumeSession 都判 `ctx.sessions.get(id) !== undefined`；\n"
    "            // 本仓直接读上下文真 SessionStore（含别的桥/前端持有的活会话）。\n"
    "            isLiveElsewhere: id => sessions.Get(new SessionId(id)) is not null,\n"
    "            persistedHeaderStat: persistedHeaderStat,\n"
    "            persistedHeaderList: persistedHeaderList);"
)
HOST_OPTIONS_EMPTY = (
    "            agentOptions: new Dsh.AgentLoop.AgentOptions(),\n"
    "            closeFlusher: FlushSessionAsync,\n"
    "            // §1079：上游 listSessions / resumeSession 都判 `ctx.sessions.get(id) !== undefined`；\n"
    "            // 本仓直接读上下文真 SessionStore（含别的桥/前端持有的活会话）。\n"
    "            isLiveElsewhere: id => sessions.Get(new SessionId(id)) is not null,\n"
    "            persistedHeaderStat: persistedHeaderStat,\n"
    "            persistedHeaderList: persistedHeaderList);"
)

MUTATIONS = [
    ("M1071-A", HANDLERS, NEW_CALL, NEW_CALL_OFF,
     {T_NEW, T_NULL, T_EMPTY, T_CLI_CREATE, T_CLI_MOUNT, T_CLI_BAD, T_HANDOFF_MCP}),
    ("M1071-B", HANDLERS, RESUME_CALL, RESUME_CALL_OFF, {T_RESUME}),
    ("M1071-C", HANDLERS, NEW_CALL, NEW_CALL_EMPTY, {T_NEW, T_EMPTY, T_CLI_CREATE}),
    ("M1071-D", HANDLERS, NEW_CALL, NEW_CALL_CWD, {T_NEW, T_CLI_MOUNT}),
    ("M1071-E", HOST, HOST_OPTIONS, HOST_OPTIONS_EMPTY, {T_NEW, T_RESUME, T_EMPTY, T_CLI_CREATE}),
    ("M1071-F", HANDLERS, RESUME_CALL, RESUME_CALL_CWD, {T_RESUME}),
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
    only = {arg for arg in sys.argv[1:] if arg.startswith("M1071")}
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
        and re.search(r"总计:\s*526", output) is not None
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
