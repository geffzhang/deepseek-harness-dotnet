r"""§564 定向变异：逻辑流表的关联与生命周期。

只改 src/Dsh.Rpc.Contract/RemoteStreamTable.cs，只跑 Dsh.Rpc.Tests.exe。

M1 重复 open 不抛、M2 迟到帧当错误、M3 半关闭后仍能投递、M4 取消不唤醒待读、
M5 关闭不拍快照（边遍历边删）、M6 完成信号不落地、M7 未读先投递的项被丢弃。

用法：python porting/scripts/mut_remote_stream_table.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
import time
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {"t": REPO / "src/Dsh.Rpc.Contract/RemoteStreamTable.cs"}
PROJECT = REPO / "test/Dsh.Rpc.Tests/Dsh.Rpc.Tests.csproj"
EXE = REPO / "test/Dsh.Rpc.Tests/bin/Debug/net11.0/Dsh.Rpc.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C:/Users/geffz/AppData/Local/Temp"))

FAIL_RE = re.compile(
    r"^\s+(Dsh\.Rpc\.Tests\.RemoteStreamTableTests\.[A-Za-z0-9_]+)(?:\(.*\))? \[FAIL\]",
    re.M,
)
TAGS = {
    "OpensDistinctStreamsConcurrently": "T1237",
    "RejectsADuplicateStreamId": "T1238",
    "DeliversAnUplinkItemToAWaitingReader": "T1239",
    "ParksAnItemDeliveredBeforeTheReaderAsks": "T1240",
    "DropsALateItemForAnUnknownStream": "T1241",
    "DropsALateItemAfterTheStreamRetired": "T1242",
    "EndsTheUplinkWithoutCancellingTheStream": "T1243",
    "FailsAPendingReadWhenTheStreamIsCancelled": "T1244",
    "FailsEveryLiveStreamWhenTheTableCloses": "T1245",
    "RejectsOpeningOnAClosedTable": "T1246",
    "CompletesTheStreamSignalWhenTheHandleRetires": "T1247",
}

DUP = """            if (_entries.ContainsKey(streamId))
            {
                throw new DuplicateStreamException(streamId);
            }"""
DUP_OFF = """            if (_entries.ContainsKey(streamId))
            {
                // 变异：不抛，覆盖旧条目。
                _entries.Remove(streamId);
            }"""

LATE = "        return entry?.Push(valueJson) ?? false;"
LATE_OFF = """        if (entry is null) throw new RemoteStreamCancelledException(streamId);
        return entry.Push(valueJson);"""

ENDED = """                if (_failure is not null || _uplinkEnded || _retired) return false;
                _uplinkEnded = true;"""
ENDED_OFF = """                if (_failure is not null || _retired) return false;
                _uplinkEnded = true;"""

CANCEL_WAKE = """                _failure = failure;
                _pendingRead?.TrySetException(failure);
                _pendingRead = null;
                _completion.TrySetResult();"""
CANCEL_WAKE_OFF = """                _failure = failure;
                _completion.TrySetResult();"""

SNAPSHOT = """            snapshot = [.. _entries.Values];
            _entries.Clear();"""
SNAPSHOT_OFF = """            snapshot = [.. _entries.Values];"""

COMPLETION = """                _retired = true;
                _pendingRead?.TrySetException(new RemoteStreamUplinkEndedException(StreamId));
                _pendingRead = null;
                _completion.TrySetResult();"""
COMPLETION_OFF = """                _retired = true;
                _pendingRead?.TrySetException(new RemoteStreamUplinkEndedException(StreamId));
                _pendingRead = null;"""

PARK = """                // 没有等待者时排进队列——这正是"open 之后立刻到的 item"的落点。
                _uplink.Enqueue(valueJson);
                return true;"""
PARK_OFF = """                // 变异：没有等待者就丢弃。
                _ = valueJson;
                return true;"""

MUTATIONS = [
    ("M1", "t", DUP, DUP_OFF, {"T1238"}),
    ("M2", "t", LATE, LATE_OFF, {"T1241", "T1242"}),
    ("M3", "t", ENDED, ENDED_OFF, {"T1243"}),
    ("M4", "t", CANCEL_WAKE, CANCEL_WAKE_OFF, {"T1244", "T1245"}),
    ("M5", "t", SNAPSHOT, SNAPSHOT_OFF, {"T1245"}),
    ("M6", "t", COMPLETION, COMPLETION_OFF, {"T1247"}),
    ("M7", "t", PARK, PARK_OFF, {"T1240"}),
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
            [str(EXE)], cwd=str(REPO), capture_output=True, text=True,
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
        if short in TAGS:
            tags.add(TAGS[short])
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
                    print(f"{label} BUILD-FAIL\n{build_out[-700:]}")
                    continue
                outs = [run_all() for _ in range(2)]
                (RAWS / f"mut564_{label}.log").write_text(outs[0][1], encoding="utf-8")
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
    restore_outs = [run_all() for _ in range(2)] if restore_code == 0 else [(1, "")]
    baseline_ok = (
        restore_code == 0
        and all(code == 0 for code, _ in restore_outs)
        and all("Total: 11" in text_out and "Failed: 0" in text_out for _, text_out in restore_outs)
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
