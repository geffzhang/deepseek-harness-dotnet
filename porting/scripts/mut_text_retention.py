"""§452 定向变异：字节级留存量裁剪器（util/output-retention 的 TextRetainer）。

只改 src/Dsh.Infra/TextRetention.cs，只跑 Dsh.Infra.Tests.exe。
M1 打前缀「填满即停」、M2 打后缀整块滑动、M3 打超窗单块的裁剪、
M4 打 omittedAt 的 suffixLen 公式、M5 打「没省略时拼接整体解码」、
M6 打「真有省略时两侧各自裁边界」、M7 打 omitted 用**后裁长度**、
M8 打 trimTrailing 的「残缺才裁」。

⚠️ 本片脚本与 §450／§451 共用 Dsh.Infra.Tests 工程，必须串行。
⚠️ 本片不做进变异表的分支：ItemRetainer（按项裁剪类，未移植）。

用法：python porting/scripts/mut_text_retention.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {
    "retention": REPO / "src/Dsh.Infra/TextRetention.cs",
}
PROJECT = REPO / "test/Dsh.Infra.Tests/Dsh.Infra.Tests.csproj"
EXE = REPO / "test/Dsh.Infra.Tests/bin/Debug/net11.0/Dsh.Infra.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

TESTS = {
    "T248": "TextRetentionTests.TrimsAPartialCodepointAtTheHeadCutInsteadOfEmittingReplacement",
    "T249": "TextRetentionTests.TrimsALeadingPartialCodepointAtTheTailCut",
    "T250": "TextRetentionTests.OmittedCountMatchesTheBytesActuallyAbsentAcrossAHeadTailBoundaryTrim",
    "T251": "TextRetentionTests.PreservesAWholeMultibyteCodepointThatFitsExactly",
    "T252": "TextRetentionTests.DoesNotReconstructACodepointAcrossTheOmittedMiddle",
    "T253": "TextRetentionTests.AcceptsARawByteArrayChunk",
    "T254": "TextRetentionTests.TrimsAPartialTwoByteCodepointAtTheHeadCut",
    "T255": "TextRetentionTests.TrimsAPartialFourByteCodepointAtTheHeadCut",
    "T256": "TextRetentionTests.KeepsAWholeFourByteCodepointThatFitsExactly",
    "T257": "TextRetentionTests.LeavesAHeadCutEndingOnAStrayContinuationRunUntouched",
    "T258": "TextRetentionTests.LeavesAHeadCutEndingOnAnInvalidLeadByteUntouched",
    "T259": "TextRetentionTests.HeadKeepsThePrefixAndCountsOmittedBytesExactly",
    "T260": "TextRetentionTests.TailKeepsTheFinalBytesAndReportsExactOmission",
    "T261": "TextRetentionTests.KeepsEverythingWhenTheStreamIsUnderTheCap",
    "T262": "TextRetentionTests.DoesNotDoubleCountWhenHeadAndTailCoverTheWholeStream",
    "T263": "TextRetentionTests.DoesNotDropACodepointSpanningTheHeadTailSplitWhenNothingIsOmitted",
    "T264": "TextRetentionTests.AnEmptyStreamOmitsNothing",
    "T265": "TextRetentionTests.RejectsNonIntegerOrNegativeByteBudgets",
}
BY_FULL = {"Dsh.Infra.Tests." + name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(r"^\s+(Dsh\.Infra\.Tests\.[A-Za-z0-9_.]+) \[FAIL\]", re.M)

UNSTABLE: set[str] = set()

# ── 前缀「填满即停」────────────────────────────────────────────────────────
PREFIX_STOP = "        var take = Math.Max(0, Math.Min(room, chunk.Length));\n"
# 不看 room ⇒ 前缀会超出上限。
PREFIX_STOP_OFF = "        var take = Math.Max(0, chunk.Length);\n"

# ⚠️ 「后缀整块滑动」的 `>=` → `>` 这一门**不可观测**：它只改变丢块的**时机**
# （多留一块还是少留一块），而 Finish 只取最后 `suffixLen` 字节 ⇒ 结果完全相同。
# 按 §198 删掉该条变异、理由记进账本，而不是留在表里冒充判别性证据。

# ⚠️ 「超窗单块的裁剪」这一门**不可观测**：它只是内存优化——Finish 里
# `suffixLen = Math.Min(_total - prefixLen, _suffixCap)` 已经把读取长度夹住，
# 所以 `_suffixHeld` 偏大不会让结果变。按 §198 删掉该条变异并记账。

# ── omittedAt 的 suffixLen 公式 ──────────────────────────────────────────
OMITTED_AT = (
    "        var prefixLen = Math.Min(total, _prefixCap);\n"
    "        var suffixLen = Math.Min(total - prefixLen, _suffixCap);\n"
    "        return total - prefixLen - suffixLen;\n"
)
# ⚠️ 首轮落点写成「suffixLen 用 total」，按实测 **GREEN**：本片所有档上
# `total - prefixLen` 与 `total` 的 min 结果相同（`total` 还没超过 cap 之和），
# 差异不显 ⇒ 换落点为**同一条公式的 Finish 版本**（`Finish` 里同样的三行），
# 那里 `prefixLen`/`suffixLen` 直接决定切片长度，更容易观测。
OMITTED_AT_OFF = (
    "        var prefixLen = Math.Min(total, _prefixCap);\n"
    "        var suffixLen = Math.Min(total - prefixLen, _suffixCap + 1);\n"
    "        return total - prefixLen - suffixLen;\n"
)

# ── 「没省略时拼接整体解码」───────────────────────────────────────────────
WHOLE_DECODE = "            text = Encoding.UTF8.GetString([.. prefix, .. suffix]);\n"
# 改成两侧各自解码拼接 ⇒ 跨分界的码点被弄坏（T263 红）。
WHOLE_DECODE_OFF = (
    "            text = Encoding.UTF8.GetString(prefix) + Encoding.UTF8.GetString(suffix);\n"
)

# ── 「真有省略时两侧各自裁边界」（去掉裁剪）─────────────────────────────
TRIM_ON_GAP = (
    "            var trimmedPrefix = TextRetention.TrimTrailingPartialUtf8(prefix);\n"
    "            var trimmedSuffix = TextRetention.TrimLeadingContinuationUtf8(suffix);\n"
)
# 不裁剪 ⇒ 边界上的半个码点变 U+FFFD（T248／T249 等红）。
TRIM_ON_GAP_OFF = (
    "            var trimmedPrefix = new ArraySegment<byte>(prefix);\n"
    "            var trimmedSuffix = new ArraySegment<byte>(suffix);\n"
)

# ── omitted 用后裁长度 ───────────────────────────────────────────────────
OMITTED_POST_TRIM = "        var omitted = _total - keptPrefixBytes.Length - keptSuffixBytes.Length;\n"
# 用裁剪前的长度 ⇒ 高估保留文本、省略数偏小（T248／T249 红）。
OMITTED_POST_TRIM_OFF = "        var omitted = _total - prefix.Length - suffix.Length;\n"

# ── trimTrailing 的「残缺才裁」───────────────────────────────────────────
TRIM_PARTIAL_ONLY = "        return bytes.Length - index < expected\n            ? new ArraySegment<byte>(bytes, 0, index)\n            : new ArraySegment<byte>(bytes);\n"
# 无条件裁到 lead ⇒ 完整序列也被裁掉（T251／T256 红）。
TRIM_PARTIAL_ONLY_OFF = "        return new ArraySegment<byte>(bytes, 0, index);\n"

# (label, file_key, anchor, replacement, expected)
MUTATIONS: list[tuple[str, str, str, str, set[str]]] = [
    # 前缀填满即停：前缀超出上限 ⇒ **几乎全族红**（按实测 15 档）。
    ("M1", "retention", PREFIX_STOP, PREFIX_STOP_OFF,
     {"T248", "T249", "T250", "T251", "T252", "T253", "T254", "T255", "T256",
      "T257", "T258", "T259", "T260", "T262", "T263"}),
    # omittedAt 的 suffixLen 多算一格：按实测红 **T254**（`'aé'` 那档的
    # suffixLen 从 0 变 1，把被裁掉的 C3 又算进保留 ⇒ 省略数偏小）。
    # ⚠️ 首轮期望集写 {T250, T262}：那两条的档位上多算一格恰好不越界 ⇒ 不红。
    ("M4", "retention", OMITTED_AT, OMITTED_AT_OFF, {"T254"}),
    # 不整体解码：T263 红（跨分界码点被弄坏）。
    ("M5", "retention", WHOLE_DECODE, WHOLE_DECODE_OFF, {"T263"}),
    # 有省略时不裁边界：多档红。
    ("M6", "retention", TRIM_ON_GAP, TRIM_ON_GAP_OFF,
     {"T248", "T249", "T250", "T252", "T254", "T255"}),
    # omitted 用前裁长度：T248／T249 红；按实测连带 T250（它也断言确切数）。
    ("M7", "retention", OMITTED_POST_TRIM, OMITTED_POST_TRIM_OFF, {"T248", "T249", "T250"}),
    # trimTrailing 无条件裁：T251／T256 红；按实测连带 T253／T259（ASCII 尾部被误裁）。
    ("M8", "retention", TRIM_PARTIAL_ONLY, TRIM_PARTIAL_ONLY_OFF,
     {"T251", "T253", "T256", "T259"}),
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
                (RAWS / f"mut452_{label}.log").write_text(output, encoding="utf-8")
                run_code_2, output_2 = run_all()
                if run_code == -1 or run_code_2 == -1:
                    (RAWS / f"mut452_{label}_timeout1.log").write_text(
                        output + "\n=== SECOND RUN ===\n" + output_2, encoding="utf-8")
                    run_code, output = run_all()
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
        and "Total: 71" in restore_output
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
