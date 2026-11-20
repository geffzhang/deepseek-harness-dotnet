r"""§514 定向变异：工具结果裁剪（ToolResultPrune config + transform）。

只改 src/Dsh.Tools/ToolResultPrune{Config,Transform}.cs，只跑 Dsh.Tools.Tests.exe 的目标类。

M1 配置码点计数按 UTF-16（emoji 算 2）、M2 未知键不拒、M3 threshold 正数检查去掉、
M4 head 非负检查去掉、M5 输出预算组合界去掉、M6 预算内不跳过（恒裁剪）、
M7 tail 不算入 removedEnd、M8 非文本块被丢、M9 marker 不插入、
M10 空文本块也 push、M11 measure 用 UTF-16 长度（emoji 算 2）。

用法：python porting/scripts/mut_tool_result_prune.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
import time
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {
    "cfg": REPO / "src/Dsh.Tools/ToolResultPruneConfig.cs",
    "tx": REPO / "src/Dsh.Tools/ToolResultPruneTransform.cs",
}
PROJECT = REPO / "test/Dsh.Tools.Tests/Dsh.Tools.Tests.csproj"
EXE = REPO / "test/Dsh.Tools.Tests/bin/Debug/net11.0/Dsh.Tools.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C:/Users/geffz/AppData/Local/Temp"))

TESTS = {
    "T903": "ToolResultPruneTests.ResolvesDetachedBudgetsAndPartialOverrides",
    "T904": "ToolResultPruneTests.RejectsStaleKeysInvalidScalarsAndAnOutputBudgetAboveThreshold",
    "T905": "ToolResultPruneTests.CodePointLengthCountsEmojiAsOne",
    "T906": "ToolResultPruneTests.MeasuresTextCodePointsOnlyAndSkipsContentWithinThreshold",
    "T907": "ToolResultPruneTests.KeepsConfiguredHeadAndTailWithoutSplittingSurrogatePairs",
    "T908": "ToolResultPruneTests.PreservesNonTextBlocksAndTheirRelativeOrdering",
    "T909": "ToolResultPruneTests.SupportsZeroSizedHeadAndTailWhileStillShrinking",
}
BY_FULL = {"Dsh.Tools.Tests." + name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(
    r"^\s+(Dsh\.Tools\.Tests\.ToolResultPruneTests\.[A-Za-z0-9_]+)(?:\(.*\))? \[FAIL\]",
    re.M,
)

PAIR_SKIP = "                i += 1; // 高低代理合起来是一个码点。"

# ── M1 配置码点计数按 UTF-16 ───────────────────────────────────────
CFG_PAIR = "            if (text[i] is >= (char)0xd800 and <= (char)0xdbff"
CFG_PAIR_OFF = "            if (false && text[i] is >= (char)0xd800 and <= (char)0xdbff"

# ── M2 未知键不拒 ──────────────────────────────────────────────────
UNKNOWN_KEY = "            if (!ConfigKeys.Contains(key))"
UNKNOWN_KEY_OFF = "            if (key.Length < 0)"

# ── M3 threshold 正数检查去掉 ─────────────────────────────────────
THRESHOLD_CHECK = '        AssertPositiveInteger("thresholdChars", threshold);'
THRESHOLD_CHECK_OFF = "        _ = threshold;"

# ── M4 head 非负检查去掉 ──────────────────────────────────────────
HEAD_CHECK = '        AssertNonNegativeInteger("headChars", head);'
HEAD_CHECK_OFF = "        _ = head;"

# ── M5 输出预算组合界去掉 ─────────────────────────────────────────
EMITTED_BOUND = "        if (emitted > threshold)"
EMITTED_BOUND_OFF = "        if (emitted < 0)"

# ── M6 预算内不跳过 ───────────────────────────────────────────────
WITHIN_BUDGET = "        if (totalChars <= budgets.ThresholdChars)"
WITHIN_BUDGET_OFF = "        if (totalChars < 0)"

# ── M7 tail 不算入 removedEnd ─────────────────────────────────────
REMOVED_END = "        var removedEnd = totalChars - budgets.TailChars;"
REMOVED_END_OFF = "        var removedEnd = totalChars;"

# ── M8 非文本块被丢 ───────────────────────────────────────────────
NON_TEXT = """            if (block is not TextBlock textBlock)
            {
                pruned.Add(block);
                continue;
            }
"""
NON_TEXT_OFF = """            if (block is not TextBlock textBlock)
            {
                continue;
            }
            if (textBlock is null)
            {
                continue;
            }
"""

# ── M9 marker 不插入 ──────────────────────────────────────────────
MARKER = "            var marker = intersectsRemoved && !markerInserted ? ToolResultPruneConfig.PruneMarker : string.Empty;"
MARKER_OFF = "            var marker = string.Empty;"

# ── M10 空文本块也 push ───────────────────────────────────────────
EMPTY_PUSH = "            if (text.Length > 0)"
EMPTY_PUSH_OFF = "            if (text.Length >= 0)"

# ── M11 measure 用 UTF-16 长度 ────────────────────────────────────
MEASURE = "                chars += ToolResultPruneConfig.CodePointLength(text.Text);"
MEASURE_OFF = "                chars += text.Text.Length;"

MUTATIONS = [
    ("M1", "cfg", CFG_PAIR, CFG_PAIR_OFF, {"T905", "T906", "T907"}),
    ("M2", "cfg", UNKNOWN_KEY, UNKNOWN_KEY_OFF, {"T904"}),
    ("M3", "cfg", THRESHOLD_CHECK, THRESHOLD_CHECK_OFF, {"T904"}),
    ("M4", "cfg", HEAD_CHECK, HEAD_CHECK_OFF, {"T904"}),
    ("M5", "cfg", EMITTED_BOUND, EMITTED_BOUND_OFF, {"T904"}),
    ("M6", "tx", WITHIN_BUDGET, WITHIN_BUDGET_OFF, {"T906"}),
    ("M7", "tx", REMOVED_END, REMOVED_END_OFF, {"T907", "T908"}),
    ("M8", "tx", NON_TEXT, NON_TEXT_OFF, {"T908"}),
    ("M9", "tx", MARKER, MARKER_OFF, {"T907", "T908", "T909"}),
    ("M10", "tx", EMPTY_PUSH, EMPTY_PUSH_OFF, {"T908"}),
    ("M11", "tx", MEASURE, MEASURE_OFF, {"T906", "T907"}),
]


def build() -> tuple[int, str]:
    proc = subprocess.run(
        ["dotnet", "build", str(PROJECT), "--no-restore"], cwd=str(REPO), capture_output=True,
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
            [str(EXE), "-class", "Dsh.Tools.Tests.ToolResultPruneTests"],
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
                (RAWS / f"mut514_{label}.log").write_text(outs[0][1], encoding="utf-8")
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
        and all("Total: 7" in out for _, out in restore_outs)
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
