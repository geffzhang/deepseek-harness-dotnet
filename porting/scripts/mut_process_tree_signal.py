r"""§497 定向变异：按平台语义给进程树发信号（ProcessTreeSignal）。

只改 src/Dsh.Tools/ProcessTreeSignal.cs，只跑 Dsh.Tools.Tests.exe 的目标类。

M1 平台判断写反、M2 POSIX 不取负、M3 组失败不兜底、M4 child 失败不吞、
M5 null pid 不早返回、M6 win32 也调组信号、M7 win32 调两次 taskkill、
M8 POSIX 先 child 后组、M9 组成功后仍调 child。

用法：python porting/scripts/mut_process_tree_signal.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
import time
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {"pts": REPO / "src/Dsh.Tools/ProcessTreeSignal.cs"}
PROJECT = REPO / "test/Dsh.Tools.Tests/Dsh.Tools.Tests.csproj"
EXE = REPO / "test/Dsh.Tools.Tests/bin/Debug/net11.0/Dsh.Tools.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C:/Users/geffz/AppData/Local/Temp"))

TESTS = {
    "T748": "ProcessTreeSignalTests.WindowsTerminatesTheTreeThroughTaskkill",
    "T749": "ProcessTreeSignalTests.WindowsNeverSignalsThePosixGroup",
    "T750": "ProcessTreeSignalTests.PosixSignalsTheWholeGroupWithANegativePid",
    "T751": "ProcessTreeSignalTests.TheNegativePidIsTheContractThatKillsDescendants",
    "T752": "ProcessTreeSignalTests.AFailedGroupSignalFallsBackToTheDirectChild",
    "T753": "ProcessTreeSignalTests.AChildFallbackThatAlsoThrowsIsContained",
    "T754": "ProcessTreeSignalTests.ASuccessfulGroupSignalNeverTouchesTheChildDirectly",
    "T755": "ProcessTreeSignalTests.AnUnpublishedPidDoesNothingOnEitherPlatform",
    "T756": "ProcessTreeSignalTests.WindowsDispatchesTaskkillOnceWithTheRootPid",
}
BY_FULL = {"Dsh.Tools.Tests." + name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(
    r"^\s+(Dsh\.Tools\.Tests\.ProcessTreeSignalTests\.[A-Za-z0-9_]+)(?:\(.*\))? \[FAIL\]",
    re.M,
)

# ── M1 平台判断写反 ────────────────────────────────────────────────────
PLATFORM_GATE = "        if (platform == WindowsPlatform)"
PLATFORM_GATE_OFF = "        if (platform != WindowsPlatform)"

# ── M2 POSIX 不取负 ────────────────────────────────────────────────────
NEGATE = "            seams.SignalGroup(-root, signal);"
NEGATE_OFF = "            seams.SignalGroup(root, signal);"

# ── M3 组失败不兜底 ────────────────────────────────────────────────────
FALLBACK = """        try
        {
            // 负 pid = 整个进程组。少了负号只杀组长，子孙会活下来。
            seams.SignalGroup(-root, signal);
        }
        catch (Exception)
        {
            // 组已不在（或组信号被拒）⇒ 退到直接给 child 发一次。
            try
            {
                seams.SignalChild(root, signal);
            }
            catch (Exception)
            {
                // 直接 child 也已经退出 ⇒ 拆除保持幂等。
            }
        }"""
FALLBACK_OFF = """        seams.SignalGroup(-root, signal);"""

# ── M4 child 失败不吞 ──────────────────────────────────────────────────
CHILD_SWALLOW = """            catch (Exception)
            {
                // 直接 child 也已经退出 ⇒ 拆除保持幂等。
            }"""
CHILD_SWALLOW_OFF = """            catch (Exception)
            {
                throw;
            }"""

# ── M5 null pid 不早返回 ───────────────────────────────────────────────
NULL_GUARD = """        if (pid is not { } root)
        {
            return;
        }"""
NULL_GUARD_OFF = """        if (pid is not { } root)
        {
            root = 0;
        }"""

# ── M6 win32 也调组信号 ────────────────────────────────────────────────
WIN_EARLY = """            // 结果故意不查：树已不在、taskkill 缺失都与 POSIX 的 ESRCH 同等地可容忍。
            seams.Taskkill(root);
            return;"""
WIN_EARLY_OFF = """            // 结果故意不查：树已不在、taskkill 缺失都与 POSIX 的 ESRCH 同等地可容忍。
            seams.Taskkill(root);
            seams.SignalGroup(-root, signal);
            return;"""

# ── M7 win32 调两次 taskkill ───────────────────────────────────────────
WIN_ONCE = """            seams.Taskkill(root);
            return;"""
WIN_ONCE_OFF = """            seams.Taskkill(root);
            seams.Taskkill(root);
            return;"""

# ── M8 POSIX 先 child 后组 ─────────────────────────────────────────────
POSIX_ORDER = "            seams.SignalGroup(-root, signal);"
POSIX_ORDER_OFF = """            seams.SignalChild(root, signal);
            seams.SignalGroup(-root, signal);"""

# ── M9 组成功后仍调 child ──────────────────────────────────────────────
GROUP_ONLY = """            // 负 pid = 整个进程组。少了负号只杀组长，子孙会活下来。
            seams.SignalGroup(-root, signal);"""
GROUP_ONLY_OFF = """            // 负 pid = 整个进程组。少了负号只杀组长，子孙会活下来。
            seams.SignalGroup(-root, signal);
            seams.SignalChild(root, signal);"""

MUTATIONS = [
    ("M1", "pts", PLATFORM_GATE, PLATFORM_GATE_OFF, {"T748", "T749", "T750", "T751", "T752", "T753", "T756"}),
    ("M2", "pts", NEGATE, NEGATE_OFF, {"T750", "T751", "T752"}),
    ("M3", "pts", FALLBACK, FALLBACK_OFF, {"T752", "T753"}),
    ("M4", "pts", CHILD_SWALLOW, CHILD_SWALLOW_OFF, {"T753"}),
    ("M5", "pts", NULL_GUARD, NULL_GUARD_OFF, {"T755"}),
    ("M6", "pts", WIN_EARLY, WIN_EARLY_OFF, {"T749", "T748", "T756"}),
    ("M7", "pts", WIN_ONCE, WIN_ONCE_OFF, {"T748", "T756"}),
    ("M8", "pts", POSIX_ORDER, POSIX_ORDER_OFF, {"T750", "T751", "T752", "T754"}),
    ("M9", "pts", GROUP_ONLY, GROUP_ONLY_OFF, {"T750", "T751", "T754"}),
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
            [str(EXE), "-class", "Dsh.Tools.Tests.ProcessTreeSignalTests"],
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
                (RAWS / f"mut497_{label}.log").write_text(outs[0][1], encoding="utf-8")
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
        and all("Total: 11" in out for _, out in restore_outs)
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
