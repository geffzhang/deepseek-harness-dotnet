"""§733 定向变异：有界上行窗口的顺序、容量、关闭与单消费者各有牙齿。

M78 end 后 item 静默 / M79 不判容量 / M80 关闭不清队 / M81 允许多消费者。

用法：python porting/scripts/mut_uplink_window.py
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCE = REPO / "src/Dsh.Rpc.Contract/RemoteUplinkWindow.cs"
PROJECT = REPO / "test/Dsh.Rpc.Tests/Dsh.Rpc.Tests.csproj"
EXE = REPO / "test/Dsh.Rpc.Tests/bin/Debug/net11.0/Dsh.Rpc.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

PREFIX = "Dsh.Rpc.Tests.RemoteUplinkWindowTests."
TESTS = {
    "T2468": PREFIX + "T2468ItemsQueuedBeforeTheReaderAreDrainedThenEnded",
    "T2469": PREFIX + "T2469AnItemAfterEndFailsTheStreamButNotTheConnection",
    "T2470": PREFIX + "T2470OverflowFailsWithItsOwnWireCode",
    "T2471": PREFIX + "T2471CloseDropsUnreadItemsAndEndsPendingReads",
    "T2472": PREFIX + "T2472CancellationWakesAPendingRead",
    "T2473": PREFIX + "T2473TheWindowAllowsExactlyOneConsumer",
    "T2474": PREFIX + "T2474OverheadIsChargedForTheEnvelopeNotTheValue",
}
BY_FULL = {name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(r"^\s+(Dsh\.Rpc\.Tests\.[A-Za-z0-9_.]+) \[FAIL\]", re.M)

AFTER_END = """            if (_ended)
            {
                Fail(new RemoteUplinkException(
                    _streamId,
                    RemoteUplinkFailure.Protocol,
                    "uplink item arrived after the uplink ended"));
                return;
            }
"""
AFTER_END_OFF = """            // 变异 M78：end 之后的 item 静默丢弃。
"""
CAPACITY = """                Fail(new RemoteUplinkException(
                    _streamId,
                    RemoteUplinkFailure.Overflow,
                    "buffered uplink frames exceed the window capacity"));"""
CAPACITY_OFF = """                Fail(new RemoteUplinkException(
                    _streamId,
                    RemoteUplinkFailure.Protocol,
                    "buffered uplink frames exceed the window capacity"));  // 变异 M79"""
CLOSE_CLEAR = """            _closed = true;
            _items.Clear();
            _bytes = 0;
            WakeAll();"""
CLOSE_CLEAR_OFF = """            _closed = true;
            WakeAll();  // 变异 M80：不清队"""
TAKEN = """            if (_taken)
            {
                throw new InvalidOperationException("uplink window already has a consumer");
            }

            _taken = true;"""
TAKEN_OFF = """            if (_taken)
            {
                throw new InvalidOperationException("uplink window has a different consumer");
            }

            _taken = true;"""

MUTATIONS: list[tuple[str, str, str, set[str]]] = [
    ("M78", AFTER_END, AFTER_END_OFF, {"T2469"}),
    ("M79", CAPACITY, CAPACITY_OFF, {"T2470"}),
    ("M80", CLOSE_CLEAR, CLOSE_CLEAR_OFF, {"T2471"}),
    ("M81", TAKEN, TAKEN_OFF, {"T2473"}),
]


def build() -> tuple[int, str]:
    proc = subprocess.run(
        ["dotnet", "build", str(PROJECT), "--nologo", "--no-incremental"],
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
    original, newline = read(SOURCE)
    problems = 0
    for label, anchor, replacement, _ in MUTATIONS:
        count = original.count(adapt(anchor, newline))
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
        for label, anchor, replacement, expected in MUTATIONS:
            write(SOURCE, original.replace(adapt(anchor, newline), adapt(replacement, newline), 1), newline)
            try:
                build_code, build_out = build()
                if build_code != 0:
                    rows.append((label, expected, set(), "BUILD-FAIL"))
                    print(f"{label} BUILD-FAIL\n{build_out[-1500:]}")
                    continue
                run_code, output = run_all()
                (RAWS / f"mut733_{label}.log").write_text(output, encoding="utf-8")
                actual = reds(output)
                verdict = "TIMEOUT" if run_code == -1 else "RED" if actual else "GREEN"
                rows.append((label, expected, actual, verdict))
                print(f"{label} {verdict} expected={sorted(expected)} actual={sorted(actual)}")
            finally:
                write(SOURCE, original, newline)
    finally:
        write(SOURCE, original, newline)

    restore_code, restore_out = build()
    restore_run, restore_output = run_all() if restore_code == 0 else (1, "")
    baseline_ok = (
        restore_code == 0
        and restore_run == 0
        and not reds(restore_output)
        and re.search(r"(?:Total:|总计:)\s*41\b", restore_output) is not None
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
