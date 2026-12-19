r"""§1056 定向变异：agentOptions 投影接进 profile 默认路由。

判据：Dsh.Acp.Tests 403 条中的 AcpDeploymentRoutingTests（+3）、
AcpProfileConfigTests（+1）与 AcpProcessHostTests（+1 真 wire）。

  M1056-A ToAgentOptions 丢 provider 键 → 规则/配置/session-new/persona 红。
  M1056-B ToAgentOptions 丢 model 键 → 规则/配置/session-new/persona 红。
  M1056-C 显式空串被当成缺席 → 空串规则/配置/session-new 三条红。
  M1056-D Profile AgentOptions 交换 provider/model → 配置/session-new/persona 红。
  M1056-E Profile InitialSelection 退化成只判 model → 两条配置判据红。
  M1056-F ProcessHost 不用 profile agentOptions 造路由 → session-new/persona/空串 wire 红。
  M1056-G ProcessHost 路由丢掉 agentOptions.Provider → session-new/persona/空串 wire 红。

用法：python porting/scripts/mut_acp_agent_options_projection.py [M1056-A ...]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path("E:/GitHub/deepseek-harness-dotnet")
ROUTING = REPO / "src/Dsh.Acp/AcpDeploymentRouting.cs"
CONFIG = REPO / "src/Dsh.Acp/AcpProfileConfig.cs"
HOST = REPO / "src/Dsh.Acp/AcpProcessHost.cs"
PROJECT = REPO / "test/Dsh.Acp.Tests/Dsh.Acp.Tests.csproj"
LOGDIR = Path(os.environ.get("TEMP", r"C:/Users/geffz/AppData/Local/Temp"))

RULE_PROVIDER_ONLY = "AcpDeploymentRoutingTests.ToAgentOptionsKeepsOnlyTheKeysThatWereActuallyGiven"
RULE_EMPTY = "AcpDeploymentRoutingTests.ToAgentOptionsTreatsAnExplicitEmptyStringAsAPresentKey"
RULE_SHARED = "AcpDeploymentRoutingTests.ToAgentOptionsAndInitialSelectionShareTheSameNullRule"
CONFIG_INITIAL = "AcpProfileConfigTests.InitialSelectionMirrorsTheUpstreamFallbackRule"
CONFIG_AGENT = "AcpProfileConfigTests.AgentOptionsKeepsOnlyTheConfiguredKeysAndFeedsTheInitialRoute"
WIRE_NEW = "AcpProcessHostTests.ProfileRouteSeedsSessionNewConfigOptions"
WIRE_EMPTY = "AcpProcessHostTests.ExplicitEmptyRouteStillSeedsSessionNewFromAgentOptions"
WIRE_PERSONA = "AcpProcessHostTests.ProfileRouteSeedsPromptPersonaWithoutHostFactory"

OPTIONAL_BOTH = (
    "            Provider = options.Provider.HasValue ? options.Provider.Value : null,"
    "\n            Model = options.Model.HasValue ? options.Model.Value : null,"
)
OPTIONAL_EMPTY = (
    "            Provider = options.Provider.HasValue && options.Provider.Value.Length > 0"
    " ? options.Provider.Value : null,"
    "\n            Model = options.Model.HasValue && options.Model.Value.Length > 0"
    " ? options.Model.Value : null,"
)
OPTIONAL_PROVIDER_OFF = (
    "            Provider = null,"
    "\n            Model = options.Model.HasValue ? options.Model.Value : null,"
)
OPTIONAL_MODEL_OFF = (
    "            Provider = options.Provider.HasValue ? options.Provider.Value : null,"
    "\n            Model = null,"
)

PROFILE_AGENT = "        AcpDeploymentRouting.AgentOptions(Provider, Model).ToAgentOptions();"
PROFILE_AGENT_SWAP = (
    "        new Dsh.AgentLoop.AgentOptions { Provider = Model, Model = Provider };"
)
PROFILE_INITIAL = (
    "    public ModelSelection? InitialSelection =>"
    "\n        AcpDeploymentRouting.InitialSelection(Provider, Model);"
)
PROFILE_INITIAL_OFF = (
    "    public ModelSelection? InitialSelection =>"
    "\n        Model is null"
    "\n            ? null"
    '\n            : new ModelSelection { Provider = Provider ?? string.Empty, Model = Model };'
)

HOST_AGENT = "        var profileAgentOptions = profile.AgentOptions;"
HOST_AGENT_OFF = "        var profileAgentOptions = new Dsh.AgentLoop.AgentOptions();"
HOST_INITIAL = "                profileAgentOptions.Provider, profileAgentOptions.Model);"
HOST_INITIAL_OFF = "                null, profileAgentOptions.Model);"

MUTATIONS = [
    ("M1056-A", ROUTING, OPTIONAL_BOTH, OPTIONAL_PROVIDER_OFF,
     {RULE_PROVIDER_ONLY, RULE_SHARED, CONFIG_AGENT, WIRE_NEW, WIRE_EMPTY, WIRE_PERSONA}),
    ("M1056-B", ROUTING, OPTIONAL_BOTH, OPTIONAL_MODEL_OFF,
     {RULE_PROVIDER_ONLY, RULE_SHARED, CONFIG_AGENT, WIRE_NEW, WIRE_EMPTY, WIRE_PERSONA}),
    ("M1056-C", ROUTING, OPTIONAL_BOTH, OPTIONAL_EMPTY,
     {RULE_EMPTY, CONFIG_AGENT, WIRE_EMPTY}),
    ("M1056-D", CONFIG, PROFILE_AGENT, PROFILE_AGENT_SWAP,
     {CONFIG_AGENT, WIRE_NEW, WIRE_PERSONA}),
    ("M1056-E", CONFIG, PROFILE_INITIAL, PROFILE_INITIAL_OFF,
     {CONFIG_INITIAL}),
    ("M1056-F", HOST, HOST_AGENT, HOST_AGENT_OFF,
     {WIRE_NEW, WIRE_EMPTY, WIRE_PERSONA}),
    ("M1056-G", HOST, HOST_INITIAL, HOST_INITIAL_OFF,
     {WIRE_NEW, WIRE_EMPTY, WIRE_PERSONA}),
]

FAIL_RE = re.compile(r"失败\s+Dsh\.Acp\.Tests\.([A-Za-z0-9_]+)\.([A-Za-z0-9_]+)")


def replace_once(text: str, old: str, new: str) -> str:
    if text.count(old) != 1:
        raise SystemExit(f"anchor count {text.count(old)} for {old[:80]!r}")
    return text.replace(old, new, 1)


def build() -> tuple[int, str]:
    result = subprocess.run(
        [
            "dotnet", "build", str(PROJECT), "--nologo", "-m:1",
            "-nodeReuse:false", "-v", "quiet",
        ],
        cwd=REPO,
        capture_output=True,
        text=True,
        encoding="utf-8",
        errors="replace",
        timeout=600,
        env={**os.environ, "MSBUILDDISABLENODEREUSE": "1"},
    )
    return result.returncode, result.stdout + result.stderr


def run() -> tuple[int, str]:
    result = subprocess.run(
        [
            "dotnet", "test", str(PROJECT), "--no-build", "--nologo",
            "-m:1", "-nodeReuse:false", "-v", "minimal",
        ],
        cwd=REPO,
        capture_output=True,
        text=True,
        encoding="utf-8",
        errors="replace",
        timeout=600,
        env={**os.environ, "MSBUILDDISABLENODEREUSE": "1"},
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
    only = {arg for arg in sys.argv[1:] if arg.startswith("M1056")}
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
                (LOGDIR / f"mut1056_{label}.log").write_text(output, encoding="utf-8")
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
        and re.search(r"总计:\s*571", output) is not None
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
