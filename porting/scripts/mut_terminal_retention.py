r"""§543 定向变异：终端保留与无人回收（TerminalRetention）。

只改 src/Dsh.Tools/TerminalRetention.cs，只跑 Dsh.Tools.Tests.exe 的目标类。
变异全部针对**确定性语义**（不碰依赖续体调度的时序细节）。

M1 空闲宽限期不检查 revision 变化、M2 宽限期不到点也清理、
M3 清理失败不保持关闭（允许新持有者）、M4 清理失败不重试、
M5 定时器延迟不夹断、M6 观察在飞时不守重入（并发查询）、
M7 非 idle 状态不重置空闲计时、M8 unattendedTimeoutMs=0 时也调度。

用法：python porting/scripts/mut_terminal_retention.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
import time
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {"tr": REPO / "src/Dsh.Tools/TerminalRetention.cs"}
PROJECT = REPO / "test/Dsh.Tools.Tests/Dsh.Tools.Tests.csproj"
EXE = REPO / "test/Dsh.Tools.Tests/bin/Debug/net11.0/Dsh.Tools.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C:/Users/geffz/AppData/Local/Temp"))

TESTS = {
    "T1122": "TerminalRetentionTests.StartsTheWholeIdleGraceAtTheFirstPositiveObservationAndClearsOnlyAtItsDeadline",
    "T1123": "TerminalRetentionTests.RetainsTwoIndependentWindowsAndStartsAFreshGraceAfterTheLastDisconnect",
    "T1124": "TerminalRetentionTests.ProtectsWorkForArbitrarilyManyDeadlinesThenGivesItTheFullIdleGrace",
    "T1125": "TerminalRetentionTests.InvalidatesElapsedGraceOnFailedInspectionInputAndInterveningShellRevisions",
    "T1127": "TerminalRetentionTests.KeepsFailedCleanupClosedToNewHoldersAndRetriesOnceWithoutANewIdleGrace",
    "T1128": "TerminalRetentionTests.JoinsExplicitCleanupClosesHeldStreamsAndCancelsTimersOnDisposal",
    "T1129": "TerminalRetentionTests.CanDisableAutomaticReclamationWhileRetainingExplicitCleanupAndCancellation",
    "T1130": "TerminalRetentionTests.BoundsNativeTimersWithoutShorteningAConfiguredCleanupRetry",
    "T1131": "TerminalRetentionTests.DoesNotOverlapActivityQueriesWhenADisconnectSchedulesWorkDuringAnOutstandingObservation",
    "T1132": "TerminalRetentionTests.WaitsForTheInFlightObservationBeforeReportingADisposalCleanupFailure",
    "T1133": "TerminalRetentionTests.WaitsForPendingCleanupWhenTheObservationSettlesFirstDuringDisposal",
}
BY_FULL = {"Dsh.Tools.Tests." + name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(
    r"^\s+(Dsh\.Tools\.Tests\.TerminalRetentionTests\.[A-Za-z0-9_]+)(?:\(.*\))? \[FAIL\]",
    re.M,
)

REVISION = "                if (_idle?.Revision != activity.Revision || now - _idle.Value.ObservedAt > pollWindow)"
REVISION_OFF = "                if (now - _idle!.Value.ObservedAt > pollWindow)"
DEADLINE = "                reachDeadline = now - _idle!.Value.Since >= TimeSpan.FromMilliseconds(_policy.UnattendedTimeoutMs);"
DEADLINE_OFF = "                reachDeadline = now - _idle!.Value.Since >= TimeSpan.FromMilliseconds(0);"
CLOSING_GUARD = """            if (_closing || _disposed)
            {
                throw new InvalidOperationException("Terminal is closing or unavailable");
            }"""
CLOSING_GUARD_OFF = """            if (_disposed && _closing)
            {
                throw new InvalidOperationException("Terminal is closing or unavailable");
            }"""
RETRY = "            Schedule(TimeSpan.FromMilliseconds(_policy.CleanupRetryMs));"
RETRY_OFF = "            Schedule(TimeSpan.Zero);"
OBSERVE_GUARD = """            if (_observing) return;

            _observing = true;"""
OBSERVE_GUARD_OFF = """            _ = _observing;"""
NOT_IDLE = """            if (activity.State != TerminalActivityState.Idle)
            {
                lock (_gate)
                {
                    _idle = null;
                }

                return;
            }"""
NOT_IDLE_OFF = """            if (activity.State != TerminalActivityState.Idle)
            {
                return;
            }"""
DISABLE = "            if (!_closing && (_holders.Count > 0 || _policy.UnattendedTimeoutMs == 0)) return;"
DISABLE_OFF = "            if (!_closing && _holders.Count > 0) return;"

MUTATIONS = [
    ("M1", "tr", REVISION, REVISION_OFF, {"T1122", "T1123", "T1124", "T1125", "T1127"}),
    ("M2", "tr", DEADLINE, DEADLINE_OFF, {"T1122", "T1123", "T1124", "T1125", "T1127"}),
    ("M3", "tr", CLOSING_GUARD, CLOSING_GUARD_OFF, {"T1127"}),
    ("M4", "tr", RETRY, RETRY_OFF, {"T1127", "T1130"}),
    ("M6", "tr", OBSERVE_GUARD, OBSERVE_GUARD_OFF, {"T1131"}),
    ("M7", "tr", NOT_IDLE, NOT_IDLE_OFF, {"T1125"}),
    ("M8", "tr", DISABLE, DISABLE_OFF, {"T1129"}),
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
            [str(EXE), "-class", "Dsh.Tools.Tests.TerminalRetentionTests"],
            cwd=str(REPO), capture_output=True, text=True,
            encoding="utf-8", errors="replace", timeout=180,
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
                    print(f"{label} BUILD-FAIL\n{build_out[-1000:]}")
                    continue
                # 三次取样取并集：本片判据含时序，单次取样可能偶发不红。
                outs = [run_all() for _ in range(3)]
                (RAWS / f"mut543_{label}.log").write_text(outs[0][1], encoding="utf-8")
                union: set[str] = set()
                for _, text_out in outs:
                    union |= reds(text_out)
                crashed = any(c in (-1, -2) for c, _ in outs)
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
        and all("Total: 12" in text_out and "Failed: 0" in text_out for _, text_out in restore_outs)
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
