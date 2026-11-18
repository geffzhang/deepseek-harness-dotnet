r"""§476 定向变异：结果期 diff 与受保护改动诊断。

只改 src/Dsh.Tools/FsResultDiff.cs 与 FsDiagnostics.cs，只跑 Dsh.Tools.Tests.exe。

M1 上下文改 2、M2 恒定一张卡片（不按距分组）、M3 oldText 空时给空串而非 null、
M4 空文本切成一段空串、M5 不做 Myers（逐行比对）、M6 diffsFromMeta 不过滤空数组、
M7 不校验 newText 类型、M8 STALE_VERSION 不追加补救、M9 NOT_OBSERVED 保留原措辞、
M10 非 FsError 也包成 FsError。

用法：python porting/scripts/mut_fs_result_diff.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {
    "rd": REPO / "src/Dsh.Tools/FsResultDiff.cs",
    "dg": REPO / "src/Dsh.Tools/FsDiagnostics.cs",
}
PROJECT = REPO / "test/Dsh.Tools.Tests/Dsh.Tools.Tests.csproj"
EXE = REPO / "test/Dsh.Tools.Tests/bin/Debug/net11.0/Dsh.Tools.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

TESTS = {
    "T519": "FsResultDiffTests.ASingleLineChangeYieldsOneHunkWithContextOnBothSides",
    "T520": "FsResultDiffTests.AScatteredReplaceAllYieldsOneDiffPerHunk",
    "T521": "FsResultDiffTests.IdenticalTextYieldsNoHunks",
    "T522": "FsResultDiffTests.APureInsertionIntoEmptyContentReportsNullOldText",
    "T523": "FsResultDiffTests.APureDeletionOfTheWholeFileReportsEmptyNewText",
    "T524": "FsResultDiffTests.DropsTheNoNewlineMarkerFromANoTrailingNewlineChange",
    "T525": "FsResultDiffTests.UsesThreeSurroundingContextLines",
    "T526": "FsResultDiffTests.NarrowsAWellFormedDiffsPayload",
    "T527": "FsResultDiffTests.AcceptsADiffWhoseOldTextIsNull",
    "T528": "FsResultDiffTests.RejectsUndefinedNonObjectAndArrayMeta",
    "T529": "FsResultDiffTests.RejectsMissingEmptyAndNonArrayDiffs",
    "T530": "FsResultDiffTests.RejectsADiffsArrayContainingAMalformedEntry",
    "T531": "FsDiagnosticsTests.AppendsTheRereadRemedyToStaleVersion",
    "T532": "FsDiagnosticsTests.NormalizesPolicyAndProviderNotObservedFailures",
    "T533": "FsDiagnosticsTests.LeavesOtherCodesUntouched",
    "T534": "FsDiagnosticsTests.LeavesNonFsErrorValuesUntouched",
}
BY_FULL = {"Dsh.Tools.Tests." + name: tid for tid, name in TESTS.items()}
# ⚠️ 必须锚定 [FAIL]：同一份输出里还有 [SKIP]（§471 的教训）。
FAIL_RE = re.compile(
    r"^\s+(Dsh\.Tools\.Tests\.(?:FsResultDiffTests|FsDiagnosticsTests)\.[A-Za-z0-9_]+) \[FAIL\]",
    re.M,
)

# ── M1 上下文改 2 ─────────────────────────────────────────────────────────
CONTEXT = "    public const int DiffContext = 3;"
CONTEXT_OFF = "    public const int DiffContext = 2;"

# ── M2 不按距分组：两处改动之间永不因「间隔够远」而截断 ────────────────────
SPLIT = """                if (run > 2 * context)
                {
                    // 间隔够远 ⇒ 本 hunk 到此为止（含 context 行）。
                    end = end + context - 1;
                    break;
                }
"""
SPLIT_OFF = """                if (run > 2 * context && false)
                {
                    // 间隔够远 ⇒ 本 hunk 到此为止（含 context 行）。
                    end = end + context - 1;
                    break;
                }
"""

# ── M3 oldText 空时给空串而非 null ────────────────────────────────────────
OLD_NULL = """            diffs.Add(new FileDiff(
                path,
                oldPart.Count > 0 ? string.Join("\\n", oldPart) : null,
                string.Join("\\n", newPart)));"""
OLD_NULL_OFF = """            diffs.Add(new FileDiff(
                path,
                string.Join("\\n", oldPart),
                string.Join("\\n", newPart)));"""

# ── M4 空文本切成一段空串（而不是零段）─────────────────────────────────────
EMPTY_SPLIT = """        if (text.Length == 0)
        {
            return [];
        }
"""
EMPTY_SPLIT_OFF = """        if (text.Length == 0)
        {
            return [string.Empty];
        }
"""

# ── M5 不做 Myers：逐行比对（第 i 行对第 i 行）────────────────────────────
MYERS = """        var edits = MyersDiff(oldLines, newLines);"""
MYERS_OFF = """        var edits = NaiveByIndex(oldLines, newLines);"""

# ── M6 diffsFromMeta 不过滤空数组 ─────────────────────────────────────────
EMPTY_ARRAY = """        if (!map.TryGetValue("diffs", out var raw) || raw is not IReadOnlyList<object?> entries || entries.Count == 0)"""
EMPTY_ARRAY_OFF = """        if (!map.TryGetValue("diffs", out var raw) || raw is not IReadOnlyList<object?> entries)"""

# ── M7 不校验 newText 类型 ────────────────────────────────────────────────
NEW_TEXT_CHECK = """        if (!map.TryGetValue("newText", out var newRaw) || newRaw is not string newText)
        {
            return null;
        }"""
NEW_TEXT_CHECK_OFF = """        var newText = map.TryGetValue("newText", out var newRaw) ? newRaw?.ToString() ?? string.Empty : string.Empty;"""

# ── M8 STALE_VERSION 不追加补救 ───────────────────────────────────────────
STALE = '''            return new FsError(
                $"{fsError.Message} — re-read the file, then retry",
                fsError.Code,
                fsError);'''
STALE_OFF = '''            return new FsError(
                fsError.Message,
                fsError.Code,
                fsError);'''

# ── M9 NOT_OBSERVED 保留原措辞 ────────────────────────────────────────────
NOT_OBSERVED = '''            return new FsError(
                $"cannot modify \\"{displayPath}\\": file has not been read — read the file, then retry",
                fsError.Code,
                fsError);'''
NOT_OBSERVED_OFF = '''            return new FsError(
                fsError.Message,
                fsError.Code,
                fsError);'''

# ── M10 非 FsError 也包成 FsError ─────────────────────────────────────────
PASSTHROUGH = """        if (error is not FsError fsError)
        {
            return error;
        }"""
PASSTHROUGH_OFF = """        if (error is not FsError)
        {
            return new FsError(error?.ToString() ?? "unknown", "FS_IO_ERROR");
        }

        var fsError = (FsError)error!;"""

MUTATIONS = [
    ("M1", "rd", CONTEXT, CONTEXT_OFF, {"T519", "T525"}),
    ("M2", "rd", SPLIT, SPLIT_OFF, {"T520"}),
    ("M3", "rd", OLD_NULL, OLD_NULL_OFF, {"T522"}),
    ("M4", "rd", EMPTY_SPLIT, EMPTY_SPLIT_OFF, {"T522"}),
        # M5 的连带包括 T524（逐行比对把 <c>x</c>→<c>y</c> 的单行也标成删改对，
    # 不再是一个干净的「改一行」）——**连带如实补，不冒充独立证据**。
    ("M5", "rd", MYERS, MYERS_OFF, {"T519", "T520", "T524", "T525"}),
    ("M6", "rd", EMPTY_ARRAY, EMPTY_ARRAY_OFF, {"T529"}),
    ("M7", "rd", NEW_TEXT_CHECK, NEW_TEXT_CHECK_OFF, {"T530"}),
    ("M8", "dg", STALE, STALE_OFF, {"T531"}),
    ("M9", "dg", NOT_OBSERVED, NOT_OBSERVED_OFF, {"T532"}),
        # M10 只改「非 FsError」分支；T533 测的是「其它码的 FsError」，
    # 走不到那个分支 ⇒ 它绿得有理，不应算进期望。
    ("M10", "dg", PASSTHROUGH, PASSTHROUGH_OFF, {"T534"}),
]

NAIVE_HELPER = '''
    /// <summary>变异 M5 用：按索引逐行比对（不做 Myers）。</summary>
    private static List<Edit> NaiveByIndex(string[] oldLines, string[] newLines)
    {
        var edits = new List<Edit>();
        var shared = Math.Min(oldLines.Length, newLines.Length);
        for (var index = 0; index < shared; index++)
        {
            edits.Add(string.Equals(oldLines[index], newLines[index], StringComparison.Ordinal)
                ? new Edit(EditKind.Equal, index, index)
                : new Edit(EditKind.Delete, index, index));
        }

        for (var index = shared; index < oldLines.Length; index++)
        {
            edits.Add(new Edit(EditKind.Delete, index, shared));
        }

        for (var index = shared; index < newLines.Length; index++)
        {
            edits.Add(new Edit(EditKind.Insert, shared, index));
        }

        return edits;
    }

'''


def build() -> tuple[int, str]:
    proc = subprocess.run(
        ["dotnet", "build", str(PROJECT)], cwd=str(REPO), capture_output=True,
        text=True, encoding="utf-8", errors="replace",
    )
    return proc.returncode, proc.stdout + proc.stderr


def run_all() -> tuple[int, str]:
    try:
        proc = subprocess.run(
            [str(EXE)], cwd=str(REPO), capture_output=True, text=True,
            encoding="utf-8", errors="replace", timeout=300,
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
    path.write_bytes(raw.encode("utf-8"))


def main() -> int:
    # original_disk：磁盘上的真实内容，**恢复时必须写它**（不含 M5 辅助）。
    original_disk = {key: read(path) for key, path in SOURCES.items()}
    # originals：仅供变异替换用；M5 需要一个 NaiveByIndex 辅助才能编译。
    originals = dict(original_disk)
    originals["rd"] = originals["rd"].replace(
        "    private readonly record struct HunkRange(int Start, int End)",
        NAIVE_HELPER + "    private readonly record struct HunkRange(int Start, int End)",
        1,
    )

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
        # 先把带 NaiveByIndex 辅助的基线写盘（辅助本身在正常路径上不被调用）。
        write(SOURCES["rd"], originals["rd"])
        write(SOURCES["dg"], originals["dg"])
        build_code, build_out = build()
        if build_code != 0:
            print(f"BASELINE-WITH-HELPER BUILD-FAIL\n{build_out[-1500:]}")
            return 3

        for label, key, anchor, replacement, expected in mutations:
            write(SOURCES[key], originals[key].replace(anchor, replacement, 1))
            try:
                build_code, build_out = build()
                if build_code != 0:
                    rows.append((label, expected, set(), "BUILD-FAIL"))
                    print(f"{label} BUILD-FAIL\n{build_out[-1200:]}")
                    continue
                outs = [run_all() for _ in range(2)]
                (RAWS / f"mut476_{label}.log").write_text(outs[0][1], encoding="utf-8")
                actual = reds(outs[0][1]) & reds(outs[1][1])
                verdict = (
                    "TIMEOUT" if any(c == -1 for c, _ in outs)
                    else "RED" if actual else "GREEN"
                )
                rows.append((label, expected, actual, verdict))
                print(f"{label} {verdict} n={len(actual)} actual={sorted(actual)}")
            finally:
                for restore_key, path in SOURCES.items():
                    write(path, original_disk[restore_key])
    finally:
        for restore_key, path in SOURCES.items():
            write(path, original_disk[restore_key])

    restore_code, _ = build()
    restore_outs = [run_all() for _ in range(2)] if restore_code == 0 else [(1, "")]
    baseline_ok = (
        restore_code == 0
        and all(code == 0 for code, _ in restore_outs)
        and all("Total: 476" in out for _, out in restore_outs)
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
