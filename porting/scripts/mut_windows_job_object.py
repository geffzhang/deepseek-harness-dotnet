r"""§502 定向变异：Windows Job 对象的三条真绑定（WindowsJobObject）。

只改 src/Dsh.Tools/WindowsJobObject.cs，只跑 Dsh.Tools.Tests.exe 的目标类。

M1 无效句柄当成建成、M2 设限额失败不关句柄、M3 close 失败被吞、M4 限额标志写错、
M5 信息类号写错、M6 传入的长度写错、M7 错误码先关句柄再读（被覆写）、M8 布局守卫不抛。

用法：python porting/scripts/mut_windows_job_object.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
import time
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {"wjo": REPO / "src/Dsh.Tools/WindowsJobObject.cs"}
PROJECT = REPO / "test/Dsh.Tools.Tests/Dsh.Tools.Tests.csproj"
EXE = REPO / "test/Dsh.Tools.Tests/bin/Debug/net11.0/Dsh.Tools.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C:/Users/geffz/AppData/Local/Temp"))

TESTS = {
    "T804": "WindowsJobObjectTests.TheExtendedLimitRecordIsExactlyOneHundredAndFortyFourBytes",
    "T805": "WindowsJobObjectTests.TheLayoutGuardAcceptsTheContractSizeAndRejectsAnythingElse",
    "T806": "WindowsJobObjectTests.AProbeCreatesAnUnnamedJobSetsKillOnCloseAndClosesIt",
    "T807": "WindowsJobObjectTests.ARealProbeSucceedsOnWindows",
    "T808": "WindowsJobObjectTests.ACreateFailureReportsCreateJobObjectWAndDoesNotSetOrClose",
    "T809": "WindowsJobObjectTests.ASetInformationFailureClosesTheJobBeforeThrowing",
    "T810": "WindowsJobObjectTests.ACloseFailureIsReportedRatherThanSwallowed",
    "T811": "WindowsJobObjectTests.AnInvalidHandleIsTreatedAsACreateFailure",
}
BY_FULL = {"Dsh.Tools.Tests." + name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(
    r"^\s+(Dsh\.Tools\.Tests\.WindowsJobObjectTests\.[A-Za-z0-9_]+)(?:\(.*\))? \[FAIL\]",
    re.M,
)

# ── M1 无效句柄当成建成 ────────────────────────────────────────────────
INVALID_GATE = """        if (WindowsNativeHandle.IsInvalid(job))"""
INVALID_GATE_OFF = """        if (job == nint.MaxValue)"""

# ── M2 设限额失败不关句柄 ──────────────────────────────────────────────
CLOSE_ON_FAIL = """            var error = api.LastError();
            _ = api.CloseHandle(job);
            throw new WindowsJobObjectException("""
CLOSE_ON_FAIL_OFF = """            var error = api.LastError();
            throw new WindowsJobObjectException("""

# ── M3 close 失败被吞 ──────────────────────────────────────────────────
CLOSE_REPORT = """        if (!api.CloseHandle(job))
        {
            throw new WindowsJobObjectException(
                $"CloseHandle failed while releasing the capability probe Job: {api.LastError()}",
                "CloseHandle",
                api.LastError());
        }"""
CLOSE_REPORT_OFF = """        _ = api.CloseHandle(job);"""

# ── M4 限额标志写错 ────────────────────────────────────────────────────
KILL_FLAG = "            BasicLimitInformation = { LimitFlags = KillOnJobClose },"
KILL_FLAG_OFF = "            BasicLimitInformation = { LimitFlags = 0 },"

# ── M5 信息类号写错 ────────────────────────────────────────────────────
INFO_CLASS = "        if (!api.SetInformationJobObject(job, ExtendedLimitInformationClass, ref information, ExtendedLimitSize))"
INFO_CLASS_OFF = "        if (!api.SetInformationJobObject(job, 1, ref information, ExtendedLimitSize))"

# ── M6 长度写错 ────────────────────────────────────────────────────────
LENGTH = "        if (!api.SetInformationJobObject(job, ExtendedLimitInformationClass, ref information, ExtendedLimitSize))"
LENGTH_OFF = "        if (!api.SetInformationJobObject(job, ExtendedLimitInformationClass, ref information, 160))"

# ── M7 先关句柄再读错误码 ──────────────────────────────────────────────
ERROR_ORDER = """            var error = api.LastError();
            _ = api.CloseHandle(job);"""
ERROR_ORDER_OFF = """            _ = api.CloseHandle(job);
            var error = api.LastError();"""

# ── M8 布局守卫不抛 ────────────────────────────────────────────────────
LAYOUT_GUARD = """        if (actualSize != ExtendedLimitSize)
        {
            throw new PlatformNotSupportedException(
                $"JOBOBJECT_EXTENDED_LIMIT_INFORMATION layout mismatch: the runtime computed {actualSize}, the Windows headers say {ExtendedLimitSize}");
        }"""
LAYOUT_GUARD_OFF = """        _ = actualSize;"""

MUTATIONS = [
    ("M1", "wjo", INVALID_GATE, INVALID_GATE_OFF, {"T808", "T811"}),
    ("M2", "wjo", CLOSE_ON_FAIL, CLOSE_ON_FAIL_OFF, {"T809"}),
    ("M3", "wjo", CLOSE_REPORT, CLOSE_REPORT_OFF, {"T810"}),
    ("M4", "wjo", KILL_FLAG, KILL_FLAG_OFF, {"T806"}),
    ("M5", "wjo", INFO_CLASS, INFO_CLASS_OFF, {"T806", "T807"}),
    ("M6", "wjo", LENGTH, LENGTH_OFF, {"T806", "T807"}),
    ("M7", "wjo", ERROR_ORDER, ERROR_ORDER_OFF, {"T809"}),
    ("M8", "wjo", LAYOUT_GUARD, LAYOUT_GUARD_OFF, {"T805"}),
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
            [str(EXE), "-class", "Dsh.Tools.Tests.WindowsJobObjectTests"],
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
                (RAWS / f"mut502_{label}.log").write_text(outs[0][1], encoding="utf-8")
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
        and all("Total: 9" in out for _, out in restore_outs)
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
