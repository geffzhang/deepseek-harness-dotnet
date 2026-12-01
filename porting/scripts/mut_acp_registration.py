"""§787 定向变异：ACP 注册完整性守卫的四条边各有牙齿。

M261 少注册一个 request / M262 ContainsRequest 假真 / M263 ContainsNotification 假假 / M264 surface 假真。

用法：python porting/scripts/mut_acp_registration.py
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path("E:/GitHub/deepseek-harness-dotnet")
HANDLERS = REPO / "src/Dsh.Acp/AcpBridgeHandlers.cs"
TABLE = REPO / "src/Dsh.Acp/AcpHandlerTable.cs"
SURFACE = REPO / "src/Dsh.Acp/AcpMethodSurface.cs"
PROJECT = REPO / "test/Dsh.Acp.Tests/Dsh.Acp.Tests.csproj"
EXE = REPO / "test/Dsh.Acp.Tests/bin/Debug/net11.0/Dsh.Acp.Tests.exe"
LOGDIR = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

REGISTER = '        table.OnRequest("session/set_config_option", async (parameters, _) =>'
REGISTER_OFF = '        table.OnRequest("session/list", async (parameters, _) =>  // 变异 M261'
CONTAINS_REQ = "    public bool ContainsRequest(string method) => _requests.ContainsKey(method);"
CONTAINS_REQ_OFF = "    public bool ContainsRequest(string method) => true;  // 变异 M262"
CONTAINS_NOTE = "    public bool ContainsNotification(string method) => _notifications.ContainsKey(method);"
CONTAINS_NOTE_OFF = "    public bool ContainsNotification(string method) => false;  // 变异 M263"
SURFACE_REQ = """    public static bool IsServerRequest(string method) =>
"""
SURFACE_REQ_OFF = """    public static bool IsServerRequest(string method) =>
        true ||  // 变异 M264
"""

MUTATIONS = [
    ("M261", HANDLERS, REGISTER, REGISTER_OFF, {"T222", "T241", "T242", "T243", "T244", "T263", "T264", "T265", "T266", "T271"}),
    ("M262", TABLE, CONTAINS_REQ, CONTAINS_REQ_OFF, {"T273", "T274"}),
    ("M263", TABLE, CONTAINS_NOTE, CONTAINS_NOTE_OFF, {"T272"}),
    ("M264", SURFACE, SURFACE_REQ, SURFACE_REQ_OFF, {"T197", "T199", "T201", "T202", "T203", "T205", "T206", "T209", "T221", "T222", "T223", "T224", "T225", "T226", "T227", "T228", "T229", "T230", "T231", "T232", "T233", "T234", "T235", "T236", "T237", "T238", "T239", "T240", "T241", "T242", "T243", "T244", "T253", "T258", "T261", "T262", "T263", "T264", "T265", "T266", "T267", "T268", "T269", "T270", "T271", "T272", "T273", "T274"}),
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
                (LOGDIR / f"mut787_{label}.log").write_text(output, encoding="utf-8")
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
        and re.search(r"Total:\s*209\b", restore_output) is not None
    )
    print(f"RESTORE build={restore_code} run={restore_run} baseline_ok={baseline_ok}")
    if not baseline_ok:
        print(restore_out[-800:])
        print(restore_output[-800:])

    ok = baseline_ok
    for label, expected, actual, verdict in rows:
        good = verdict == "RED" and (not expected or expected == actual)
        ok &= good
        print(f"{label}: {verdict} missed={sorted(expected-actual)} extra={sorted(actual-expected)} {'OK' if good else 'NOT-DISCRIMINATING'}")
    print(f"{'ALL DISCRIMINATING' if ok else 'NEEDS WORK'} restore_ok={baseline_ok}")
    return 0 if ok else 1


if __name__ == "__main__":
    sys.exit(main())
