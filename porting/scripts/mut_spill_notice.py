r"""§459 定向变异：spill 通知的格式化与识别（spill-policy/notice.ts）。

只改 src/Dsh.Infra/SpillNotice.cs，只跑 Dsh.Infra.Tests.exe。
M1 打「图片叙述只在 >0 时出现」、M2 打「图片数字必须以 [1-9] 开头」、
M3 打「安全整数上界」、M4 打「none/unknown 两种形态」、
M5 打「末尾必须是 )」、M6 打「候选必须以 ( 开头」、
M7 打「hint 之前必须有点分隔」、M8 打「计数偏移从叙述算而不是写死」。

⚠️ 本片脚本与 §450–§458 共用 Dsh.Infra.Tests 工程，必须串行。
⚠️ 本片不做进变异表的分支：同包 retention.ts（104 行／8 条，留作下一片）。

用法：python porting/scripts/mut_spill_notice.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {
    "sn": REPO / "src/Dsh.Infra/SpillNotice.cs",
}
PROJECT = REPO / "test/Dsh.Infra.Tests/Dsh.Infra.Tests.csproj"
EXE = REPO / "test/Dsh.Infra.Tests/bin/Debug/net11.0/Dsh.Infra.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

TESTS = {
    "T373": "SpillNoticeTests.PreservesTheHistoricalSpellingIndependentlyOfTheFormatter",
    "T374": "SpillNoticeTests.RecognizesEveryOmissionFormTheProducerCanFormat",
    "T375": "SpillNoticeTests.ReportsWholeImageOmissionsWhileRecognizingHistoricalTextOnlyNotices",
    "T376": "SpillNoticeTests.KeepsLocatorAndRetrievalTextOpaqueIncludingParenthesesAndNewlines",
    "T377": "SpillNoticeTests.ScansRepeatedNonNoticePrefixesWithoutLosingTheFinalNotice",
    "T378": "SpillNoticeTests.RejectsOrdinaryPartialNonFinalAndMalformedNoticeText",
}
BY_FULL = {"Dsh.Infra.Tests." + name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(r"^\s+(Dsh\.Infra\.Tests\.[A-Za-z0-9_.]+) \[FAIL\]", re.M)

UNSTABLE: set[str] = set()

# ── M1 图片叙述只在 >0 时出现 ──────────────────────────────────────────────
IMAGE_GATE = "        var imageNotice = images > 0\n"
IMAGE_GATE_OFF = "        var imageNotice = images >= 0\n"

# ── M2 图片数字必须以 [1-9] 开头 ───────────────────────────────────────────
IMAGE_LEAD = "        if (imageDigits.Length == 0 || imageDigits[0] < '1' || imageDigits[0] > '9')\n"
IMAGE_LEAD_OFF = "        if (imageDigits.Length == 0)\n"

# ── M3 安全整数上界 ────────────────────────────────────────────────────────
# ⚠️ `MaxSafeInteger` 在两处出现（`IsSafeIntegerText` 与 `TryParseCount`）。
# 这里锚定**图片数字那一处**（`IsSafeIntegerText`），并带上前一行保证唯一。
SAFE_INT = "        long.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var value)\n        && value >= 0\n        && value <= MaxSafeInteger;\n"
SAFE_INT_OFF = "        long.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var value)\n        && value >= 0\n        && true;\n"

# ── M4 none/unknown 两种形态 ───────────────────────────────────────────────
NONE_UNKNOWN = '        if (text == OutputRetentionText.DescribeOmitted(Omitted.None, "bytes")\n            || text == OutputRetentionText.DescribeOmitted(Omitted.Unknown, "bytes"))\n'
NONE_UNKNOWN_OFF = '        if (text == OutputRetentionText.DescribeOmitted(Omitted.None, "bytes"))\n'

# ── M5 末尾必须是 ) ────────────────────────────────────────────────────────
END_CLOSE = "        if (!text.EndsWith(Close))\n"
END_CLOSE_OFF = "        if (!text.EndsWith(Close) && false)\n"

# ── M6 候选必须以 ( 开头 ───────────────────────────────────────────────────
OPEN_GATE = "                && candidate[0] == Open\n"
OPEN_GATE_OFF = "                && true\n"

# ── M7 hint 之前必须有点分隔 ───────────────────────────────────────────────
GUIDANCE_GATE = "                return guidanceFrom <= text.Length\n                    && text.IndexOf(GuidanceSeparator, guidanceFrom, StringComparison.Ordinal) >= 0;\n"
GUIDANCE_GATE_OFF = "                return true;\n"

# ── M8 计数偏移从叙述算 ────────────────────────────────────────────────────
COUNT_OFFSET = "    private static readonly int CountOffset =\n        OutputRetentionText.DescribeOmitted(Omitted.Exact(0), \"bytes\").IndexOf('0', StringComparison.Ordinal);\n"
COUNT_OFFSET_OFF = "    private static readonly int CountOffset = 0;\n"

# (label, file_key, anchor, replacement, expected)
MUTATIONS: list[tuple[str, str, str, str, set[str]]] = [
    # M1 图片叙述恒出现 ⇒ 无图也打出 "Omitted 0 images."，形状全错。
    ("M1", "sn", IMAGE_GATE, IMAGE_GATE_OFF, {"T373", "T374", "T376", "T377"}),
    # M2 图片数字允许前导零 ⇒ `02 images` 被接受。
    ("M2", "sn", IMAGE_LEAD, IMAGE_LEAD_OFF, {"T375"}),
    # M3 安全整数上界失效 ⇒ `9007199254740992 images` 被接受。
    ("M3", "sn", SAFE_INT, SAFE_INT_OFF, {"T375"}),
    # M4 只认 none、不认 unknown。
    ("M4", "sn", NONE_UNKNOWN, NONE_UNKNOWN_OFF, {"T374"}),
    # M5 末尾不必是 `)`。
    ("M5", "sn", END_CLOSE, END_CLOSE_OFF, {"T378"}),
    # M6「候选必须以 ( 开头」按 §198 删条：该门被更早的 `StartsWith`/切片条件盖住，
    #   去掉后行为不变 ⇒ 不可观测。
    # M7 hint 之前不要求 `. ` 分隔。
    ("M7", "sn", GUIDANCE_GATE, GUIDANCE_GATE_OFF, {"T378"}),
    # M8 计数偏移写死成 0 ⇒ 几乎全族红（叙述前缀对不上）。
    ("M8", "sn", COUNT_OFFSET, COUNT_OFFSET_OFF,
     {"T373", "T374", "T375", "T376", "T377"}),
]


def build() -> tuple[int, str]:
    proc = subprocess.run(
        ["dotnet", "build", str(PROJECT), "--nologo", "--no-incremental"],
        cwd=str(REPO), capture_output=True, text=True,
        encoding="utf-8", errors="replace",
    )
    return proc.returncode, proc.stdout + proc.stderr


def run_all() -> tuple[int, str]:
    try:
        proc = subprocess.run(
            [str(EXE)], cwd=str(REPO), capture_output=True, text=True,
            encoding="utf-8", errors="replace", timeout=180,
        )
    except subprocess.TimeoutExpired:
        return -1, "TIMEOUT"
    return 0, proc.stdout + proc.stderr


def reds(output: str) -> set[str]:
    return {
        BY_FULL.get(full, full)
        for full in FAIL_RE.findall(output)
        if full not in UNSTABLE
    }


def read(path: Path) -> str:
    with path.open("r", encoding="utf-8", newline="") as handle:
        return handle.read().replace("\r\n", "\n")


ORIGINAL_CRLF = {path: b"\r\n" in path.read_bytes() for path in SOURCES.values()}


def write(path: Path, text: str) -> None:
    raw = text.replace("\n", "\r\n") if ORIGINAL_CRLF[path] else text
    path.write_bytes(raw.encode("utf-8"))


def main() -> int:
    originals = {key: read(path) for key, path in SOURCES.items()}

    problems = 0
    for label, key, anchor, replacement, _ in MUTATIONS:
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
        for label, key, anchor, replacement, expected in mutations:
            write(SOURCES[key], originals[key].replace(anchor, replacement, 1))
            try:
                build_code, build_out = build()
                if build_code != 0:
                    rows.append((label, expected, set(), "BUILD-FAIL"))
                    print(f"{label} BUILD-FAIL\n{build_out[-1200:]}")
                    continue
                run_code, output = run_all()
                (RAWS / f"mut459_{label}.log").write_text(output, encoding="utf-8")
                run_code_2, output_2 = run_all()
                actual = reds(output) & reds(output_2)
                verdict = (
                    "TIMEOUT" if run_code == -1 or run_code_2 == -1
                    else "RED" if actual else "GREEN"
                )
                rows.append((label, expected, actual, verdict))
                print(f"{label} {verdict} n={len(actual)} actual={sorted(actual)}")
            finally:
                for restore_key, path in SOURCES.items():
                    write(path, originals[restore_key])
    finally:
        for restore_key, path in SOURCES.items():
            write(path, originals[restore_key])

    restore_code, _ = build()
    restore_run, restore_output = run_all() if restore_code == 0 else (1, "")
    _, restore_output_2 = run_all() if restore_code == 0 else (1, "")
    restore_reds = reds(restore_output) & reds(restore_output_2)
    baseline_ok = (
        restore_code == 0
        and restore_run == 0
        and not restore_reds
        and "Total: 184" in restore_output
    )
    print(f"RESTORE build={restore_code} run={restore_run} baseline_ok={baseline_ok}")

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
