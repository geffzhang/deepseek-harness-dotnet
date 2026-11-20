r"""§504 定向变异：私有 runner 入口的三形态选择（RunnerInvocationResolution）。

只改 src/Dsh.Tools/RunnerInvocationResolution.cs，只跑 Dsh.Tools.Tests.exe 的目标类。

M1 打包标记不优先、M2 构建产物形态带 --import、M3 源码形态不传 tsx、
M4 源码形态不传 bin、M5 --import 排在 tsx 之后、M6 源码形态也传 built entry、
M7 构建产物形态传 self entry、M8 三支全返回空参数。

用法：python porting/scripts/mut_runner_invocation.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
import time
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {"rir": REPO / "src/Dsh.Tools/RunnerInvocationResolution.cs"}
PROJECT = REPO / "test/Dsh.Tools.Tests/Dsh.Tools.Tests.csproj"
EXE = REPO / "test/Dsh.Tools.Tests/bin/Debug/net11.0/Dsh.Tools.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C:/Users/geffz/AppData/Local/Temp"))

TESTS = {
    "T837": "RunnerInvocationResolutionTests.ThePackagedFormUsesOnlyTheExecutable",
    "T838": "RunnerInvocationResolutionTests.ThePackagedFormWinsOverTheOtherTwoBranches",
    "T839": "RunnerInvocationResolutionTests.TheBuiltFormPassesTheBuiltEntryAfterTheExecutable",
    "T840": "RunnerInvocationResolutionTests.TheBuiltFormNeverPassesTheImportFlag",
    "T841": "RunnerInvocationResolutionTests.TheSourceFormImportsTsxThenRunsTheBinEntry",
    "T842": "RunnerInvocationResolutionTests.TheSourceFormArgumentOrderIsImportThenTsxThenBin",
    "T843": "RunnerInvocationResolutionTests.TheSourceFormNeverPassesTheBuiltEntry",
    "T844": "RunnerInvocationResolutionTests.TheTsxEntryKeepsItsFileUrlWhileTheBuiltEntryIsAPath",
}
BY_FULL = {"Dsh.Tools.Tests." + name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(
    r"^\s+(Dsh\.Tools\.Tests\.RunnerInvocationResolutionTests\.[A-Za-z0-9_]+)(?:\(.*\))? \[FAIL\]",
    re.M,
)

# ── M1 打包标记不优先 ──────────────────────────────────────────────────
PACKAGED = """        if (facts.Packaged)
        {
            return new RunnerInvocation(facts.ExecPath, []);
        }"""
PACKAGED_OFF = """        if (facts.Packaged && false)
        {
            return new RunnerInvocation(facts.ExecPath, []);
        }"""

# ── M2 构建产物形态带 --import ─────────────────────────────────────────
BUILT = "            return new RunnerInvocation(facts.ExecPath, [facts.BuiltEntry]);"
BUILT_OFF = "            return new RunnerInvocation(facts.ExecPath, [ImportFlag, facts.BuiltEntry]);"

# ── M3 源码形态不传 tsx ────────────────────────────────────────────────
SOURCE_TSX = """        return new RunnerInvocation(
            facts.ExecPath,
            [ImportFlag, facts.TsxEntry, facts.SelfEntry]);"""
SOURCE_TSX_OFF = """        return new RunnerInvocation(
            facts.ExecPath,
            [ImportFlag, facts.SelfEntry]);"""

# ── M4 源码形态不传 bin ────────────────────────────────────────────────
SOURCE_BIN = """        return new RunnerInvocation(
            facts.ExecPath,
            [ImportFlag, facts.TsxEntry, facts.SelfEntry]);"""
SOURCE_BIN_OFF = """        return new RunnerInvocation(
            facts.ExecPath,
            [ImportFlag, facts.TsxEntry]);"""

# ── M5 --import 排在 tsx 之后 ──────────────────────────────────────────
IMPORT_ORDER = "[ImportFlag, facts.TsxEntry, facts.SelfEntry]"
IMPORT_ORDER_OFF = "[facts.TsxEntry, ImportFlag, facts.SelfEntry]"

# ── M6 源码形态也传 built entry ────────────────────────────────────────
SOURCE_BUILT = "[ImportFlag, facts.TsxEntry, facts.SelfEntry]"
SOURCE_BUILT_OFF = "[ImportFlag, facts.TsxEntry, facts.SelfEntry, facts.BuiltEntry]"

# ── M7 构建产物形态传 self entry ───────────────────────────────────────
BUILT_SELF = "            return new RunnerInvocation(facts.ExecPath, [facts.BuiltEntry]);"
BUILT_SELF_OFF = "            return new RunnerInvocation(facts.ExecPath, [facts.SelfEntry]);"

# ── M8 三支全返回空参数 ────────────────────────────────────────────────
ALL_EMPTY = "            return new RunnerInvocation(facts.ExecPath, [facts.BuiltEntry]);"
ALL_EMPTY_OFF = "            return new RunnerInvocation(facts.ExecPath, []);"

MUTATIONS = [
    ("M1", "rir", PACKAGED, PACKAGED_OFF, {"T837", "T838"}),
    ("M2", "rir", BUILT, BUILT_OFF, {"T839", "T840"}),
    ("M3", "rir", SOURCE_TSX, SOURCE_TSX_OFF, {"T841", "T842", "T844"}),
    ("M4", "rir", SOURCE_BIN, SOURCE_BIN_OFF, {"T841", "T842"}),
    ("M5", "rir", IMPORT_ORDER, IMPORT_ORDER_OFF, {"T841", "T842", "T844"}),
    ("M6", "rir", SOURCE_BUILT, SOURCE_BUILT_OFF, {"T841", "T842", "T843"}),
    ("M7", "rir", BUILT_SELF, BUILT_SELF_OFF, {"T839"}),
    ("M8", "rir", ALL_EMPTY, ALL_EMPTY_OFF, {"T839", "T844"}),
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
            [str(EXE), "-class", "Dsh.Tools.Tests.RunnerInvocationResolutionTests"],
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
                (RAWS / f"mut504_{label}.log").write_text(outs[0][1], encoding="utf-8")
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
