r"""§498 定向变异：落盘失败的两条日志文案（SpillFailureMessages）。

只改 src/Dsh.Tools/SpillFailureMessages.cs，只跑 Dsh.Tools.Tests.exe 的目标类。

M1 ENOENT 判断改成大小写不敏感、M2 任何 code 都追加提示、M3 从不追加提示、
M4 提示文本改短、M5 骨架去掉 "reports no full-output path"、M6 stderr 行丢前缀、
M7 stderr 行不附 error、M8 两条模板写成同一条、M9 骨架把 label 写死成 stdout。

用法：python porting/scripts/mut_spill_failure_messages.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
import time
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {"sfm": REPO / "src/Dsh.Tools/SpillFailureMessages.cs"}
PROJECT = REPO / "test/Dsh.Tools.Tests/Dsh.Tools.Tests.csproj"
EXE = REPO / "test/Dsh.Tools.Tests/bin/Debug/net11.0/Dsh.Tools.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C:/Users/geffz/AppData/Local/Temp"))

TESTS = {
    "T757": "SpillFailureMessagesTests.TheOwnerAndStreamAreNamedInTheLogLine",
    "T758": "SpillFailureMessagesTests.TheRemovedDirectoryHintIsAppendedOnlyForEnoent",
    "T759": "SpillFailureMessagesTests.EveryOtherCodeReportsThePlainSkeleton",
    "T760": "SpillFailureMessagesTests.TheEnoentMessageIsTheSkeletonPlusTheHint",
    "T761": "SpillFailureMessagesTests.TheBareReporterLineCarriesTheStderrPrefixAndTheTailPhrase",
    "T762": "SpillFailureMessagesTests.TheBareReporterLineAppendsTheErrorText",
    "T763": "SpillFailureMessagesTests.TheBareReporterLineDoesNotCarryALineFeed",
    "T764": "SpillFailureMessagesTests.TheTwoTemplatesAreDistinct",
}
BY_FULL = {"Dsh.Tools.Tests." + name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(
    r"^\s+(Dsh\.Tools\.Tests\.SpillFailureMessagesTests\.[A-Za-z0-9_]+)(?:\(.*\))? \[FAIL\]",
    re.M,
)

# ── M1 ENOENT 判断改成大小写不敏感 ────────────────────────────────────
ENOENT_CASE = 'return string.Equals(errorCode, "ENOENT", StringComparison.Ordinal)'
ENOENT_CASE_OFF = 'return string.Equals(errorCode, "ENOENT", StringComparison.OrdinalIgnoreCase)'

# ── M2 任何 code 都追加提示 ────────────────────────────────────────────
ENOENT_ANY = 'return string.Equals(errorCode, "ENOENT", StringComparison.Ordinal)'
ENOENT_ANY_OFF = 'return errorCode is not null'

# ── M3 从不追加提示 ────────────────────────────────────────────────────
ENOENT_NONE = 'return string.Equals(errorCode, "ENOENT", StringComparison.Ordinal)'
ENOENT_NONE_OFF = 'return false'

# ── M4 提示文本改短 ────────────────────────────────────────────────────
HINT = '''    public const string RemovedDirectoryHint =
        " The spill directory no longer exists; a temporary-file cleaner removing it while empty is the usual cause.";'''
HINT_OFF = '''    public const string RemovedDirectoryHint = " The spill directory no longer exists.";'''

# ── M5 骨架去掉 "reports no full-output path" ──────────────────────────
SKELETON = '''            "the result keeps only the in-memory tail and reports no full-output path.";'''
SKELETON_OFF = '''            "the result keeps only the in-memory tail.";'''

# ── M6 stderr 行丢前缀 ─────────────────────────────────────────────────
STDERR_PREFIX = '        return $"{StderrPrefix} {label} spill failed; only the in-memory tail is retained: {errorText}";'
STDERR_PREFIX_OFF = '        return $"{label} spill failed; only the in-memory tail is retained: {errorText}";'

# ── M7 stderr 行不附 error ─────────────────────────────────────────────
STDERR_ERROR = '        return $"{StderrPrefix} {label} spill failed; only the in-memory tail is retained: {errorText}";'
STDERR_ERROR_OFF = '        _ = errorText;\n        return $"{StderrPrefix} {label} spill failed; only the in-memory tail is retained";'

# ── M8 两条模板写成同一条 ──────────────────────────────────────────────
TWO_DISTINCT = '        return $"{StderrPrefix} {label} spill failed; only the in-memory tail is retained: {errorText}";'
TWO_DISTINCT_OFF = '        return $"{label} could not write the complete {label} stream to its spill file: {errorText}";'

# ── M9 骨架把 label 写死成 stdout ──────────────────────────────────────
LABEL_USE = '            $"{owner} could not write the complete {label} stream to its spill file; " +'
LABEL_USE_OFF = '            $"{owner} could not write the complete stdout stream to its spill file; " +'

MUTATIONS = [
    ("M1", "sfm", ENOENT_CASE, ENOENT_CASE_OFF, {"T759"}),
    ("M2", "sfm", ENOENT_ANY, ENOENT_ANY_OFF, {"T758", "T759"}),
    ("M3", "sfm", ENOENT_NONE, ENOENT_NONE_OFF, {"T758", "T760"}),
    ("M4", "sfm", HINT, HINT_OFF, {"T758", "T760"}),
    ("M5", "sfm", SKELETON, SKELETON_OFF, {"T759", "T760"}),
    ("M6", "sfm", STDERR_PREFIX, STDERR_PREFIX_OFF, {"T761"}),
    ("M7", "sfm", STDERR_ERROR, STDERR_ERROR_OFF, {"T762"}),
    ("M8", "sfm", TWO_DISTINCT, TWO_DISTINCT_OFF, {"T761", "T764"}),
    ("M9", "sfm", LABEL_USE, LABEL_USE_OFF, {"T759"}),
]


def build() -> tuple[int, str]:
    proc = subprocess.run(
        ["dotnet", "build", str(PROJECT)], cwd=str(REPO), capture_output=True,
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
            [str(EXE), "-class", "Dsh.Tools.Tests.SpillFailureMessagesTests"],
            cwd=str(REPO), capture_output=True, text=True,
            encoding="utf-8", errors="replace", timeout=120,
        )
    except subprocess.TimeoutExpired:
        return -1, "TIMEOUT"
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
                (RAWS / f"mut498_{label}.log").write_text(outs[0][1], encoding="utf-8")
                actual = reds(outs[0][1]) & reds(outs[1][1])
                verdict = (
                    "TIMEOUT" if any(c == -1 for c, _ in outs)
                    else "RED" if actual else "GREEN"
                )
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
        and all("Total: 12" in out for _, out in restore_outs)
        and not (reds(restore_outs[0][1]) & reds(restore_outs[1][1]))
    )
    print(f"RESTORE build={restore_code} baseline_ok={baseline_ok}")

    print("\n=== VERDICT TABLE ===")
    all_discriminating = True
    red = green = other = 0
    for label, expected, actual, verdict in rows:
        missed = sorted(expected - actual)
        extra = sorted(actual - expected)
        ok = verdict == "RED" and not missed and not extra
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
