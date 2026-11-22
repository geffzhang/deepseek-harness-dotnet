r"""§549 定向变异：终端准入规则与会话记账（TerminalAdmission / OwnedSessionLedger）。

只改 src/Dsh.Tools/TerminalAdmission.cs，只跑 Dsh.Tools.Tests.exe 的目标类。

M1 身份不限长度、M2 身份允许任意字符、M3 列下限降到 1、M4 行下限降到 0、
M5 标题长度按 trim 后算、M6 标题不去空白、M7 上限只数已提交、
M8 关闭时把 closedIds 一起移除、M9 路由把 pending 当 Fresh、M10 Abandon 不交还名额。

用法：python porting/scripts/mut_terminal_admission.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
import time
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {"ta": REPO / "src/Dsh.Tools/TerminalAdmission.cs"}
PROJECT = REPO / "test/Dsh.Tools.Tests/Dsh.Tools.Tests.csproj"
EXE = REPO / "test/Dsh.Tools.Tests/bin/Debug/net11.0/Dsh.Tools.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C:/Users/geffz/AppData/Local/Temp"))

FAIL_RE = re.compile(
    r"^\s+(Dsh\.Tools\.Tests\.TerminalAdmissionTests\.[A-Za-z0-9_]+)(?:\(.*\))? \[FAIL\]",
    re.M,
)
METHOD_TAG = {
    "AcceptsWellFormedIdentities": "T1159",
    "RejectsMalformedIdentities": "T1160",
    "RejectsIdentitiesLongerThanTheUpstreamLimit": "T1161",
    "AcceptsDimensionsInsideTheConfiguredLimits": "T1162",
    "RejectsDimensionsOutsideTheConfiguredLimits": "T1163",
    "TrimsTheTitleButMeasuresItsLengthBeforeTrimming": "T1164",
    "CountsPendingReservationsTowardTheSessionLimit": "T1165",
    "CountsFailedAllocationsTowardTheSessionLimitUntilTheirCleanupSucceeds": "T1166",
    "KeepsClosedIdentitiesExcludedAfterTheirTerminalIsRemoved": "T1167",
    "RoutesRepeatedAndConcurrentCreationWithoutReallocating": "T1168",
    "AbandonsAReservationWithoutOccupyingASeat": "T1169",
}

IDENTITY_LENGTH = "if (id is null || id.Length is < 1 or > MaxIdentityLength) return false;"
IDENTITY_LENGTH_OFF = "if (id is null || id.Length < 1) return false;"
IDENTITY_CHARS = """            var allowed = character is >= 'a' and <= 'z'
                or >= 'A' and <= 'Z'
                or >= '0' and <= '9'
                or '_' or '-';
            if (!allowed) return false;"""
IDENTITY_CHARS_OFF = """            _ = character;"""
DIM_COLS = "if (cols < 2 ||"
DIM_COLS_OFF = "if (cols < 1 ||"
DIM_ROWS = " || rows < 1 ||"
DIM_ROWS_OFF = " || rows < 0 ||"
TITLE_LENGTH = "if (title is null || title.Trim().Length == 0 || title.Length > MaxTitleLength)"
TITLE_LENGTH_OFF = "if (title is null || title.Trim().Length == 0 || title.Trim().Length > MaxTitleLength)"
TITLE_TRIM = "        return title.Trim();"
TITLE_TRIM_OFF = "        return title;"
OCCUPIED = "    public int Occupied => _committed.Count + _pending.Count + _allocations.Count;"
OCCUPIED_OFF = "    public int Occupied => _committed.Count;"
RELEASE_CLOSED = """    public void Release(string id)
    {
        _pending.Remove(id);
        _allocations.Remove(id);
        _committed.Remove(id);
    }"""
RELEASE_CLOSED_OFF = """    public void Release(string id)
    {
        _pending.Remove(id);
        _allocations.Remove(id);
        _committed.Remove(id);
        _closedIds.Remove(id);
    }"""
ROUTE_PENDING = """        if (_pending.Contains(id)) return TerminalAdmissionRoute.AwaitPending;"""
ROUTE_PENDING_OFF = """        _ = _pending;"""
ABANDON = "    public void Abandon(string id) => _pending.Remove(id);"
ABANDON_OFF = "    public void Abandon(string id) => _ = id;"

MUTATIONS = [
    ("M1", "ta", IDENTITY_LENGTH, IDENTITY_LENGTH_OFF, {"T1161"}),
    ("M2", "ta", IDENTITY_CHARS, IDENTITY_CHARS_OFF, {"T1160"}),
    ("M3", "ta", DIM_COLS, DIM_COLS_OFF, {"T1163"}),
    ("M4", "ta", DIM_ROWS, DIM_ROWS_OFF, {"T1163"}),
    ("M5", "ta", TITLE_LENGTH, TITLE_LENGTH_OFF, {"T1164"}),
    ("M6", "ta", TITLE_TRIM, TITLE_TRIM_OFF, {"T1164"}),
    ("M7", "ta", OCCUPIED, OCCUPIED_OFF, {"T1165", "T1166", "T1169"}),
    ("M8", "ta", RELEASE_CLOSED, RELEASE_CLOSED_OFF, {"T1167"}),
    ("M9", "ta", ROUTE_PENDING, ROUTE_PENDING_OFF, {"T1168"}),
    ("M10", "ta", ABANDON, ABANDON_OFF, {"T1169"}),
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
            [str(EXE), "-class", "Dsh.Tools.Tests.TerminalAdmissionTests"],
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
                    print(f"{label} BUILD-FAIL\n{build_out[-800:]}")
                    continue
                outs = [run_all() for _ in range(2)]
                (RAWS / f"mut549_{label}.log").write_text(outs[0][1], encoding="utf-8")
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
        and all("Total: 24" in text_out and "Failed: 0" in text_out for _, text_out in restore_outs)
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
