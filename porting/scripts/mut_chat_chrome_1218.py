r"""§1218 N037 聊天 chrome 计时与用量文案规则加速版定向变异。

按 §1188 固化纪律：增量编译 + 受影响判据类过滤
（Dsh.Infra.Tests.MessageChromeTests / Dsh.Infra.Tests.TokenFormatTests），
仅 RESTORE 跑 Dsh.Infra.Tests 全量作为无隐藏 collateral 兜底。

变异设计（10 路，每路唯一锚点）：
- M1218-A：运行时长在小时段不再输出分钟（total>=60 && hours==0）→ T3351 应红。
- M1218-B：运行时长负数不再夹到 0（直接 ms/1000）→ T3351 应红。
- M1218-C：消息时钟同年/跨年模板判断取反 → T3352 应红。
- M1218-D：本地日零点后退一天 → T3353 应红。
- M1218-E：吞吐十以上舍入改截断（Math.Floor）→ T3354 应红。
- M1218-F：紧凑 token 十以下分支去掉 /10（整数扩大十倍）→ T3355 应红。
- M1218-G：精确 token 每三位改每两位分组 → T3356 应红。
- M1218-H：缓存命中满格哨兵从 "100" 改 "99" → T3357 应红。
- M1218-I：一位小数展示不再去掉尾随 .0 → T3357/T3358 应红。
- M1218-J：部分命中加位循环 <= 改 < → T3359 应红。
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
CHROME = REPO / "src/Dsh.Infra/MessageChrome.cs"
TOKEN = REPO / "src/Dsh.Infra/TokenFormat.cs"
PROJECT = REPO / "test/Dsh.Infra.Tests/Dsh.Infra.Tests.csproj"
EXE = REPO / "test/Dsh.Infra.Tests/bin/Debug/net11.0/Dsh.Infra.Tests.exe"
CLASSES = [
    "Dsh.Infra.Tests.MessageChromeTests",
    "Dsh.Infra.Tests.TokenFormatTests",
]

MUTATIONS = [
    (
        "M1218-A", CHROME,
        "        if (total >= 60)",
        "        if (total >= 60 && hours == 0)",
        {"T3351FormatRunDurationLocalizesUnitsAndFloorsPartialSeconds"},
    ),
    (
        "M1218-B", CHROME,
        "        var total = ms <= 0 ? 0 : ms / 1000;",
        "        var total = ms / 1000;",
        {"T3351FormatRunDurationLocalizesUnitsAndFloorsPartialSeconds"},
    ),
    (
        "M1218-C", CHROME,
        "        var date = time.Year == now.Year",
        "        var date = time.Year != now.Year",
        {"T3352FormatMessageClockKeepsSameDayAndWidensAcrossDaysAndYears"},
    ),
    (
        "M1218-D", CHROME,
        "        var midnight = DateTime.SpecifyKind(local.Date, DateTimeKind.Local);",
        "        var midnight = DateTime.SpecifyKind(local.Date.AddDays(-1), DateTimeKind.Local);",
        {"T3353LocalDayBoundaryHelpersArmNextLocalMidnightFromAnInDayInstant"},
    ),
    (
        "M1218-E", CHROME,
        "            return Math.Round(clamped, MidpointRounding.AwayFromZero).ToString(CultureInfo.InvariantCulture);",
        "            return Math.Floor(clamped).ToString(CultureInfo.InvariantCulture);",
        {"T3354FormatTokensPerSecondRoundsWholeFromTenUpAndOneDecimalBelow"},
    ),
    (
        "M1218-F", TOKEN,
        "            : Math.Round(candidate * 10, MidpointRounding.AwayFromZero) / 10;",
        "            : Math.Round(candidate * 10, MidpointRounding.AwayFromZero);",
        {"T3355FormatTokensCompactsAtThousandAndMillionBoundaries"},
    ),
    (
        "M1218-G", TOKEN,
        "        for (var end = digits.Length; end > 0; end -= 3)",
        "        for (var end = digits.Length; end > 0; end -= 2)",
        {"T3356FormatExactTokensGroupsEveryThreeDigitsWithLocaleSeparator"},
    ),
    (
        "M1218-H", TOKEN,
        "        if (missedInputTokens == 0)\n        {\n            return \"100\";\n        }",
        "        if (missedInputTokens == 0)\n        {\n            return \"99\";\n        }",
        {"T3357FormatCacheHitPercentReturnsNullForNoPromptAndHundredForAFullHit"},
    ),
    (
        "M1218-I", TOKEN,
        "        return tenths == 0\n            ? whole.ToString(CultureInfo.InvariantCulture)\n            : $\"{whole.ToString(CultureInfo.InvariantCulture)}.{tenths.ToString(CultureInfo.InvariantCulture)}\";",
        "        return $\"{whole.ToString(CultureInfo.InvariantCulture)}.{tenths.ToString(CultureInfo.InvariantCulture)}\";",
        {
            "T3357FormatCacheHitPercentReturnsNullForNoPromptAndHundredForAFullHit",
            "T3358FormatCacheHitPercentRoundsOrdinaryHitsAtRequestedPrecision",
        },
    ),
    (
        "M1218-J", TOKEN,
        "        while (scaledDoubleGap <= denominatorTens)",
        "        while (scaledDoubleGap < denominatorTens)",
        {"T3359FormatCacheHitPercentNeverRoundsAPartialHitToOneHundred"},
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
                run_code, output, run_s, total = run_one(fast=True, log_name=f"mut1218_{label}_scope")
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
        fast=False, log_name="mut1218_RESTORE_full")
    baseline_reds = reds(output)
    restore_ok = restore_code == 0 and restore_run_code == 0 and not baseline_reds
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
