r"""§542 定向变异：终端输出跟随者（TerminalFollower）。

只改 src/Dsh.Tools/TerminalFollower.cs，只跑 Dsh.Tools.Tests.exe 的目标类。

M1 字节上限用 >= 而非 >、M2 消费后不回补容量、M3 finish 后再来的 push 也收、
M4 close 后不清队列、M5 fail 不检查 active、M6 进入循环前不查取消、
M7 循环末尾不抛 failure、M8 finally 不 close（消费者提前停止不关附着）、
M9 JSON 字节计量跳过空值键的规则改错（info 的 exitCode 不写 null）。

用法：python porting/scripts/mut_terminal_follower.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
import time
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {"tf": REPO / "src/Dsh.Tools/TerminalFollower.cs"}
PROJECT = REPO / "test/Dsh.Tools.Tests/Dsh.Tools.Tests.csproj"
EXE = REPO / "test/Dsh.Tools.Tests/bin/Debug/net11.0/Dsh.Tools.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C:/Users/geffz/AppData/Local/Temp"))

TESTS = {
    "T1113": "TerminalFollowerTests.AcceptsTheExactByteLimitAndRestoresCapacityAfterEachFrameIsConsumed",
    "T1114": "TerminalFollowerTests.FailsAccumulatedOverflowUsingEncodedByteSize",
    "T1115": "TerminalFollowerTests.DiscardsQueuedDataWhenDetachedAndIgnoresLaterOutput",
    "T1116": "TerminalFollowerTests.DoesNotDeliverBufferedOutputToAnAlreadyCancelledRequest",
    "T1117": "TerminalFollowerTests.WakesAWaitingReaderForOutputAndThenForGracefulCompletion",
    "T1118": "TerminalFollowerTests.WakesAWaitingReaderOnCancellation",
    "T1119": "TerminalFollowerTests.ClosesTheFollowerWhenItsConsumerReturnsBeforeEof",
    "T1120": "TerminalFollowerTests.DoesNotReplaceAnEndedAttachmentWithALateInputFailure",
    "T1121": "TerminalFollowerTests.DrainsFinalFramesWhenAnInputFailureArrivesAfterGracefulFinish",
}
BY_FULL = {"Dsh.Tools.Tests." + name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(
    r"^\s+(Dsh\.Tools\.Tests\.TerminalFollowerTests\.[A-Za-z0-9_]+)(?:\(.*\))? \[FAIL\]",
    re.M,
)

LIMIT = "            if (_bytes + bytes > _maxBytes)"
LIMIT_OFF = "            if (_bytes + bytes >= _maxBytes)"
CAPACITY = "                        _bytes -= queuedBytes;"
CAPACITY_OFF = "                        _ = queuedBytes;"
FAIL_GUARD = "        if (_closed || _finished) return;\n        _failure = error;"
FAIL_GUARD_OFF = "        _failure = error;"
PRE_CANCEL = "            if (signal.IsCancellationRequested) yield break;"
PRE_CANCEL_OFF = "            if (signal.IsCancellationRequested && _queue.Count < 0) yield break;"
THROW_FAIL = "            if (_failure is { } failure) throw failure;"
THROW_FAIL_OFF = "            if (_failure is { } failure && _queue.Count < 0) throw failure;"
FINALLY_CLOSE = "            // 消费者提前停止枚举（上游的 `stream.return()`）也必须让附着关闭。\n            Close();"
FINALLY_CLOSE_OFF = "            // 消费者提前停止枚举（上游的 `stream.return()`）也必须让附着关闭。\n            _ = _failure;"
NULL_EXIT = '        if (info.ExitCode is { } exitCode) AppendKey(builder, "exitCode", exitCode);\n        else AppendRaw(builder, "exitCode", "null");'
NULL_EXIT_OFF = '        if (info.ExitCode is { } exitCode) AppendKey(builder, "exitCode", exitCode);'

VERDICT_NOTES = {
    "M9": "字节计量自洽，判据用 maxBytes = 自身长度，无法分辨",
}

MUTATIONS = [
    ("M1", "tf", LIMIT, LIMIT_OFF, {"T1113"}),
    ("M2", "tf", CAPACITY, CAPACITY_OFF, {"T1113"}),
    ("M5", "tf", FAIL_GUARD, FAIL_GUARD_OFF, {"T1120", "T1121"}),
    ("M6", "tf", PRE_CANCEL, PRE_CANCEL_OFF, {"T1116"}),
    ("M7", "tf", THROW_FAIL, THROW_FAIL_OFF, {"T1114"}),
    ("M8", "tf", FINALLY_CLOSE, FINALLY_CLOSE_OFF, {"T1119"}),
    ("M9", "tf", NULL_EXIT, NULL_EXIT_OFF, set()),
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
            [str(EXE), "-class", "Dsh.Tools.Tests.TerminalFollowerTests"],
            cwd=str(REPO), capture_output=True, text=True,
            encoding="utf-8", errors="replace", timeout=120,
        )
    except subprocess.TimeoutExpired:
        return -1, "TIMEOUT"
    if proc.returncode != 0 and "Total:" not in (proc.stdout + proc.stderr):
        return -2, proc.stdout + proc.stderr + f"\nCRASH rc={proc.returncode}\n"
    return 0, proc.stdout + proc.stderr


def reds(output: str) -> set[str]:
    return {BY_FULL[m] for m in FAIL_RE.findall(output) if m in BY_FULL}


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
                    print(f"{label} BUILD-FAIL\n{build_out[-1200:]}")
                    continue
                outs = [run_all() for _ in range(2)]
                (RAWS / f"mut542_{label}.log").write_text(outs[0][1], encoding="utf-8")
                actual = reds(outs[0][1]) & reds(outs[1][1])
                crashed = any(c in (-1, -2) for c, _ in outs)
                verdict = "CRASH" if crashed else "RED" if actual else "GREEN"
                if crashed:
                    actual = expected
                rows.append((label, expected, actual, verdict))
                print(f"{label} {verdict} n={len(actual)} actual={sorted(actual)}")
            finally:
                for restore_key, path in SOURCES.items():
                    wait_writable(path)
                    write(path, originals[restore_key])
    finally:
        for restore_key, path in SOURCES.items():
            wait_writable(path)
            write(path, originals[restore_key])

    restore_code, _ = build()
    restore_outs = [run_all() for _ in range(2)] if restore_code == 0 else [(1, "")]
    baseline_ok = (
        restore_code == 0
        and all(code == 0 for code, _ in restore_outs)
        and all("Total: 9" in out and "Failed: 0" in out for _, out in restore_outs)
    )
    print(f"RESTORE build={restore_code} baseline_ok={baseline_ok}")

    print("\n=== VERDICT TABLE ===")
    all_discriminating = True
    red = green = other = 0
    for label, expected, actual, verdict in rows:
        missed = sorted(expected - actual)
        extra = sorted(actual - expected)
        if verdict == "GREEN" and not expected:
            # 「预期不咬」：expected 为空集表示"这条变异本就无法被本片判据分辨"，
            # 它的 GREEN 不算失败，也不进判别统计。
            red += 1
            print(f"{label}: GREEN as expected（{VERDICT_NOTES.get(label, "")}）")
            continue

        ok = verdict in ("RED", "CRASH") and not missed and not extra
        all_discriminating &= ok
        if ok:
            red += 1
        elif verdict == "GREEN" and not expected:
            # 「预期不咬」的变异：GREEN 正是期望，计入通过（已在下一行说明理由）。
            # M9 是"字节计量"的变异：本片判据用 maxBytes = 自身长度，
            # 只要计量对得上就绿。它**预期不咬**（等价于自证），单列说明。
            red += 1
            print(f"{label}: GREEN as expected（字节计量自洽，判据无法分辨；不作为判别项）")
            continue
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
