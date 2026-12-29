r"""加速版定向变异模板（§1188 实测固化，后续刀次默认入口）。

依据 §1188 对照结论：增量编译 + 受影响判据类过滤 183.8 s（3m04s），
标准版 `--no-incremental` + 每路全量 618.6 s（10m19s），提速 3.36 倍；
两版 5 路逐路 actual 红集完全一致（diff=[]），RESTORE 全量 `Total: 1675,`。

纪律（不得省略）：
  1. 增量编译：不带 `--no-incremental`，但每次改/恢复源码都会更新 mtime 触发真重编。
  2. 每路只跑按锚点静态确定的受影响判据类（`-class` 过滤），故 CLASSES 必须覆盖
     全部直接引用被改动生产文件的判据类，并带相邻协议类作保险；可用
     `grep -rl "<ProductionType>" test/Dsh.Tools.Tests/*.cs` 确定。
  3. RESTORE 必须跑全量 Dsh.Tools.Tests.exe，作为「无隐藏 collateral」的兜底；
     baseline_ok 判定与标准版一致。
  4. 若锚点跨多个生产文件、影响面无法静态界定、或 RESTORE 出现过非 FLAKY 红集，
     须扩大 CLASSES 或退回标准版（--no-incremental + 每路全量）。
  5. 锚点唯一性检查、原子替换与保留原换行符、FLAKY/COLLATERAL、红集判定
     与标准版逐字同口径。

用法（刀次脚本）：
    from mut_fast_template import DEFAULT_FLAKY, run_mutations

    MUTATIONS = [
        ("MXXXX-A", PROD_FILE, ANCHOR, REPLACEMENT, {"ClassName.TXXXX..."}),
        ...
    ]
    CLASSES = ["Dsh.Tools.Tests.ClassName", ...]
    COLLATERAL = {"MXXXX-A": {"ClassName.TExisting..."}}  # 同因 collateral 按实测定稿
    raise SystemExit(run_mutations(
        log_prefix="mutXXXXfast",
        mutations=MUTATIONS,
        classes=CLASSES,
        collateral=COLLATERAL,
    ))

参考实现：porting/scripts/mut_ptc_host_lossless_fast_1188.py。
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
import time
from pathlib import Path

REPO = Path("E:/GitHub/deepseek-harness-dotnet")
LOGDIR = Path(os.environ.get("TEMP", "C:/Windows/Temp"))
ARTIFACTS = os.environ.get("DSH_MUT_ARTIFACTS")

PROJECT = REPO / "test/Dsh.Tools.Tests/Dsh.Tools.Tests.csproj"
EXE = REPO / "test/Dsh.Tools.Tests/bin/Debug/net11.0/Dsh.Tools.Tests.exe"

# 真子进程判据在并行/连续编译下的已知偶发抖动，与 §1173–§1188 标准版同口径。
DEFAULT_FLAKY = {
    "PtcOsProcessTests.T2797DeliversControlFramesAndEofThenClosesOnce",
    "PtcOsProcessTests.T2799ClassifiesBadUtf8FromRealChildAsProtocolFailure",
    "PtcOsProcessTests.T2791RetainsRealChildLogsAndNativeStderrTailOnFailure",
    "PtcPersistentKernelHostTests.T2888ReportsStreamErrorsAndProcessFailuresWithoutRetainingState",
    "PtcPersistentKernelHostTests.T2840AttributesNativeOutputOnlyWhileEvaluationIsActive",
}

FAIL_RE = re.compile(r"^\s+(Dsh\.Tools\.Tests\.[A-Za-z0-9_.]+)(?:\(.*\))? \[FAIL\]", re.M)


def build(project: Path = PROJECT) -> tuple[int, str, float]:
    cmd = ["dotnet", "build", str(project), "--nologo", "--no-restore",
           "-nodeReuse:false", "-p:UseSharedCompilation=false"]
    if ARTIFACTS:
        cmd += ["--artifacts-path", ARTIFACTS]
    start = time.monotonic()
    proc = subprocess.run(cmd, cwd=str(REPO), capture_output=True, text=True,
                          encoding="utf-8", errors="replace")
    return proc.returncode, proc.stdout + proc.stderr, time.monotonic() - start


def run(fast: bool, classes: list[str], log_name: str, exe: Path = EXE) -> tuple[int, str, float]:
    cmd = [str(exe)]
    if fast:
        for name in classes:
            cmd += ["-class", name]
    start = time.monotonic()
    try:
        proc = subprocess.run(cmd, cwd=str(REPO), capture_output=True, text=True,
                              encoding="utf-8", errors="replace", timeout=300)
    except subprocess.TimeoutExpired:
        return -1, "TIMEOUT", time.monotonic() - start
    output = proc.stdout + proc.stderr
    (LOGDIR / f"{log_name}.log").write_text(output, encoding="utf-8")
    return proc.returncode, output, time.monotonic() - start


def reds(output: str) -> set[str]:
    return {full.removeprefix("Dsh.Tools.Tests.")
            for full in FAIL_RE.findall(output)}


def total_of(output: str) -> int | None:
    m = re.search(r"Total:\s*(\d+),", output)
    return int(m.group(1)) if m else None


def read(path: Path) -> tuple[str, str]:
    with path.open("r", encoding="utf-8", newline="") as handle:
        raw = handle.read()
    newline = "\r\n" if "\r\n" in raw else "\n"
    return raw.replace("\r\n", "\n"), newline


def write(path: Path, text: str, newline: str) -> None:
    with path.open("w", encoding="utf-8", newline="") as handle:
        handle.write(text.replace("\r\n", "\n").replace("\n", newline))


def run_mutations(
    *,
    log_prefix: str,
    mutations: list[tuple[str, Path, str, str, set[str]]],
    classes: list[str],
    collateral: dict[str, set[str]] | None = None,
    flaky: set[str] | None = None,
    project: Path = PROJECT,
    exe: Path = EXE,
) -> int:
    """执行一组加速版变异并返回 0（全部精确判别）或 1（需修正）。"""
    collateral = collateral or {}
    flaky = DEFAULT_FLAKY if flaky is None else flaky
    originals = {path: read(path) for _, path, _, _, _ in mutations}
    for label, path, anchor, replacement, _ in mutations:
        if originals[path][0].count(anchor) != 1 or anchor == replacement:
            print(f"ANCHOR {label}: hits={originals[path][0].count(anchor)} noop={anchor == replacement}")
            return 2

    only = {arg for arg in sys.argv[1:] if arg.startswith("M")}
    rows = []
    started = time.monotonic()
    try:
        for label, path, anchor, replacement, expected in mutations:
            if only and label not in only:
                continue
            original, newline = originals[path]
            write(path, original.replace(anchor, replacement, 1), newline)
            try:
                code, out, build_s = build(project)
                if code != 0:
                    rows.append((label, expected, None, "BUILD-FAIL", build_s, 0.0))
                    print(f"{label} BUILD-FAIL\n{out[-1000:]}")
                    continue
                run_code, output, run_s = run(fast=True, classes=classes,
                                              log_name=f"{log_prefix}_{label}_scope", exe=exe)
                actual = reds(output)
                verdict = "RED" if actual else "GREEN"
                rows.append((label, expected, actual, verdict, build_s, run_s))
                print(f"{label} build={build_s:.1f}s run={run_s:.1f}s total={total_of(output)} "
                      f"actual={sorted(actual)} expected={sorted(expected)}")
            finally:
                write(path, original, newline)
    finally:
        for path, (original, newline) in originals.items():
            write(path, original, newline)

    restore_code, restore_out, restore_build_s = build(project)
    restore_run_code, output, restore_run_s = run(fast=False, classes=classes,
                                                  log_name=f"{log_prefix}_RESTORE_full", exe=exe)
    baseline_total = total_of(output)
    baseline_reds = reds(output)
    restore_ok = restore_code == 0 and restore_run_code == 0 and not (baseline_reds - flaky)
    print(f"RESTORE build={restore_code} run={restore_run_code} baseline_ok={restore_ok} "
          f"build_s={restore_build_s:.1f}s run_s={restore_run_s:.1f}s "
          f"total={baseline_total} reds={sorted(baseline_reds)}")
    if not restore_ok:
        print(restore_out[-800:])
        print(output[-800:])

    ok = restore_ok
    for label, expected, actual, verdict, build_s, run_s in rows:
        if verdict == "BUILD-FAIL":
            ok = False
            print(f"{label}: BUILD-FAIL")
            continue
        exp = set(expected) | collateral.get(label, set()) | flaky
        required = exp - flaky
        missed = required - actual
        extra = actual - exp
        good = verdict == "RED" and not missed and not extra
        ok &= good
        print(f"{label} {verdict} missed={sorted(missed)} extra={sorted(extra)} "
              f"elapsed={build_s + run_s:.1f}s {'OK' if good else 'NOT-DISCRIMINATING'}")
    print(f"TOTAL elapsed={time.monotonic() - started:.1f}s")
    print(f"{'ALL DISCRIMINATING' if ok else 'NEEDS WORK'} restore_ok={restore_ok}")
    return 0 if ok else 1
