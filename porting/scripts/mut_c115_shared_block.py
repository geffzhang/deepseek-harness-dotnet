"""§752 定向变异：未知 ContentBlock 的 fail-closed 门必须有牙齿。

M127 未知块放行（回到旧共享面）。

用法：python porting/scripts/mut_c115_shared_block.py
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path("E:/GitHub/deepseek-harness-dotnet")
SOURCE = REPO / "src/Dsh.Session/SessionEventSnapshot.cs"
PROJECT = REPO / "test/Dsh.Session.Tests/Dsh.Session.Tests.csproj"
EXE = REPO / "test/Dsh.Session.Tests/bin/Debug/net11.0/Dsh.Session.Tests.exe"
LOGDIR = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

ANCHOR = """        _ => throw new InvalidOperationException(
            $"{subject}: content block type \\"{block.GetType().Name}\\" at {field} has no detach rule"),"""
OFF = """        _ => block,  // 变异 M127：未知块放行"""

BY_FULL = {
    "Dsh.Session.Tests.SharedBlockSurfaceTests.ACustomContentBlockWithAMutableListIsRejectedAtAppend": "T1",
    "Dsh.Session.Tests.SharedBlockSurfaceTests.UnknownChunksAndUnknownBlocksAreBothRejected": "T3",
}
FAIL_RE = re.compile(r"^\s+([Dsh][A-Za-z0-9_.]+) \[FAIL\]", re.M)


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
        match = re.search(r"\.T(\d+)", full)
        result.add(BY_FULL.get(full, "T" + match.group(1) if match else full))
    return result


def read() -> tuple[str, str]:
    with SOURCE.open("r", encoding="utf-8", newline="") as handle:
        text = handle.read()
    return text, "\r\n" if "\r\n" in text else "\n"


def write(text: str, newline: str) -> None:
    with SOURCE.open("w", encoding="utf-8", newline="") as handle:
        handle.write(text.replace("\r\n", "\n").replace("\n", newline))


def main() -> int:
    original, newline = read()
    if original.count(ANCHOR) != 1:
        print(f"ANCHOR expected 1 hit, got {original.count(ANCHOR)}")
        return 2

    try:
        write(original.replace(ANCHOR, OFF, 1), newline)
        code, out = build()
        if code != 0:
            print(f"BUILD-FAIL\n{out[-1200:]}")
            return 1
        run_code, output = run()
        (LOGDIR / "mut752_M127.log").write_text(output, encoding="utf-8")
        actual = reds(output)
        print(f"M127 run={run_code} actual={sorted(actual)}")
    finally:
        write(original, newline)

    restore_code, restore_out = build()
    restore_run, restore_output = run() if restore_code == 0 else (1, "")
    baseline_ok = (
        restore_code == 0
        and restore_run == 0
        and not reds(restore_output)
        and re.search(r"Total:\s*357\b", restore_output) is not None
    )
    print(f"RESTORE build={restore_code} run={restore_run} baseline_ok={baseline_ok}")
    if not baseline_ok:
        print(restore_out[-800:])
        print(restore_output[-800:])
    ok = baseline_ok and actual == {"T1", "T3"}
    print(f"expected=['T1','T3'] actual={sorted(actual)} {'OK' if ok else 'NOT-DISCRIMINATING'}")
    return 0 if ok else 1


if __name__ == "__main__":
    sys.exit(main())
