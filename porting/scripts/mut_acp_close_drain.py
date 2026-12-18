"""§792 定向变异：ACP close drain 的四条边各有牙齿。

M281 不共享 close / M282 closing 标志失效 / M283 失败不落盘 / M284 prompt 不挡 closing。

用法：python porting/scripts/mut_acp_close_drain.py
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path("E:/GitHub/deepseek-harness-dotnet")
COORDINATOR = REPO / "src/Dsh.Acp/AcpCloseCoordinator.cs"
HANDLERS = REPO / "src/Dsh.Acp/AcpBridgeHandlers.cs"
PROJECT = REPO / "test/Dsh.Acp.Tests/Dsh.Acp.Tests.csproj"
EXE = REPO / "test/Dsh.Acp.Tests/bin/Debug/net11.0/Dsh.Acp.Tests.exe"
LOGDIR = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

SHARE = "        return lazy.Value;"
SHARE_OFF = """        return new Lazy<Task>(() => RunAsync(sessionId, flusher), LazyThreadSafetyMode.ExecutionAndPublication).Value;  // 变异 M281
"""
FLAG = "    public bool IsClosing(string sessionId) => _closing.ContainsKey(sessionId);"
FLAG_OFF = "    public bool IsClosing(string sessionId) => false;  // 变异 M282"
PERSIST = "        registry.Close(sessionId);"
PERSIST_OFF = "        // 变异 M283：失败不落盘"
GUARD = "            if (promptSessionId is not null && closings.IsClosing(promptSessionId))"
GUARD_OFF = "            if (false && promptSessionId is not null && closings.IsClosing(promptSessionId))  // 变异 M284"

MUTATIONS = [
    ("M281", COORDINATOR, SHARE, SHARE_OFF, {"T291"}),
    ("M282", COORDINATOR, FLAG, FLAG_OFF, {"T292"}),
    ("M283", COORDINATOR, PERSIST, PERSIST_OFF, { "Dsh.Acp.Tests.AcpProcessHostTests.ProfileConfiguredPageSizeIsUsedBySessionListOnTheWire", "Dsh.Acp.Tests.AcpProcessHostTests.ResumeDropsAnAdapterMaterializedReasoningEffortFromThePersistedHeader", "Dsh.Acp.Tests.AcpProcessHostTests.ResumeRestoresTheRouteFromThePersistedRequestHeader", "Dsh.Acp.Tests.AcpProcessHostTests.ResumeWithoutAPersistedHeaderIgnoresTheInMemorySelectionSnapshot", "T222", "T225", "T234", "T238", "T239", "T267", "T268", "T293", "T295", "T296", "T298", "T299", "T302", "T316", "T331", "T332", "T333", "T337", "T341", "T344", "T346", "T347", "T348", "T349", "T350", "T358", "T361", "T362", "T363", "T386", "T390", "T395", "Dsh.Acp.Tests.AcpProcessHostTests.SessionResumeHandsProfileAgentOptionsToResumer", "Dsh.Acp.Tests.AcpProcessHostTests.SessionResumeHandsTheRestoredSelectionRefToResumer", "Dsh.Acp.Tests.AcpResumeEndToEndTests.CliHostCloseThenResumeRestoresFromTheRealBackend" }),
    ("M284", HANDLERS, GUARD, GUARD_OFF, {"T292"}),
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
                (LOGDIR / f"mut792_{label}.log").write_text(output, encoding="utf-8")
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
        and re.search(r"Total:\s*507\b", restore_output) is not None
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
