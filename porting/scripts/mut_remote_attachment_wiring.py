"""§739 定向变异：附件接进一元与流出口的两条旁路各有牙齿。

M97 一元结果不做 codec 投影 / M98 流出口不交附件包。

用法：python porting/scripts/mut_remote_attachment_wiring.py
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path("E:/GitHub/deepseek-harness-dotnet")
EXECUTOR = REPO / "src/Dsh.Rpc.Host/RemoteInvocationExecutor.cs"
STREAM = REPO / "src/Dsh.Rpc.Host/RemoteStreamInvocation.cs"
PROJECT = REPO / "test/Dsh.Rpc.Host.Tests/Dsh.Rpc.Host.Tests.csproj"
EXE = REPO / "test/Dsh.Rpc.Host.Tests/bin/Debug/net11.0/Dsh.Rpc.Host.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

PREFIX = "Dsh.Rpc.Host.Tests.RemoteAttachmentWiringTests."
TESTS = {
    "T2508": PREFIX + "T2508UnaryExitProjectsBytesInsteadOfSerializingThem",
    "T2509": PREFIX + "T2509StreamExitHandsAttachmentsToTheSideChannel",
}
BY_FULL = {name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(r"^\s+(Dsh\.Rpc\.Host\.Tests\.[A-Za-z0-9_.]+) \[FAIL\]", re.M)

UNARY = "        return RemoteAttachmentCodec.Encode(value);"
UNARY_OFF = '        return new RemoteEncodedResult("{}", [], new RemoteAttachmentTable());  // 变异 M97'
SIDE = "                onAttachment(attachment);"
SIDE_OFF = "                _ = attachment;  // 变异 M98：不交附件包"

MUTATIONS: list[tuple[str, Path, str, str, set[str]]] = [
    ("M97", EXECUTOR, UNARY, UNARY_OFF, {"T2508"}),
    ("M98", STREAM, SIDE, SIDE_OFF, {"T2509"}),
]


def build() -> tuple[int, str]:
    proc = subprocess.run(
        ["dotnet", "build", str(PROJECT), "--nologo", "--no-restore", "--no-incremental"],
        cwd=str(REPO), capture_output=True, text=True,
        encoding="utf-8", errors="replace",
    )
    return proc.returncode, proc.stdout + proc.stderr


def run_all() -> tuple[int, str]:
    try:
        proc = subprocess.run(
            [str(EXE)], cwd=str(REPO), capture_output=True, text=True,
            encoding="utf-8", errors="replace", timeout=120,
        )
    except subprocess.TimeoutExpired:
        return -1, "TIMEOUT"
    return 0, proc.stdout + proc.stderr


def reds(output: str) -> set[str]:
    return {BY_FULL.get(full, full) for full in FAIL_RE.findall(output)}


def read(path: Path) -> tuple[str, str]:
    with path.open("r", encoding="utf-8", newline="") as handle:
        text = handle.read()
    return text, "\r\n" if "\r\n" in text else "\n"


def adapt(text: str, newline: str) -> str:
    return text.replace("\r\n", "\n").replace("\n", newline)


def write(path: Path, text: str, newline: str) -> None:
    with path.open("w", encoding="utf-8", newline="") as handle:
        handle.write(adapt(text, newline))


def main() -> int:
    originals = {path: read(path) for _, path, _, _, _ in MUTATIONS}
    problems = 0
    for label, path, anchor, replacement, _ in MUTATIONS:
        text, _ = originals[path]
        count = text.count(anchor)
        if count != 1:
            print(f"ANCHOR {label}: expected 1 hit, got {count}")
            problems += 1
        if anchor == replacement:
            print(f"NO-OP {label}")
            problems += 1
    if problems:
        print(f"ANCHOR CHECK problems={problems}")
        return 2

    rows: list[tuple[str, set[str], set[str], str]] = []
    try:
        for label, path, anchor, replacement, expected in MUTATIONS:
            original, newline = originals[path]
            write(path, original.replace(anchor, replacement, 1), newline)
            try:
                build_code, build_out = build()
                if build_code != 0:
                    rows.append((label, expected, set(), "BUILD-FAIL"))
                    print(f"{label} BUILD-FAIL\n{build_out[-1500:]}")
                    continue
                run_code, output = run_all()
                (RAWS / f"mut739_{label}.log").write_text(output, encoding="utf-8")
                actual = reds(output)
                verdict = "TIMEOUT" if run_code == -1 else "RED" if actual else "GREEN"
                rows.append((label, expected, actual, verdict))
                print(f"{label} {verdict} expected={sorted(expected)} actual={sorted(actual)}")
            finally:
                write(path, original, newline)
    finally:
        for path, (original, newline) in originals.items():
            write(path, original, newline)

    restore_code, restore_out = build()
    restore_run, restore_output = run_all() if restore_code == 0 else (1, "")
    baseline_ok = (
        restore_code == 0
        and restore_run == 0
        and not reds(restore_output)
        and re.search(r"(?:Total:|总计:)\s*86\b", restore_output) is not None
    )
    print(f"RESTORE build={restore_code} run={restore_run} baseline_ok={baseline_ok}")
    if not baseline_ok:
        print(restore_out[-1000:])
        print(restore_output[-1000:])

    print("\n=== VERDICT TABLE ===")
    all_ok = True
    red = green = other = 0
    for label, expected, actual, verdict in rows:
        missed = sorted(expected - actual)
        extra = sorted(actual - expected)
        ok = verdict == "RED" and not missed and not extra
        all_ok &= ok
        if ok:
            red += 1
        elif verdict == "GREEN":
            green += 1
        else:
            other += 1
        print(
            f"{label}: {verdict} expected={sorted(expected)} actual={sorted(actual)} "
            f"missed={missed} extra={extra} {'OK' if ok else 'NOT-DISCRIMINATING'}"
        )
    print(
        f"RED={red} GREEN={green} OTHER={other} "
        f"{'ALL DISCRIMINATING' if all_ok else 'NEEDS WORK'} "
        f"problems={problems} restore_ok={baseline_ok}"
    )
    return 0 if all_ok and baseline_ok and problems == 0 else 1


if __name__ == "__main__":
    sys.exit(main())
