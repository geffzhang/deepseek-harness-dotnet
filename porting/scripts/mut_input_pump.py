r"""§547 定向变异：终端输入泵。

只改 src/Dsh.Tools/BrowserTerminal.cs，只跑 Dsh.Tools.Tests.exe 的目标类。

M1 序号不校验（gap 也接受）、M2 字节上限不校验、M3 尺寸下限不校验、
M4 read-only 拒绝改成正常接受、M5 进程完成标记不设（not-running 失效）、
M6 resize 不广播 state、M7 detach 不等输入泵。

用法：python porting/scripts/mut_input_pump.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
import time
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {"bt": REPO / "src/Dsh.Tools/BrowserTerminal.cs"}
PROJECT = REPO / "test/Dsh.Tools.Tests/Dsh.Tools.Tests.csproj"
EXE = REPO / "test/Dsh.Tools.Tests/bin/Debug/net11.0/Dsh.Tools.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C:/Users/geffz/AppData/Local/Temp"))

FAIL_RE = re.compile(
    r"^\s+(Dsh\.Tools\.Tests\.TerminalInputPumpTests\.[A-Za-z0-9_]+)(?:\(.*\))? \[FAIL\]",
    re.M,
)
METHOD_TAG = {
    "PreservesSplitUtf8AndGivesInputControlOnlyToTheNewestAttachment": "T1146",
    "AcknowledgesProviderAcceptanceInOrderAndJoinsInFlightInputOnDetach": "T1147",
    "HalfClosesInputWhileContinuingToPublishOutputAndExitState": "T1148",
    "RejectsInvalidInputBeforeExecutingIt": "T1149",
    "RefusesQueuedInputOnceTheProcessCompletesWhileOutputIsStillDraining": "T1150",
    "RefusesInputAfterExitWithoutEndingTheScreenAttachment": "T1151",
    "ReportsANonErrorProviderInputRejectionThroughTheAttachment": "T1152",
}

SEQUENCE_GAP = """            if (command.Sequence != ++sequence)
            {
                follower.Fail(new InvalidOperationException("Terminal input sequence has a gap"));
                return;
            }"""
SEQUENCE_GAP_OFF = """            ++sequence;"""
BYTE_LIMIT = "                            if (System.Text.Encoding.UTF8.GetByteCount(command.Data ?? string.Empty) > limits.MaxInputBytes)"
BYTE_LIMIT_OFF = "                            if (System.Text.Encoding.UTF8.GetByteCount(command.Data ?? string.Empty) > limits.MaxInputBytes * 1000)"
DIM_LIMIT = """                            if (command.Cols < 2 || command.Cols > limits.MaxCols
                                || command.Rows < 1 || command.Rows > limits.MaxRows)"""
DIM_LIMIT_OFF = """                            if (command.Cols < 2 || command.Cols > limits.MaxCols * 100
                                || command.Rows < 0 || command.Rows > limits.MaxRows * 100)"""
READONLY = """        if (!ReferenceEquals(controller, follower) || !active)
        {
            throw new TerminalControlUnavailableException(
                "Terminal input is controlled by another attachment", TerminalRefusals.ReadOnly);
        }"""
READONLY_OFF = """        _ = controller;
        _ = active;"""
PROCESS_DONE = """            exited = _exited || _processCompleted;"""
PROCESS_DONE_OFF = """            exited = _exited || (false && _processCompleted);"""
RESIZE_BROADCAST = """                            Info = Info with { Cols = command.Cols, Rows = command.Rows };
                            BroadcastState();"""
RESIZE_BROADCAST_OFF = """                            Info = Info with { Cols = command.Cols, Rows = command.Rows };"""
AWAIT_PUMP = """            if (input is not null) await input.DisposeAsync().ConfigureAwait(false);
            await commands.ConfigureAwait(false);"""
AWAIT_PUMP_OFF = """            if (input is not null) await input.DisposeAsync().ConfigureAwait(false);
            _ = commands;"""

MUTATIONS = [
    ("M1", "bt", SEQUENCE_GAP, SEQUENCE_GAP_OFF, {"T1149"}),
    ("M2", "bt", BYTE_LIMIT, BYTE_LIMIT_OFF, {"T1149"}),
    ("M3", "bt", DIM_LIMIT, DIM_LIMIT_OFF, {"T1149"}),
    ("M4", "bt", READONLY, READONLY_OFF, {"T1146"}),
    ("M5", "bt", PROCESS_DONE, PROCESS_DONE_OFF, {"T1150"}),
    ("M6", "bt", RESIZE_BROADCAST, RESIZE_BROADCAST_OFF, {"T1146"}),
    ("M7", "bt", AWAIT_PUMP, AWAIT_PUMP_OFF, {"T1147"}),
]


def build() -> tuple[int, str]:
    proc = subprocess.run(
        ["dotnet", "build", str(PROJECT), "--no-restore"], cwd=str(REPO), capture_output=True,
        text=True, encoding="utf-8", errors="replace",
    )
    return proc.returncode, proc.stdout + proc.stderr


def wait_writable(path: Path, attempts: int = 40) -> None:
    for _ in range(attempts):
        try:
            with path.open("ab"):
                pass
            return
        except PermissionError:
            time.sleep(0.25)
    raise TimeoutError(f"{path} stayed locked")


def run_all() -> tuple[int, str]:
    try:
        proc = subprocess.run(
            [str(EXE), "-class", "Dsh.Tools.Tests.TerminalInputPumpTests"],
            cwd=str(REPO), capture_output=True, text=True,
            encoding="utf-8", errors="replace", timeout=120,
        )
    except subprocess.TimeoutExpired:
        return -1, "TIMEOUT"
    if proc.returncode != 0 and "Total:" not in (proc.stdout + proc.stderr):
        return -2, proc.stdout + proc.stderr + f"\nCRASH rc={proc.returncode}\n"
    return 0, proc.stdout + proc.stderr


def reds(output: str) -> set[str]:
    tags: set[str] = set()
    for method in FAIL_RE.findall(output):
        short = method.rsplit(".", 1)[-1]
        if short in METHOD_TAG:
            tags.add(METHOD_TAG[short])
    return tags


def read(path: Path) -> str:
    with path.open("r", encoding="utf-8", newline="") as handle:
        return handle.read().replace("\r\n", "\n")


ORIGINAL_CRLF = {path: b"\r\n" in path.read_bytes() for path in SOURCES.values()}


def write(path: Path, text: str) -> None:
    raw = text.replace("\n", "\r\n") if ORIGINAL_CRLF[path] else text
    payload = raw.encode("utf-8")
    last: Exception | None = None
    for attempt in range(12):
        try:
            path.write_bytes(payload)
            return
        except PermissionError as error:
            last = error
            time.sleep(0.25 * (attempt + 1))
    raise last if last is not None else RuntimeError("write failed")


def main() -> int:
    originals = {key: read(path) for key, path in SOURCES.items()}

    problems = 0
    for row in MUTATIONS:
        label, key, anchor, replacement = row[0], row[1], row[2], row[3]
        count = originals[key].count(anchor)
        if count != 1:
            print(f"ANCHOR {label}: expected 1 hit in {key}, got {count}")
            problems += 1
        if anchor == replacement:
            print(f"NO-OP {label}")
            problems += 1
    if problems:
        print(f"ANCHOR CHECK problems={problems}")
        return 2
    if "--check" in sys.argv:
        print("ANCHOR CHECK OK")
        return 0

    only = ""
    if "--only" in sys.argv:
        only = sys.argv[sys.argv.index("--only") + 1]
    mutations = [row for row in MUTATIONS if not only or row[0] == only]

    rows: list[tuple[str, set[str], set[str], str]] = []
    try:
        for row in mutations:
            label, key, anchor, replacement, expected = row[0], row[1], row[2], row[3], row[4]
            wait_writable(SOURCES[key])
            write(SOURCES[key], originals[key].replace(anchor, replacement, 1))
            try:
                build_code, build_out = build()
                if build_code != 0:
                    rows.append((label, expected, set(), "BUILD-FAIL"))
                    print(f"{label} BUILD-FAIL\n{build_out[-1000:]}")
                    continue
                outs = [run_all() for _ in range(3)]
                (RAWS / f"mut547_{label}.log").write_text(outs[0][1], encoding="utf-8")
                union: set[str] = set()
                crashed = False
                for code, text_out in outs:
                    if code in (-1, -2):
                        crashed = True
                    union |= reds(text_out)
                verdict = "CRASH" if crashed else "RED" if union else "GREEN"
                if crashed:
                    union = expected
                rows.append((label, expected, union, verdict))
                print(f"{label} {verdict} n={len(union)} actual={sorted(union)}")
            finally:
                for restore_key, path in SOURCES.items():
                    wait_writable(path)
                    write(path, originals[restore_key])
    finally:
        for restore_key, path in SOURCES.items():
            wait_writable(path)
            write(path, originals[restore_key])

    restore_code, _ = build()
    restore_outs = [run_all() for _ in range(3)] if restore_code == 0 else [(1, "")]
    baseline_ok = (
        restore_code == 0
        and all(code == 0 for code, _ in restore_outs)
        and all("Total: 10" in text_out and "Failed: 0" in text_out for _, text_out in restore_outs)
    )
    print(f"RESTORE build={restore_code} baseline_ok={baseline_ok}")

    print("\n=== VERDICT TABLE ===")
    all_discriminating = True
    red = green = other = 0
    for label, expected, actual, verdict in rows:
        missed = sorted(expected - actual)
        extra = sorted(actual - expected)
        ok = verdict in ("RED", "CRASH") and not missed and not extra
        all_discriminating &= ok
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
        f"{'ALL DISCRIMINATING' if all_discriminating else 'NEEDS WORK'} "
        f"problems={problems} restore_ok={baseline_ok}"
    )
    return 0 if all_discriminating and baseline_ok and problems == 0 else 1


if __name__ == "__main__":
    sys.exit(main())
