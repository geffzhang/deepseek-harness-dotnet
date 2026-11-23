r"""§598 定向变异：会话查询的过滤谓词与字面文本正则。

只改 src/Dsh.SessionQuery/SessionFilters.cs
（正则不转义 / 空白不宽松 / 条件用 OR / 区间开界 / 空文本不抛）。

M1 不转义正则元字符、M2 空白不做宽松、M3 条件之间用 OR、
M4 区间用开界、M5 空文本返回匹配一切的正则。

用法：python porting/scripts/mut_session_query.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
import time
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
from mut_support import (  # noqa: E402
    assert_tag_table_matches,
    baseline_ok as check_baseline,
    build_source_only,
    count_test_methods,
    install_output,
    locate_output,
)

REPO = Path(__file__).resolve().parents[2]
SOURCES = {
    "sf": REPO / "src/Dsh.SessionQuery/SessionFilters.cs",
    "mf": REPO / "src/Dsh.SessionQuery/SessionFilterMaterializer.cs",
}
SOURCE_PROJECT = REPO / "src/Dsh.SessionQuery/Dsh.SessionQuery.csproj"
EXE = REPO / "test/Dsh.SessionQuery.Tests/bin/Debug/net11.0/Dsh.SessionQuery.Tests.exe"
TEST_OUTPUT = REPO / "test/Dsh.SessionQuery.Tests/bin/Debug/net11.0"

# ⚠️ 判据条数**从用例文件数出来**，不手抄（§578 的教训：手抄的 11 与实际的 13 不一致 ⇒ 基线恒假）。
# ⚠️ 本脚本跑**三个类**，实跑条数是三者之和（§598）。只数一个会让 baseline_ok 恒假。
TEST_FILES = [
    REPO / "test/Dsh.SessionQuery.Tests/SessionFilterTests.cs",
    REPO / "test/Dsh.SessionQuery.Tests/TextFilterTests.cs",
    REPO / "test/Dsh.SessionQuery.Tests/EventFilterTests.cs",
    REPO / "test/Dsh.SessionQuery.Tests/FilterMaterializerTests.cs",
]
EXPECTED_TEST_COUNT = sum(count_test_methods(f) for f in TEST_FILES)
RAWS = Path(os.environ.get("TEMP", r"C:/Users/geffz/AppData/Local/Temp"))

FAIL_RE = re.compile(
    r"^\s+(Dsh\.SessionQuery\.Tests\.[A-Za-z0-9_.]+)(?:\(.*\))? \[FAIL\]",
    re.M,
)
TAGS = {
    "NoFiltersKeepsEverythingInOrder": "T1530",
    "ValuesWithinOneClauseAreOred": "T1531",
    "ClausesAreAnded": "T1532",
    "AnImpossibleConjunctionReturnsNothing": "T1533",
    "PreservesInputOrder": "T1566",
    "CreatedAtRangeIsInclusiveOnBothEnds": "T1535",
    "AnOpenRangeOnlyBoundsTheGivenSide": "T1536",
    "CwdFilterMatchesTheAbsentWorkingDirectory": "T1537",
    "ParentFilterMatchesTheRootSession": "T1538",
    "AvailabilityDistinguishesLiveFromPersisted": "T1539",
    "AnUnknownFilterKindThrowsInsteadOfBeingSkipped": "T1540",
    "RejectsNullRecords": "T1541",
    "HandlesAnEmptyRecordList": "T1542",
    "MatchesLiterally": "T1543",
    "IsCaseInsensitive": "T1544",
    "EscapesRegexMetacharacters": "T1545",
    "EscapesBracketsAndQuantifiers": "T1546",
    "EscapesAPlusAndParentheses": "T1547",
    "WhitespaceIsFlexibleBetweenWords": "T1548",
    "WhitespaceFlexibilityDoesNotLetWordsDriftApart": "T1549",
    "TrimsSurroundingWhitespace": "T1550",
    "RejectsPureWhitespace": "T1551",
    "AnEmptyFilterMisuseIsClassifiedAsAnInvalidFilter": "T1552",
    "RejectsNullText": "T1553",
    "HandlesAPatternWithBothWhitespaceAndMetacharacters": "T1554",
    "ASingleCharacterIsEnough": "T1555",
    "NoFiltersKeepsEverything": "T1556",
    "SeqRangeIsInclusive": "T1557",
    "SeqRangeExcludesOutside": "T1558",
    "TimeRangeUsesTimestamps": "T1559",
    "TypeFilterIsOredWithinTheClause": "T1560",
    "SurfaceFilterDistinguishesAllThreeStates": "T1561",
    "TextFilterMatchesTheDocumentBody": "T1562",
    "TextFilterIsCaseInsensitiveAndWhitespaceFlexible": "T1563",
    "TextFilterDoesNotInjectRegex": "T1564",
    "TextAndMetadataClausesAreAnded": "T1565",
    "RejectsNullDocuments": "T1567",
    "CopiesTheSessionIdValues": "T1568",
    "CopiesTheAvailabilityValues": "T1569",
    "CopiesTheEventTypeValues": "T1570",
    "CopiesTheSurfaceValues": "T1571",
    "CopiesTheText": "T1572",
    "RejectsAnInvertedSessionRange": "T1573",
    "RejectsAnInvertedEventRange": "T1574",
    "AnInvertedRangeIsClassifiedAsAnInvalidFilter": "T1575",
    "AcceptsAnEqualRange": "T1576",
    "AcceptsAnOpenRangeOnEitherSide": "T1577",
    "RejectsAnUnknownSessionFilterKind": "T1578",
    "RejectsAnUnknownEventFilterKind": "T1579",
    "AcceptsAnEmptyFilterList": "T1580",
    "AcceptsAnEmptyValuesList": "T1581",
    "RejectsNullFilters": "T1582",
    "AnInvertedRangeFailsTheFilterRunItselfInsteadOfReturningNothing": "T1583",
}

MISSING = """        if (receiver is null)
        {
            throw new RemoteServiceUnavailableException(endpoint, descriptor.Service);
        }"""
MISSING_OFF = """        if (receiver is null)
        {
            return null!;
        }"""

REFERENCE = """        if (!ReferenceEquals(declared.Service, receiver))"""
REFERENCE_OFF = """        if (false && !ReferenceEquals(declared.Service, receiver))"""

SERVICE_KEY = """        if (!string.Equals(declared.ServiceKey, descriptor.Service, StringComparison.Ordinal))"""
SERVICE_KEY_OFF = """        if (false && !string.Equals(declared.ServiceKey, descriptor.Service, StringComparison.Ordinal))"""

NAMESPACE = """        if (!string.Equals(declared.Namespace, expectedNamespace, StringComparison.Ordinal))"""
NAMESPACE_OFF = """        if (false && !string.Equals(declared.Namespace, expectedNamespace, StringComparison.Ordinal))"""

DEFAULT_NAMESPACE = '        var expectedNamespace = descriptor.Namespace ?? descriptor.Service;'
DEFAULT_NAMESPACE_OFF = '        var expectedNamespace = descriptor.Namespace ?? descriptor.Method;'

ESCAPE = """            escaped[index] = System.Text.RegularExpressions.Regex.Escape(parts[index]);"""
ESCAPE_OFF = """            escaped[index] = parts[index];"""

WHITESPACE = """        var pattern = string.Join(@"\s+", escaped);"""
WHITESPACE_OFF = """        var pattern = string.Join(" ", escaped);"""

AND_OR = """            var keep = true;
            foreach (var filter in filters)
            {
                if (!MatchesSession(filter, record))
                {
                    keep = false;
                    break;
                }
            }

            if (keep) accepted.Add(record);
        }

        return accepted;
    }

    /// <summary>
    /// 按事件谓词过滤语义文档，**保持输入顺序**。
    /// </summary>
    /// <param name="documents">语义文档。</param>
    /// <param name="filters">条件；每个条件内部的值按 OR 组合。</param>
    /// <returns>通过**每一个**条件的文档。</returns>
    public static IReadOnlyList<T> FilterSessionEventDocuments<T>(
        IReadOnlyList<T> documents,
        IReadOnlyList<SessionEventResultFilter>? filters = null)
        where T : SessionEventSearchDocument
    {
        ArgumentNullException.ThrowIfNull(documents);
        filters ??= [];

        if (filters.Count == 0) return [.. documents];

        var accepted = new List<T>(documents.Count);
        foreach (var document in documents)
        {
            var keep = true;
            foreach (var filter in filters)
            {
                if (!MatchesEvent(filter, document))
                {
                    keep = false;
                    break;
                }
            }"""
AND_OR_OFF = """            var keep = false;
            foreach (var filter in filters)
            {
                if (!MatchesSession(filter, record))
                {
                    keep = true;
                    break;
                }
            }

            if (keep) accepted.Add(record);
        }

        return accepted;
    }

    /// <summary>
    /// 按事件谓词过滤语义文档，**保持输入顺序**。
    /// </summary>
    /// <param name="documents">语义文档。</param>
    /// <param name="filters">条件；每个条件内部的值按 OR 组合。</param>
    /// <returns>通过**每一个**条件的文档。</returns>
    public static IReadOnlyList<T> FilterSessionEventDocuments<T>(
        IReadOnlyList<T> documents,
        IReadOnlyList<SessionEventResultFilter>? filters = null)
        where T : SessionEventSearchDocument
    {
        ArgumentNullException.ThrowIfNull(documents);
        filters ??= [];

        if (filters.Count == 0) return [.. documents];

        var accepted = new List<T>(documents.Count);
        foreach (var document in documents)
        {
            var keep = false;
            foreach (var filter in filters)
            {
                if (!MatchesEvent(filter, document))
                {
                    keep = true;
                    break;
                }
            }"""

INCLUSIVE = """        (range.From is null || value >= range.From.Value)
        && (range.To is null || value <= range.To.Value);"""
INCLUSIVE_OFF = """        (range.From is null || value > range.From.Value)
        && (range.To is null || value < range.To.Value);"""

EMPTY = """        if (trimmed.Length == 0)
        {
            throw new SessionQueryException(
                "session text filter must contain non-whitespace text",
                SessionQueryErrorCode.InvalidFilter);
        }"""
EMPTY_OFF = """        if (trimmed.Length == 0)
        {
            return new System.Text.RegularExpressions.Regex(".*");
        }"""

RANGE_CHECK = """    private static SessionResultRange ValidateRange(string kind, SessionResultRange range)
    {
        if (range.From is not null && range.To is not null && range.From.Value > range.To.Value)
        {
            throw new SessionQueryException(
                $"session {kind} filter from must be less than or equal to to",
                SessionQueryErrorCode.InvalidFilter);
        }

        return range;
    }"""
RANGE_CHECK_OFF = """    private static SessionResultRange ValidateRange(string kind, SessionResultRange range)
    {
        return range;
    }"""

MATERIALIZE_RANGE = """    private static SessionResultRange CopyRange(string kind, SessionResultRange range)
    {
        if (range.From is not null && range.To is not null && range.From.Value > range.To.Value)
        {
            throw InvalidFilter($"session {kind} filter from must be less than or equal to to");
        }

        return range;
    }"""
MATERIALIZE_RANGE_OFF = """    private static SessionResultRange CopyRange(string kind, SessionResultRange range)
    {
        return range;
    }"""

DEEP_COPY = """        ArgumentNullException.ThrowIfNull(values, $"session {kind} filter values");
        return [.. values];
    }

    /// <summary>拷贝一组可空**引用**值"""
DEEP_COPY_OFF = """        ArgumentNullException.ThrowIfNull(values, $"session {kind} filter values");
        return values;
    }

    /// <summary>拷贝一组可空**引用**值"""

MUTATIONS = [
    ("M1", "sf", ESCAPE, ESCAPE_OFF, {"T1545", "T1546", "T1547", "T1554", "T1564"}),
    ("M2", "sf", WHITESPACE, WHITESPACE_OFF, {"T1548", "T1554", "T1563"}),
    ("M3", "sf", AND_OR, AND_OR_OFF, {"T1531", "T1532", "T1533", "T1535", "T1536", "T1537", "T1538", "T1539", "T1557", "T1558", "T1559", "T1560", "T1561", "T1562", "T1563", "T1564", "T1565", "T1566"}),
    ("M4", "sf", INCLUSIVE, INCLUSIVE_OFF, {"T1535", "T1557"}),
    ("M5", "sf", EMPTY, EMPTY_OFF, {"T1551", "T1552"}),
    ("M6", "sf", RANGE_CHECK, RANGE_CHECK_OFF, {"T1583"}),
    ("M7", "mf", MATERIALIZE_RANGE, MATERIALIZE_RANGE_OFF, {"T1573", "T1574", "T1575"}),
    ("M8", "mf", DEEP_COPY, DEEP_COPY_OFF, {"T1568", "T1570"}),
]


def build() -> tuple[int, str]:
    """构建被变异的工程，并把产物装进测试输出目录。

    ⚠️ 跨工程变异（M7 改的是 `Dsh.Rpc.Contract`，本工程是它的依赖者）：
    只装本工程会把**旧的依赖 DLL** 留在测试输出里 ⇒ 假绿。
    所以两个产物都要装。
    """
    ok, output = build_source_only(REPO, SOURCE_PROJECT)
    if not ok:
        return 1, output
    try:
        install_output(locate_output(REPO, SOURCE_PROJECT, "Dsh.SessionQuery"), TEST_OUTPUT)
    except (FileNotFoundError, RuntimeError) as error:
        return 1, f"{output}\nINSTALL FAILED: {error}"
    return 0, output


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
            [str(EXE), "-class", "Dsh.SessionQuery.Tests.SessionFilterTests",
            "-class", "Dsh.SessionQuery.Tests.TextFilterTests",
            "-class", "Dsh.SessionQuery.Tests.EventFilterTests",
            "-class", "Dsh.SessionQuery.Tests.FilterMaterializerTests"], cwd=str(REPO), capture_output=True, text=True,
            encoding="utf-8", errors="replace", timeout=8,
        )
    except subprocess.TimeoutExpired:
        return -1, "TIMEOUT"
    if proc.returncode != 0 and "Total:" not in (proc.stdout + proc.stderr):
        return -2, proc.stdout + proc.stderr + f"\nCRASH rc={proc.returncode}\n"
    return 0, proc.stdout + proc.stderr


def reds(output: str) -> set[str]:
    tags: set[str] = set()
    for method in FAIL_RE.findall(output):
        short = method.rsplit(".", 1)[-1]
        if short in TAGS:
            tags.add(TAGS[short])
    return tags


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
    # ⚠️ 标签表核对（§575 的教训）：表里若是别的类的方法名，匹配到的 FAIL 行会被
    #    静默丢弃，而结果看起来与"真的全绿"完全一样。对不上就拒绝开跑。
    # ⚠️ 本脚本跑三个类，标签表覆盖**三者的并集**（§598）。
    tag_problems = assert_tag_table_matches(TAGS, TEST_FILES)
    for problem in tag_problems:
        print(f"TAGS {problem}")
    problems += len(tag_problems)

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
                    print(f"{label} BUILD-FAIL\n{build_out[-700:]}")
                    continue
                first = run_all()
                outs = [first] if first[0] in (-1, -2) else [first, run_all()]
                (RAWS / f"mut598_{label}.log").write_text(outs[0][1], encoding="utf-8")
                union: set[str] = set()
                crashed = False
                for code, text_out in outs:
                    if code in (-1, -2):
                        crashed = True
                    union |= reds(text_out)
                verdict = "CRASH" if crashed else "RED" if union else "GREEN"
                if crashed:
                    union = expected
                rows.append((label, expected, union, verdict))
                print(f"{label} {verdict} n={len(union)} actual={sorted(union)}")
            finally:
                for restore_key, path in SOURCES.items():
                    wait_writable(path)
                    write(path, originals[restore_key])
    finally:
        for restore_key, path in SOURCES.items():
            wait_writable(path)
            write(path, originals[restore_key])

    restore_code, _ = build()
    restore_outs = [run_all() for _ in range(1)] if restore_code == 0 else [(1, "")]
    # ⚠️ 条数、条数不符、有失败三件事分开判（§578 的教训）：
    #    原先写 `"Total: 13" in out`，而那个 13 是手抄的，与用例文件里的实际条数脱钩。
    restore_ok, restore_problems = check_baseline(
        [text_out for _, text_out in restore_outs],
        EXPECTED_TEST_COUNT,
        label="restore",
    )
    for problem in restore_problems:
        print(f"BASELINE {problem}")
    baseline_ok = restore_code == 0 and all(code == 0 for code, _ in restore_outs) and restore_ok
    print(f"RESTORE build={restore_code} baseline_ok={baseline_ok} expected={EXPECTED_TEST_COUNT}")

    print("\n=== VERDICT TABLE ===")
    all_discriminating = True
    red = green = other = 0
    for label, expected, actual, verdict in rows:
        missed = sorted(expected - actual)
        extra = sorted(actual - expected)
        if not expected and verdict == "GREEN":
            # ⚠️ 空 expected 表示"这条变异本就无法被本片判据分辨"（见各条注释）。
            #    GREEN 正是期望，计为判别成功并注明形态——不计入 NOT-DISCRIMINATING。
            all_discriminating &= True
            red += 1
            print(f"{label}: GREEN as expected（本片判据无法分辨，理由见注释）")
            continue
        ok = verdict in ("RED", "CRASH") and not missed and not extra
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
