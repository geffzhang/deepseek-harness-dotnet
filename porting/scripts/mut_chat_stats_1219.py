r"""§1219 N037 聊天统计纯规则（turn-metrics／StatsPills 对应物）加速版定向变异。

按 §1188 固化纪律：增量编译 + 受影响判据类过滤
（Dsh.Infra.Tests.TurnMetricsTests / Dsh.Infra.Tests.ChatStatsTests），
仅 RESTORE 跑 Dsh.Infra.Tests 全量作为无隐藏 collateral 兜底。

变异设计（11 路，每路唯一锚点）：
- M1219-A：TTFT 负跨度不再夹 0（倒挂时钟回拨返回负数）→ T3362 应红。
- M1219-B：输出 token 守卫漏掉负数（只留有限性）→ T3363 应红。
- M1219-C：decode 边界从 firstTokenTime 错绑到 stepStartTime → T3360/T3362/T3367 应红（含 deriveStats 汇总 collateral）。
- M1219-D：decode 累计去掉「必须有输出 token」的守卫 → T3367 应红。
- M1219-E：回合集合改收步序号（turns.Add(steps)）→ T3364 应红。
- M1219-F：工具回执只在无 callTime 时累计（反了）→ T3365/T3366 应红。
- M1219-G：LLM 墙钟把 completed - start 写成 start - completed → T3366 应红。
- M1219-H：紧凑时长一分钟阈值 `< 60` 改 `<= 60` → T3368 应红。
- M1219-I：分钟拆分的秒余数 `% 60` 改 `% 59` → T3368 应红。
- M1219-J：计费输入漏加缓存写桶 → T3369/T3370 应红。
- M1219-K：缓存命中率分母错用 CacheReadTokens（永远满命中）→ T3370 应红。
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
TURN = REPO / "src/Dsh.Infra/TurnMetrics.cs"
STATS = REPO / "src/Dsh.Infra/ChatStats.cs"
PROJECT = REPO / "test/Dsh.Infra.Tests/Dsh.Infra.Tests.csproj"
EXE = REPO / "test/Dsh.Infra.Tests/bin/Debug/net11.0/Dsh.Infra.Tests.exe"
CLASSES = [
    "Dsh.Infra.Tests.TurnMetricsTests",
    "Dsh.Infra.Tests.ChatStatsTests",
]

MUTATIONS = [
    (
        "M1219-A", TURN,
        "            ? Math.Max(0L, first - start)",
        "            ? first - start",
        {"T3362AssistantStepReadingNeedsBothBoundariesAndClampsNegativeSpansToZero"},
    ),
    (
        "M1219-B", TURN,
        "        value is { } v && double.IsFinite(v) && v >= 0 ? v : null;",
        "        value is { } v && double.IsFinite(v) ? v : null;",
        {"T3363AssistantStepReadingRejectsNonFiniteOrNegativeOutputTokens"},
    ),
    (
        "M1219-C", TURN,
        "        var decodeMs = timing is { FirstTokenTime: { } firstToken }",
        "        var decodeMs = timing is { StepStartTime: { } firstToken }",
        {
            "T3360AssistantStepReadingDerivesTtftDecodeTimeAndOutputTokens",
            "T3362AssistantStepReadingNeedsBothBoundariesAndClampsNegativeSpansToZero",
            "T3367DeriveStatsSumsTtftPerRecordedStepAndDecodeInputsPerUsageCarryingStep",
        },
    ),
    (
        "M1219-D", STATS,
        "                    if (reading.DecodeMs is { } decode && reading.OutputTokens is { } output)\n"
        "                    {\n"
        "                        decodeMs += decode;\n"
        "                        decodeTokens += output;\n"
        "                    }",
        "                    if (reading.DecodeMs is { } decode)\n"
        "                    {\n"
        "                        decodeMs += decode;\n"
        "                        decodeTokens += reading.OutputTokens ?? 0;\n"
        "                    }",
        {"T3367DeriveStatsSumsTtftPerRecordedStepAndDecodeInputsPerUsageCarryingStep"},
    ),
    (
        "M1219-E", STATS,
        "                    turns.Add(assistant.Turn);",
        "                    turns.Add(steps);",
        {"T3364DeriveStatsCountsTurnsAndStepsWithoutFoldingUsageIntoAccounting"},
    ),
    (
        "M1219-F", STATS,
        "                    if (tool.CallTime is { } callTime)\n"
        "                    {\n"
        "                        toolMs += Math.Max(0L, tool.Time - callTime);\n"
        "                    }",
        "                    if (tool.CallTime is null)\n"
        "                    {\n"
        "                        toolMs += tool.Time;\n"
        "                    }",
        {
            "T3365DeriveStatsIgnoresToolResultsWithNoCallTime",
            "T3366DeriveStatsSumsLlmWallTimeAndToolWallTimeFromPairs",
        },
    ),
    (
        "M1219-G", STATS,
        "                        llmMs += Math.Max(0L, timing.CompletedTime - stepStart);",
        "                        llmMs += Math.Max(0L, stepStart - timing.CompletedTime);",
        {"T3366DeriveStatsSumsLlmWallTimeAndToolWallTimeFromPairs"},
    ),
    (
        "M1219-H", STATS,
        "        if (s < 60)",
        "        if (s <= 60)",
        {"T3368FormatDurationRoundsToTenthsUnderAMinuteAndSwitchesToMinutesAtSixty"},
    ),
    (
        "M1219-I", STATS,
        "        var remainingSeconds = whole % 60;",
        "        var remainingSeconds = whole % 59;",
        {"T3368FormatDurationRoundsToTenthsUnderAMinuteAndSwitchesToMinutesAtSixty"},
    ),
    (
        "M1219-J", STATS,
        "        return usage.UncachedInputTokens + usage.CacheReadTokens + usage.CacheWriteTokens;",
        "        return usage.UncachedInputTokens + usage.CacheReadTokens;",
        {
            "T3369BilledInputTokensSumsTheThreePromptSideBuckets",
            "T3370CacheHitPercentDelegatesToTheHonestTokenFormatRules",
        },
    ),
    (
        "M1219-K", STATS,
        "        return TokenFormat.FormatCacheHitPercent(usage.CacheReadTokens, BilledInputTokens(usage));",
        "        return TokenFormat.FormatCacheHitPercent(usage.CacheReadTokens, usage.CacheReadTokens);",
        {"T3370CacheHitPercentDelegatesToTheHonestTokenFormatRules"},
    ),
]

FAIL_RE = re.compile(r"^\s+([A-Za-z0-9_.]+) \[FAIL\]", re.M)


def build() -> tuple[int, str, float]:
    started = time.monotonic()
    cmd = ["dotnet", "build", str(PROJECT), "--nologo", "--no-restore",
           "-nodeReuse:false", "-p:UseSharedCompilation=false"]
    proc = subprocess.run(cmd, cwd=str(REPO), capture_output=True, text=True,
                          encoding="utf-8", errors="replace", timeout=600)
    return proc.returncode, proc.stdout + proc.stderr, time.monotonic() - started


def run_one(fast: bool, log_name: str) -> tuple[int, str, float, int | None]:
    cmd = [str(EXE)]
    if fast:
        for name in CLASSES:
            cmd += ["-class", name]
    started = time.monotonic()
    output = ""
    proc_code = -1
    for attempt in range(2):
        try:
            proc = subprocess.run(cmd, cwd=str(REPO), capture_output=True, text=True,
                                  encoding="utf-8", errors="replace", timeout=420)
            output = proc.stdout + proc.stderr
            proc_code = proc.returncode
            break
        except subprocess.TimeoutExpired:
            if attempt == 1:
                raise
            output = "TIMEOUT-RETRY"
    (LOGDIR / f"{log_name}.log").write_text(output, encoding="utf-8")
    match = re.search(r"Total:\s*(\d+),", output)
    return proc_code, output, time.monotonic() - started, (int(match.group(1)) if match else None)


def reds(output: str) -> set[str]:
    return {full.rsplit(".", 1)[-1] for full in FAIL_RE.findall(output)}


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
                code, build_out, build_s = build()
                if code != 0:
                    rows.append((label, expected, None, "BUILD-FAIL", build_s, 0.0))
                    print(f"{label} BUILD-FAIL\n{build_out[-1000:]}")
                    continue
                run_code, output, run_s, total = run_one(fast=True, log_name=f"mut1219_{label}_scope")
                actual = reds(output)
                verdict = "RED" if actual else "GREEN"
                rows.append((label, expected, actual, verdict, build_s, run_s))
                print(f"{label} build={build_s:.1f}s run={run_s:.1f}s total={total} "
                      f"actual={sorted(actual)} expected={sorted(expected)}", flush=True)
            finally:
                write(path, original, newline)
    finally:
        for path, (original, newline) in originals.items():
            write(path, original, newline)

    restore_code, restore_out, restore_build_s = build()
    restore_run_code, output, restore_run_s, baseline_total = run_one(
        fast=False, log_name="mut1219_RESTORE_full")
    baseline_reds = reds(output)
    restore_ok = (
        restore_code == 0
        and restore_run_code == 0
        and not baseline_reds
        and baseline_total == 1259
    )
    print(f"RESTORE build={restore_code} run={restore_run_code} baseline_ok={restore_ok} "
          f"build_s={restore_build_s:.1f}s run_s={restore_run_s:.1f}s "
          f"total={baseline_total} reds={sorted(baseline_reds)}", flush=True)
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
