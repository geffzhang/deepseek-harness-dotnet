r"""§1073 定向变异：acp 工厂 create/resume 的组合期 setup 把选择装进 agent 作用域。

判据：Dsh.Acp.Tests 602 条中的 2 条 §1073 判据。

  T_SCOPE  AcpCliHostTests.FactorySetupInstallsProfileSelectionIntoAgentScope
  T_NONE   AcpCliHostTests.FactorySetupLeavesRequestUntouchedWithoutARoute

  M1073-A create 委托不传 Setup（工厂不装配选择） → T_SCOPE 红。
  M1073-B SelectionSetup 恒返回 null（profile 有路由也不装） → T_SCOPE 红。
  M1073-C Setup 把选择装到游离 ctx 而非 agentCtx → T_SCOPE 红。
  M1073-D resume 委托不传 Setup → 无 resume 端到端判据覆盖（§1072 同因，close gate 挡在工厂前），
          无判别力，不列入 MUTATIONS，只在此说明。

用法：python porting/scripts/mut_acp_agent_factory_setup.py [M1073-A ...]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path("E:/GitHub/deepseek-harness-dotnet")
SESSION = REPO / "src/Dsh.Acp/AcpSession.cs"
PROJECT = REPO / "test/Dsh.Acp.Tests/Dsh.Acp.Tests.csproj"

T_SCOPE = "AcpCliHostTests.FactorySetupInstallsProfileSelectionIntoAgentScope"
T_NONE = "AcpCliHostTests.FactorySetupLeavesRequestUntouchedWithoutARoute"

CREATE_SETUP = (
    "                Meta = new SessionCreationMeta { Cwd = cwd },\n"
    "                AgentOptions = agentOptions,\n"
    "                Setup = ComposeSetup(agentOptions, mcpServers, cwd, mcpPlugin, selection),"
)
CREATE_SETUP_OFF = (
    "                Meta = new SessionCreationMeta { Cwd = cwd },\n"
    "                AgentOptions = agentOptions,"
)

GUARD = "            if (agentOptions is null\n                || agentOptions.Provider is null\n                || agentOptions.Model is null)"
GUARD_OFF = (
    "            if (agentOptions is null\n"
    "                || agentOptions.Provider is null\n"
    "                || agentOptions.Model is null\n"
    "                || DateTime.UtcNow.Ticks > 0)"
)

INSTALL = "            var handle = ModelSelectionInstaller.Install(agentCtx, installed);"
INSTALL_OFF = "            var handle = ModelSelectionInstaller.Install(new Context(), installed);"

MUTATIONS = [
    ("M1073-A", SESSION, CREATE_SETUP, CREATE_SETUP_OFF, {
        T_SCOPE,
        "AcpCliHostTests.CliHostSessionNewMountsDeclaredMcpServerInsideAgentSetup",
        "AcpCliHostTests.CliHostSessionNewRejectsInvalidMcpDeclarationWithoutPublishingAnAgent",
        "AcpSessionTests.CreateMountsDeclaredMcpServerIntoAgentScopeBeforePublish",
        "AcpSessionTests.CreateRejectsInvalidMcpDeclarationWithoutPublishingAnAgent",
    }),
    ("M1073-B", SESSION, GUARD, GUARD_OFF, {
        T_SCOPE,
        "AcpSessionTests.ComposeSetupIsAbsentOnlyWhenBothRouteAndServersAreAbsent",
    }),
    ("M1073-C", SESSION, INSTALL, INSTALL_OFF, {T_SCOPE}),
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
    only = {arg for arg in sys.argv[1:] if arg.startswith("M1073")}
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
        and re.search(r"总计:\s*602", output) is not None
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
