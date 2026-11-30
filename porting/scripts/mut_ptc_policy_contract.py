"""§751 定向变异：PtcRunRequest.SandboxPolicy 退回 object 口袋必须红。

用法：python porting/scripts/mut_ptc_policy_contract.py
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path("E:/GitHub/deepseek-harness-dotnet")
SOURCE = REPO / "src/Dsh.Ptc.Runtime/PtcTypes.cs"
PROJECT = REPO / "test/Dsh.Ptc.Runtime.Tests/Dsh.Ptc.Runtime.Tests.csproj"
EXE = REPO / "test/Dsh.Ptc.Runtime.Tests/bin/Debug/net11.0/Dsh.Ptc.Runtime.Tests.exe"
LOGDIR = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

ANCHOR = "    SandboxExecutionPolicy? SandboxPolicy = null,"
OFF = "    object? SandboxPolicy = null,  // 变异 M126：退回 object 口袋"
TEST = "Dsh.Ptc.Runtime.Tests.PtcRunRequestContractTests.T2554ThePolicyFieldHasTheExecutionPolicyType"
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
    return {"T2554ThePolicyFieldHasTheExecutionPolicyType" if name == TEST else name.split(".")[-1]
            for name in FAIL_RE.findall(output)}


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
        (LOGDIR / "mut751_M126.log").write_text(output, encoding="utf-8")
        actual = reds(output)
        print(f"M126 run={run_code} actual={sorted(actual)}")
    finally:
        write(original, newline)

    restore_code, restore_out = build()
    restore_run, restore_output = run() if restore_code == 0 else (1, "")
    baseline_ok = (
        restore_code == 0
        and restore_run == 0
        and not reds(restore_output)
        and re.search(r"Total:\s*16\b", restore_output) is not None
    )
    print(f"RESTORE build={restore_code} run={restore_run} baseline_ok={baseline_ok}")
    if not baseline_ok:
        print(restore_out[-800:])
        print(restore_output[-800:])
    ok = baseline_ok and "T2554ThePolicyFieldHasTheExecutionPolicyType" in actual
    print(f"expected T2554 actual={sorted(actual)} {'OK' if ok else 'NOT-DISCRIMINATING'}")
    return 0 if ok else 1


if __name__ == "__main__":
    sys.exit(main())
