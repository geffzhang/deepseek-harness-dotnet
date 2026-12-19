r"""§1058 定向变异：把 ACP 空闲取消接到真 AgentRegistry。

判据：Dsh.Acp.Tests 409 条中的 AcpProcessHostTests（+3 真 wire）。

  M1058-A ProcessHost 不把自主取消回调交给 runtime → 空闲 wire 红。
  M1058-B runtime 不把回调交给 bridge → 空闲 wire 红。
  M1058-C bridge 构造吞掉回调 → 空闲 wire 红。
  M1058-D 生产回调取到代理但用错 cancel cause → 空闲 wire 红。
  M1058-E 活跃 prompt 也误触自主取消 → 活跃 prompt wire 红（含同因 collateral）。
  M1058-F 去掉 ACP 会话登记门 → 未登记会话 wire 红（含同因 collateral）。

用法：python porting/scripts/mut_acp_cancel_autonomous.py [M1058-A ...]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path("E:/GitHub/deepseek-harness-dotnet")
PROCESS_HOST = REPO / "src/Dsh.Acp/AcpProcessHost.cs"
RUNTIME = REPO / "src/Dsh.Acp/AcpBridgeRuntime.cs"
BRIDGE_HOST = REPO / "src/Dsh.Acp/AcpBridgeHost.cs"
HANDLERS = REPO / "src/Dsh.Acp/AcpBridgeHandlers.cs"
PROJECT = REPO / "test/Dsh.Acp.Tests/Dsh.Acp.Tests.csproj"
LOGDIR = Path(os.environ.get("TEMP", r"C:/Users/geffz/AppData/Local/Temp"))

WIRE_IDLE = "AcpProcessHostTests.IdleCancelReachesTheRegisteredAgentThroughTheProcessHost"
WIRE_UNKNOWN = "AcpProcessHostTests.UnknownSessionCancelNeverReachesAnyRegisteredAgent"
WIRE_ACTIVE = "AcpProcessHostTests.ActivePromptCancelDoesNotAlsoCancelTheRegisteredAgent"
LEGACY_ACTIVE = "AcpBridgeHandlersTests.T2596CancelOfActivePromptDoesNotDelegateAutonomousWork"
LEGACY_ACTIVE_IMAGE = "AcpBridgeHandlersTests.T403CancelDuringImageAdmissionTargetsThePrompt"
LEGACY_UNKNOWN = "AcpBridgeHandlersTests.T288CancellingAnUnknownSessionIsANoOp"

# §1062 在 cancelAutonomousWork 之后插了 agentIdle 行，块结尾 ) 变 ,；锚点收窄到当前三行，
# 变异语义不变（不给 runtime 自主取消回调 / 用错 cancel cause）。
HOST_CALLBACK = (
    "            loggedRequestHeader: options.LoggedRequestHeader\n"
    "                ?? (id => sessions.Get(new SessionId(id))?.RequestHeader()),\n"
    "            cancelAutonomousWork: id =>\n"
    "                agents.Get(new SessionId(id))?.Cancel(new UserAgentCancel()),"
)
HOST_NO_CALLBACK = (
    "            loggedRequestHeader: options.LoggedRequestHeader\n"
    "                ?? (id => sessions.Get(new SessionId(id))?.RequestHeader()),"
)
HOST_WRONG_CAUSE = (
    "            loggedRequestHeader: options.LoggedRequestHeader\n"
    "                ?? (id => sessions.Get(new SessionId(id))?.RequestHeader()),\n"
    "            cancelAutonomousWork: id =>\n"
    "                agents.Get(new SessionId(id))?.Cancel(new HookAgentCancel(\"mutation\")),"
)

# §1056 在 idleCancellation 之后插了 agentIdle/deliveryServices/settleDrainer 行，结尾 ) 变 ,。
RUNTIME_PASS = (
    "            loggedRequestHeader: loggedRequestHeader,\n"
    "            idleCancellation: cancelAutonomousWork,"
)
RUNTIME_DROP = (
    "            loggedRequestHeader: loggedRequestHeader,\n"
    "            idleCancellation: null,"
)

BRIDGE_PASS = "            input, output, new AutonomousCancellation(idleCancellation), imagePromptEnabled,"
BRIDGE_DROP = "            input, output, new AutonomousCancellation(null), imagePromptEnabled,"

# §1062 给 fallback 加了大括号块；锚点收窄到当前四行，变异语义不变（无条件也调自主取消）。
HANDLER_FALLBACK = (
    "                if (!cancellations.TryCancel(sessionId))\n"
    "                {\n"
    "                    cancelAutonomousWork?.Invoke(sessionId);\n"
    "                }"
)
HANDLER_ALWAYS = (
    "                if (!cancellations.TryCancel(sessionId)) { /* no autonomous fallback */ }\n"
    "                cancelAutonomousWork?.Invoke(sessionId);"
)

HANDLER_GATE = "                if (!registry.Contains(sessionId)) return;"
HANDLER_NO_GATE = "                // mutation: no ACP session membership gate"

MUTATIONS = [
    ("M1058-A", PROCESS_HOST, HOST_CALLBACK, HOST_NO_CALLBACK,
     {WIRE_IDLE}),
    ("M1058-B", RUNTIME, RUNTIME_PASS, RUNTIME_DROP,
     {WIRE_IDLE}),
    ("M1058-C", BRIDGE_HOST, BRIDGE_PASS, BRIDGE_DROP,
     {WIRE_IDLE}),
    ("M1058-D", PROCESS_HOST, HOST_CALLBACK, HOST_WRONG_CAUSE,
     {WIRE_IDLE}),
    ("M1058-E", HANDLERS, HANDLER_FALLBACK, HANDLER_ALWAYS,
     {WIRE_ACTIVE, LEGACY_ACTIVE, LEGACY_ACTIVE_IMAGE}),
    ("M1058-F", HANDLERS, HANDLER_GATE, HANDLER_NO_GATE,
     {WIRE_UNKNOWN, LEGACY_UNKNOWN}),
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
    only = {arg for arg in sys.argv[1:] if arg.startswith("M1058")}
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
                (LOGDIR / f"mut1058_{label}.log").write_text(output, encoding="utf-8")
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
        and re.search(r"总计:\s*607", output) is not None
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
