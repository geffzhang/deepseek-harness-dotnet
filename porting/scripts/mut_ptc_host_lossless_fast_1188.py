r"""§1188 加速版变异：增量编译 + 受影响类过滤，仅 RESTORE 跑全量基线。

与标准版 mut_ptc_host_lossless_1188.py 使用同一组锚点与 expected，
用于对比耗时与判别结果一致性（门禁口径保持不变）。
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
CONTROL = REPO / "src/Dsh.Tools/PtcHostControl.cs"

# 全部直接引用 PtcHostControl / ReplyToBindingAsync 的判据类，加相邻协议类。
CLASSES = [
    "Dsh.Tools.Tests.PtcHostControlTests",
    "Dsh.Tools.Tests.PtcHostFailureTests",
    "Dsh.Tools.Tests.PtcHostLaunchTests",
    "Dsh.Tools.Tests.PtcHostExecutionTests",
    "Dsh.Tools.Tests.PtcNativeOutputTests",
    "Dsh.Tools.Tests.PtcOsProcessTests",
    "Dsh.Tools.Tests.PtcProgramBindingsTests",
    "Dsh.Tools.Tests.PtcPersistentKernelControlTests",
]

T3010 = "PtcHostControlTests.T3010IsLosslessRejectsNegativeZeroAtEveryDepth"
T3011 = "PtcHostControlTests.T3011DoneFrameRejectsNegativeZeroCompletion"
T3012 = "PtcHostControlTests.T3012BindingResolutionRejectsNegativeZero"
T3013 = "PtcHostControlTests.T3013BindingCallArgumentsRejectNegativeZero"

IS_LOSSLESS_NUM = """        PtcJsonNumber number => LosslessJsonNumber.IsValid(number.Value),"""
IS_LOSSLESS_NUM_DOTNET = """        PtcJsonNumber number => double.IsFinite(number.Value),"""

DONE_GUARD = """        if (!IsLossless(value))
        {
            Finish(new PtcRunFailure(PtcFailureKind.InvalidOutput, "program completion must be lossless JSON"), null, false);
            return;
        }
"""
DONE_GUARD_NOOP = """        if (double.IsNaN(1))
        {
            Finish(new PtcRunFailure(PtcFailureKind.InvalidOutput, "program completion must be lossless JSON"), null, false);
            return;
        }
"""

REPLY_GUARD = """            if (!IsLossless(value))
            {
                throw new InvalidOperationException("binding resolution must be lossless JSON");
            }
"""
REPLY_GUARD_NOOP = """            if (double.IsNaN(1))
            {
                throw new InvalidOperationException("binding resolution must be lossless JSON");
            }
"""

CALL_GUARD = """        if (!obj.Entries.TryGetValue("args", out var args) || !IsLossless(args))"""
CALL_GUARD_NOOP = """        if (!obj.Entries.TryGetValue("args", out var args))"""

OBJECT_GUARD = """        PtcJsonObject obj => obj.Entries.Values.All(IsLossless),"""
OBJECT_GUARD_NOOP = """        PtcJsonObject obj => true,"""

MUTATIONS = [
    ("M1188-A", IS_LOSSLESS_NUM, IS_LOSSLESS_NUM_DOTNET, {T3010, T3011, T3012, T3013}),
    ("M1188-B", DONE_GUARD, DONE_GUARD_NOOP, {T3011}),
    ("M1188-C", REPLY_GUARD, REPLY_GUARD_NOOP, {T3012}),
    ("M1188-D", CALL_GUARD, CALL_GUARD_NOOP, {T3013}),
    ("M1188-E", OBJECT_GUARD, OBJECT_GUARD_NOOP, {T3010, T3011}),
]

FLAKY = {
    "PtcOsProcessTests.T2797DeliversControlFramesAndEofThenClosesOnce",
    "PtcOsProcessTests.T2799ClassifiesBadUtf8FromRealChildAsProtocolFailure",
    "PtcOsProcessTests.T2791RetainsRealChildLogsAndNativeStderrTailOnFailure",
    "PtcPersistentKernelHostTests.T2888ReportsStreamErrorsAndProcessFailuresWithoutRetainingState",
    "PtcPersistentKernelHostTests.T2840AttributesNativeOutputOnlyWhileEvaluationIsActive",
}

# 首轮实测后按同因 collateral 定稿。
COLLATERAL: dict[str, set[str]] = {
    "M1188-C": {
        "PtcHostControlTests.T2660ReturnsNonLosslessBindingResolutionAsProgramVisibleFailure",
        "PtcPersistentKernelControlTests.T2979ReturnsCurrentBindingSuccessesExceptionsAndUnavailableBindings",
    },
    "M1188-D": {
        "PtcHostControlTests.T2655RejectsMalformedProgramFramesAsProtocolFailures",
    },
    "M1188-B": {
        "PtcHostControlTests.T2659RejectsUntransferableCompletionWithoutSubstitutingValue",
    },
}

FAIL_RE = re.compile(r"^\s+(Dsh\.Tools\.Tests\.[A-Za-z0-9_.]+)(?:\(.*\))? \[FAIL\]", re.M)


def build() -> tuple[int, str, float]:
    cmd = ["dotnet", "build", str(PROJECT), "--nologo", "--no-restore",
           "-nodeReuse:false", "-p:UseSharedCompilation=false"]
    if ARTIFACTS:
        cmd += ["--artifacts-path", ARTIFACTS]
    start = time.monotonic()
    proc = subprocess.run(cmd, cwd=str(REPO), capture_output=True, text=True,
                          encoding="utf-8", errors="replace")
    return proc.returncode, proc.stdout + proc.stderr, time.monotonic() - start


def run(fast: bool, label: str) -> tuple[int, str, float]:
    cmd = [str(EXE)]
    if fast:
        for name in CLASSES:
            cmd += ["-class", name]
    start = time.monotonic()
    try:
        proc = subprocess.run(cmd, cwd=str(REPO), capture_output=True, text=True,
                              encoding="utf-8", errors="replace", timeout=300)
    except subprocess.TimeoutExpired:
        return -1, "TIMEOUT", time.monotonic() - start
    output = proc.stdout + proc.stderr
    (LOGDIR / f"mut1188fast_{label}_{'scope' if fast else 'full'}.log").write_text(output, encoding="utf-8")
    return proc.returncode, output, time.monotonic() - start


def reds(output: str) -> set[str]:
    result = set()
    for full in FAIL_RE.findall(output):
        found = full.removeprefix("Dsh.Tools.Tests.")
        result.add(found)
    return result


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


def main() -> int:
    original, newline = read(CONTROL)
    for label, anchor, replacement, _ in MUTATIONS:
        if original.count(anchor) != 1 or anchor == replacement:
            print(f"ANCHOR {label}: hits={original.count(anchor)} noop={anchor == replacement}")
            return 2

    only = {arg for arg in sys.argv[1:] if arg.startswith("M")}
    rows = []
    started = time.monotonic()
    try:
        for label, anchor, replacement, expected in MUTATIONS:
            if only and label not in only:
                continue
            write(CONTROL, original.replace(anchor, replacement, 1), newline)
            try:
                code, out, build_s = build()
                if code != 0:
                    rows.append((label, expected, None, "BUILD-FAIL", build_s, 0.0))
                    print(f"{label} BUILD-FAIL\n{out[-1000:]}")
                    continue
                run_code, output, run_s = run(fast=True, label=label)
                actual = reds(output)
                verdict = "RED" if actual else "GREEN"
                rows.append((label, expected, actual, verdict, build_s, run_s))
                print(f"{label} build={build_s:.1f}s run={run_s:.1f}s total={total_of(output)} actual={sorted(actual)} expected={sorted(expected)}")
            finally:
                write(CONTROL, original, newline)
    finally:
        write(CONTROL, original, newline)

    restore_code, restore_out, restore_build_s = build()
    restore_run_code, output, restore_run_s = run(fast=False, label="RESTORE")
    baseline_total = total_of(output)
    baseline_reds = reds(output)
    restore_ok = restore_code == 0 and restore_run_code == 0 and not (baseline_reds - FLAKY)
    print(f"RESTORE build={restore_code} run={restore_run_code} baseline_ok={restore_ok} "
          f"build_s={restore_build_s:.1f}s run_s={restore_run_s:.1f}s total={baseline_total} reds={sorted(baseline_reds)}")
    if not restore_ok:
        print(restore_out[-800:])
        print(output[-800:])

    ok = restore_ok
    for label, expected, actual, verdict, build_s, run_s in rows:
        if verdict == "BUILD-FAIL":
            ok = False
            print(f"{label}: BUILD-FAIL")
            continue
        exp = set(expected) | COLLATERAL.get(label, set()) | FLAKY
        required = exp - FLAKY
        missed = required - actual
        extra = actual - exp
        good = verdict == "RED" and not missed and not extra
        ok &= good
        print(f"{label} {verdict} missed={sorted(missed)} extra={sorted(extra)} "
              f"elapsed={build_s + run_s:.1f}s {'OK' if good else 'NOT-DISCRIMINATING'}")
    print(f"TOTAL elapsed={time.monotonic() - started:.1f}s")
    print(f"{'ALL DISCRIMINATING' if ok else 'NEEDS WORK'} restore_ok={restore_ok}")
    return 0 if ok else 1


if __name__ == "__main__":
    sys.exit(main())
