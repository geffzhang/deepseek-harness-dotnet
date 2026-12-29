r"""§1191 N037 真 SDK provider 执行链加速版定向变异。

按 §1188 固化纪律：增量编译 + 受影响判据类过滤（Dsh.AgentLoop.Tests），
仅 RESTORE 跑全量 845 条作为无隐藏 collateral 兜底。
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
PROJECT = REPO / "test/Dsh.AgentLoop.Tests/Dsh.AgentLoop.Tests.csproj"
EXE = REPO / "test/Dsh.AgentLoop.Tests/bin/Debug/net11.0/Dsh.AgentLoop.Tests.exe"
DRIVER = REPO / "src/Dsh.AgentLoop/SdkSubagentRunDriver.cs"
OUTCOME = REPO / "src/Dsh.AgentLoop/SdkSubagentOutcome.cs"

CLASSES = [
    "Dsh.AgentLoop.Tests.SdkSubagentRunDriverTests",
    "Dsh.AgentLoop.Tests.SdkSubagentOutcomeTests",
    "Dsh.AgentLoop.Tests.SdkSubagentProviderTests",
    "Dsh.AgentLoop.Tests.SdkSubagentStartupFailureTests",
]

MUTATIONS = [
    (
        "M1191-A", DRIVER,
        "            WorkingDirectory: spec.Cwd,",
        "            WorkingDirectory: spec.OriginCwd ?? spec.Cwd,",
        {"SdkSubagentRunDriverTests.T3031ForwardsHandshakeRouteChildCwdAndExplicitEnvWithoutAmbientLeak"},
    ),
    (
        "M1191-B", DRIVER,
        "            ? cancellation.Register(MarkCancelled)\n",
        "            ? cancellation.Register(() => cancelSource.TrySetResult())\n",
        {"SdkSubagentRunDriverTests.T3039CancellationDuringHungPromptSettlesAbortedWithPartialOutput"},
    ),
    (
        "M1191-C", OUTCOME,
        '            "error" => new(\n                SubagentStopReason.Error,',
        '            "error" => new(\n                SubagentStopReason.Completed,',
        {
            "SdkSubagentRunDriverTests.T3032MapsChildTurnEndReasonsToSharedStopReasonsAndSafeDiagnostics",
            "SdkSubagentRunDriverTests.T3043ConcurrentChildrenKeepRoutesAndDiagnosticsIsolated",
        },
    ),
    (
        "M1191-D", DRIVER,
        '            if (type == "text-chunks" && record["texts"] is JsonArray texts)',
        '            if (false && type == "text-chunks" && record["texts"] is JsonArray texts)',
        {"SdkSubagentRunDriverTests.T3035EmptyFinalMessageFallsBackToAttemptStreamText"},
    ),
    (
        "M1191-E", DRIVER,
        "                if (cancelled)\n                {\n                    return new SubagentResult(fold.Collect() ?? [], SubagentStopReason.Aborted);",
        "                if (cancelled)\n                {\n                    return new SubagentResult(fold.Collect() ?? [], SubagentStopReason.Error);",
        {
            "SdkSubagentRunDriverTests.T3039CancellationDuringHungPromptSettlesAbortedWithPartialOutput",
            "SdkSubagentRunDriverTests.T3040DisposingAHungChildSettlesAbortedAndReapsIt",
        },
    ),
]

FAIL_RE = re.compile(r"^\s+(Dsh\.AgentLoop\.Tests\.[A-Za-z0-9_.]+)(?:\(.*\))? \[FAIL\]", re.M)


def build() -> tuple[int, str, float]:
    cmd = ["dotnet", "build", str(PROJECT), "--nologo", "--no-restore",
           "-nodeReuse:false", "-p:UseSharedCompilation=false"]
    started = time.monotonic()
    proc = subprocess.run(cmd, cwd=str(REPO), capture_output=True, text=True,
                          encoding="utf-8", errors="replace")
    return proc.returncode, proc.stdout + proc.stderr, time.monotonic() - started


def run(fast: bool, log_name: str) -> tuple[int, str, float]:
    cmd = [str(EXE)]
    if fast:
        for name in CLASSES:
            cmd += ["-class", name]
    started = time.monotonic()
    proc = subprocess.run(cmd, cwd=str(REPO), capture_output=True, text=True,
                          encoding="utf-8", errors="replace", timeout=300)
    output = proc.stdout + proc.stderr
    (LOGDIR / f"{log_name}.log").write_text(output, encoding="utf-8")
    return proc.returncode, output, time.monotonic() - started


def reds(output: str) -> set[str]:
    return {full.removeprefix("Dsh.AgentLoop.Tests.")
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


def main() -> int:
    originals = {path: read(path) for _, path, _, _, _ in MUTATIONS}
    for label, path, anchor, replacement, _ in MUTATIONS:
        hits = originals[path][0].count(anchor)
        if hits != 1 or anchor == replacement:
            print(f"ANCHOR {label}: hits={hits} noop={anchor == replacement}")
            return 2

    only = {arg for arg in sys.argv[1:] if arg.startswith("M")}
    rows = []
    started = time.monotonic()
    try:
        for label, path, anchor, replacement, expected in MUTATIONS:
            if only and label not in only:
                continue
            original, newline = originals[path]
            write(path, original.replace(anchor, replacement, 1), newline)
            try:
                code, out, build_s = build()
                if code != 0:
                    rows.append((label, expected, None, "BUILD-FAIL", build_s, 0.0))
                    print(f"{label} BUILD-FAIL\n{out[-1000:]}")
                    continue
                run_code, output, run_s = run(fast=True, log_name=f"mut1191_{label}_scope")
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

    restore_code, restore_out, restore_build_s = build()
    restore_run_code, output, restore_run_s = run(fast=False, log_name="mut1191_RESTORE_full")
    baseline_total = total_of(output)
    baseline_reds = reds(output)
    restore_ok = restore_code == 0 and restore_run_code == 0 and not baseline_reds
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
        missed = expected - actual
        extra = actual - expected
        good = verdict == "RED" and not missed and not extra
        ok &= good
        print(f"{label} {verdict} missed={sorted(missed)} extra={sorted(extra)} "
              f"elapsed={build_s + run_s:.1f}s {'OK' if good else 'NOT-DISCRIMINATING'}")
    print(f"TOTAL elapsed={time.monotonic() - started:.1f}s")
    print(f"{'ALL DISCRIMINATING' if ok else 'NEEDS WORK'} restore_ok={restore_ok}")
    return 0 if ok else 1


if __name__ == "__main__":
    raise SystemExit(main())
