"""§755 定向变异：绑定全局 / 错误类 / 成员名的四道门各有牙齿。

M133 保留全局名放行 / M134 重复全局放行 / M135 错误类撞槽放行 / M136 坏成员名放行。

用法：python porting/scripts/mut_ptc_bindings.py
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path("E:/GitHub/deepseek-harness-dotnet")
SOURCE = REPO / "src/Dsh.Ptc.Runtime/PtcRuntime.cs"
PROJECT = REPO / "test/Dsh.Ptc.Runtime.Tests/Dsh.Ptc.Runtime.Tests.csproj"
EXE = REPO / "test/Dsh.Ptc.Runtime.Tests/bin/Debug/net11.0/Dsh.Ptc.Runtime.Tests.exe"
LOGDIR = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

GLOBAL_RESERVED = "if (PortableIdentifiers.ReservedBindingGlobals.Contains(ns.Global))"
GLOBAL_RESERVED_OFF = "if (ns.Global.Length < 0 && PortableIdentifiers.ReservedBindingGlobals.Contains(ns.Global))"
DUPLICATE = "if (!bindings.TryAdd(ns.Global, ns))"
DUPLICATE_OFF = "if (ns.Global.Length < 0 || bindings.TryAdd(ns.Global, ns) is false && ns.Global.Length < 0)"
CLASS_RESERVED = "if (PortableIdentifiers.ReservedBindingGlobals.Contains(descriptor.Name))"
CLASS_RESERVED_OFF = "if (descriptor.Name.Length < 0 && PortableIdentifiers.ReservedBindingGlobals.Contains(descriptor.Name))"
MEMBER = "if (member.Length == 0"
MEMBER_OFF = "if (member.Length < 0"

MUTATIONS = [
    ("M133", GLOBAL_RESERVED, GLOBAL_RESERVED_OFF, {"T2562"}),
    ("M134", DUPLICATE, DUPLICATE_OFF, {"T2563"}),
    ("M135", CLASS_RESERVED, CLASS_RESERVED_OFF, {"T2564"}),
    ("M136", MEMBER, MEMBER_OFF, {"T2565"}),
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


def read() -> tuple[str, str]:
    with SOURCE.open("r", encoding="utf-8", newline="") as handle:
        text = handle.read()
    return text, "\r\n" if "\r\n" in text else "\n"


def write(text: str, newline: str) -> None:
    with SOURCE.open("w", encoding="utf-8", newline="") as handle:
        handle.write(text.replace("\r\n", "\n").replace("\n", newline))


def main() -> int:
    original, newline = read()
    for label, anchor, replacement, _ in MUTATIONS:
        if original.count(anchor) != 1 or anchor == replacement:
            print(f"ANCHOR {label}: hits={original.count(anchor)} noop={anchor == replacement}")
            return 2

    rows = []
    try:
        for label, anchor, replacement, expected in MUTATIONS:
            write(original.replace(anchor, replacement, 1), newline)
            try:
                code, out = build()
                if code != 0:
                    rows.append((label, expected, set(), "BUILD-FAIL"))
                    print(f"{label} BUILD-FAIL\n{out[-1000:]}")
                    continue
                run_code, output = run()
                (LOGDIR / f"mut755_{label}.log").write_text(output, encoding="utf-8")
                actual = reds(output)
                rows.append((label, expected, actual, "TIMEOUT" if run_code == -1 else "RED" if actual else "GREEN"))
                print(f"{label} actual={sorted(actual)} expected={sorted(expected)}")
            finally:
                write(original, newline)
    finally:
        write(original, newline)

    restore_code, restore_out = build()
    restore_run, restore_output = run() if restore_code == 0 else (1, "")
    baseline_ok = (
        restore_code == 0
        and restore_run == 0
        and not reds(restore_output)
        and re.search(r"Total:\s*29\b", restore_output) is not None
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
