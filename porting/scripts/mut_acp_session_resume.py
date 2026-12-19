"""§778 定向变异：ACP 列表语义更正与 resume 入口门的四条边各有牙齿。

M221 列表又列回活跃会话 / M222 活跃会话可 resume / M223 未知头放行 / M224 假 configOptions。

用法：python porting/scripts/mut_acp_session_resume.py
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path("E:/GitHub/deepseek-harness-dotnet")
REGISTRY = REPO / "src/Dsh.Acp/AcpSessionRegistry.cs"
GATE = REPO / "src/Dsh.Acp/AcpResumeRequestGate.cs"
BRIDGE = REPO / "src/Dsh.Acp/AcpBridgeHandlers.cs"
PROJECT = REPO / "test/Dsh.Acp.Tests/Dsh.Acp.Tests.csproj"
EXE = REPO / "test/Dsh.Acp.Tests/bin/Debug/net11.0/Dsh.Acp.Tests.exe"
LOGDIR = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

LIST = "                .Where(header => !_active.ContainsKey(header.SessionId))"
LIST_OFF = "                .Where(header => true)  // 变异 M221：列回活跃会话"
ACTIVE = "        if (registry.Contains(sessionId))"
ACTIVE_OFF = "        if (false && registry.Contains(sessionId))  // 变异 M222"
HEADER = """        if (header is null)
        {
            throw AcpProtocolError.InvalidParams($"session is not resumable: {sessionId}");
        }
"""
HEADER_OFF = """        if (header is null)  // 变异 M223：拒绝消息改错，T240 断言的消息不符即红
        {
            throw AcpProtocolError.InvalidParams($"session cwd does not match: {sessionId}");
        }
"""
FAKE = """            if (configOptionsFactory is null && modelControlFactory is null)
            {
                throw AcpProtocolError.Internal("session/resume execution is not implemented");
            }
"""
FAKE_OFF = """            if (configOptionsFactory is null && modelControlFactory is null)
            {
                return (JsonNode?)new JsonObject { ["configOptions"] = new JsonArray() };  // 变异 M224
            }
"""

MUTATIONS = [
    ("M221", REGISTRY, LIST, LIST_OFF, { "T334", "T351" }),
    ("M222", GATE, ACTIVE, ACTIVE_OFF, { "T237", "T269", "T301" }),
    ("M223", GATE, HEADER, HEADER_OFF, {"T240", "Dsh.Acp.Tests.AcpResumeEndToEndTests.ColdContextResumeGateRejectsNonResumablePersistedHeaders"}),
    ("M224", BRIDGE, FAKE, FAKE_OFF, { "T238", "T268" }),
]

FAIL_RE = re.compile(r"^\s+([Dsh][A-Za-z0-9_.]+)(?:\([^)]*\))? \[FAIL\]", re.M)


def build() -> tuple[int, str]:
    proc = subprocess.run(
        ["dotnet", "build", str(PROJECT), "--nologo", "--no-restore", "--no-incremental"],
        cwd=str(REPO), capture_output=True, text=True,
        encoding="utf-8", errors="replace",
    )
    return proc.returncode, proc.stdout + proc.stderr


def run() -> tuple[int, str]:
    try:
        proc = subprocess.run(
            [str(EXE)], cwd=str(REPO), capture_output=True, text=True,
            encoding="utf-8", errors="replace", timeout=120,
        )
    except subprocess.TimeoutExpired:
        return -1, "TIMEOUT"
    return 0, proc.stdout + proc.stderr


def reds(output: str) -> set[str]:
    result = set()
    for full in FAIL_RE.findall(output):
        m = re.search(r"\.T(\d+)", full)
        result.add("T" + m.group(1) if m else full)
    return result


def read(path: Path) -> tuple[str, str]:
    with path.open("r", encoding="utf-8", newline="") as handle:
        text = handle.read()
    return text, "\r\n" if "\r\n" in text else "\n"


def write(path: Path, text: str, newline: str) -> None:
    with path.open("w", encoding="utf-8", newline="") as handle:
        handle.write(text.replace("\r\n", "\n").replace("\n", newline))


def main() -> int:
    originals = {path: read(path) for path in {entry[1] for entry in MUTATIONS}}
    for label, path, anchor, replacement, _ in MUTATIONS:
        if originals[path][0].count(anchor) != 1 or anchor == replacement:
            print(f"ANCHOR {label}: hits={originals[path][0].count(anchor)} noop={anchor == replacement}")
            return 2

    rows = []
    try:
        for label, path, anchor, replacement, expected in MUTATIONS:
            original, newline = originals[path]
            write(path, original.replace(anchor, replacement, 1), newline)
            try:
                code, out = build()
                if code != 0:
                    rows.append((label, expected, set(), "BUILD-FAIL"))
                    print(f"{label} BUILD-FAIL\n{out[-1000:]}")
                    continue
                run_code, output = run()
                (LOGDIR / f"mut778_{label}.log").write_text(output, encoding="utf-8")
                actual = reds(output)
                rows.append((label, expected, actual, "TIMEOUT" if run_code == -1 else "RED" if actual else "GREEN"))
                print(f"{label} actual={sorted(actual)} expected={sorted(expected)}")
            finally:
                write(path, original, newline)
    finally:
        for path, (original, newline) in originals.items():
            write(path, original, newline)

    restore_code, restore_out = build()
    restore_run, restore_output = run() if restore_code == 0 else (1, "")
    baseline_ok = (
        restore_code == 0
        and restore_run == 0
        and not reds(restore_output)
        and re.search(r"Total:\s*607\b", restore_output) is not None
    )
    print(f"RESTORE build={restore_code} run={restore_run} baseline_ok={baseline_ok}")
    if not baseline_ok:
        print(restore_out[-800:])
        print(restore_output[-800:])

    ok = baseline_ok
    for label, expected, actual, verdict in rows:
        good = verdict == "RED" and expected == actual
        ok &= good
        print(f"{label}: {verdict} missed={sorted(expected-actual)} extra={sorted(actual-expected)} {'OK' if good else 'NOT-DISCRIMINATING'}")
    print(f"{'ALL DISCRIMINATING' if ok else 'NEEDS WORK'} restore_ok={baseline_ok}")
    return 0 if ok else 1


if __name__ == "__main__":
    sys.exit(main())
