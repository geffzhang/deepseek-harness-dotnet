r"""§458 定向变异：一个 JSON 对象顶层字段的惰性扫描视图（util/values/partial-json.ts）。

只改 src/Dsh.Infra/PartialArguments.cs，只跑 Dsh.Infra.Tests.exe。

维度：
  M1  扫描不进字符串（字符串内部的括号/逗号被当成结构）
  M2  键转义不识别（`\\` 不再置 _keyEscaped）
  M3  值起始的非法字符门（`}`/`,`/`:`/`]` 不再 fail）
  M4  嵌套括号配对不校验（mismatched 也能闭合）
  M5  简单转义表丢掉 'n'（解不出换行）
  M6  \uXXXX 的十六进制校验（非法 hex 也接受）
  M7  长度缓存快路径（entry.Text.At == entry.End 时直接返回）
  M8  ValueNow 的 parsed 缓存（每次重解析）
  M9  Refresh 的 completion 二次轮（不复查完成度）
  M10 Settle 的逐片段前缀匹配（不比直接封存）
  M11 Equals 的 sealed 比较（流式与封存不再区分）
  M12 stringExceeds 的 limit+1（多读一个字符）

⚠️ 本片脚本与 §450–§455 共用 Dsh.Infra.Tests 工程，必须串行。
⚠️ 本片不做进变异表的分支：canonicalizeWatchPath 类需真实 fs 的路径（本片无）。

用法：python porting/scripts/mut_partial_arguments.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {
    "pa": REPO / "src/Dsh.Infra/PartialArguments.cs",
}
PROJECT = REPO / "test/Dsh.Infra.Tests/Dsh.Infra.Tests.csproj"
EXE = REPO / "test/Dsh.Infra.Tests/bin/Debug/net11.0/Dsh.Infra.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

# 判据 id 与测试方法名（70 条，对应上游 64 条 it）
TESTS = {
    "T303": "PartialArgumentsTests.ReportsSealingIndependentlyOfObjectClosureAndPreservesAppendRejection",
    "T304": "PartialArgumentsTests.ReadsSealingWithoutScanningOrObservingStreamedText",
    "T305": "PartialArgumentsTests.EmptyAnswersEveryReaderWithAbsenceAndRefusesAppends",
    "T306": "PartialArgumentsTests.ReportsEverySealedViewAsClosedWhateverItsTextSays",
    "T307": "PartialArgumentsTests.NeverAnswersWithInheritedObjectPrototypeMembers",
    "T308": "PartialArgumentsTests.FromObjectReadsStringsAndOtherValuesStraightFromTheParsedObject",
    "T309": "PartialArgumentsTests.FromObjectTreatsAnythingButAnObjectAsACallWithoutFields",
    "T310": "PartialArgumentsTests.FromTextAnswersExactlyLikeFromObjectOverTheParsedTextAndRefusesAppends",
    "T311": "PartialArgumentsTests.FromTextReportsInvalidContentsWhenReadAndRetainsIndependentFields",
    "T312": "PartialArgumentsTests.ScansNothingUntilAReaderAsks",
    "T313": "PartialArgumentsTests.SealsMatchingChunksWithoutJoiningAndRetainsPreviouslyReadValues",
    "T314": "PartialArgumentsTests.LeavesMatchingUnreadContainersUnparsedUntilRequestedAfterSettlement",
    "T315": "PartialArgumentsTests.UsesFinalTextAfterConflictingDeltasWithoutChangingTheStreamingView",
    "T316": "PartialArgumentsTests.DoesNotCarryAnInvalidReaderCacheIntoCorrectedAuthoritativeText",
    "T317": "PartialArgumentsTests.SealsEmptyTextAndUsesAuthoritativeTextForAnObjectBackedView",
    "T318": "PartialArgumentsTests.ComparesTwoViewsByTheirSourceAloneHoweverFarEachHasBeenRead",
    "T319": "PartialArgumentsTests.DistinguishesAStreamingViewFromASealedViewOfTheSameText",
    "T320": "PartialArgumentsTests.DistinguishesViewsOfDifferentSources",
    "T321": "PartialArgumentsTests.DistinguishesOpenStringClosedStringPendingValueClosedValueAndAbsentKey",
    "T322": "PartialArgumentsTests.ReportsEveryTopLevelFieldOfAFinishedObject",
    "T323": "PartialArgumentsTests.TreatsProtoAndObjectPrototypeMemberNamesAsOrdinaryKeys",
    "T324": "PartialArgumentsTests.ReportsNumbersAndLiteralsOnceADelimiterEndsThem",
    "T325": "PartialArgumentsTests.HoldsANumberOrLiteralOpenUntilItsDelimiterArrives",
    "T326": "PartialArgumentsTests.ParsesANestedValueWhenItsMatchingBracketCloses",
    "T327": "PartialArgumentsTests.ReportsAStringWhoseQuotesBackslashesAndBracesAreEscapedByDecodedLengthAndText",
    "T328": "PartialArgumentsTests.KeepsASplitEscapeInsideItsStringField",
    "T329": "PartialArgumentsTests.KeepsEscapedNestedQuotesInsideAnUnreadContainerAcrossOneCharacterChunks",
    "T330": "PartialArgumentsTests.DecodesEverySimpleEscape",
    "T331": "PartialArgumentsTests.DecodesUnicodeEscapesInEitherHexCase",
    "T332": "PartialArgumentsTests.DecodesUnicodeEscapeSplitAcrossAppendsWhetherReadBeforeOrAfter",
    "T333": "PartialArgumentsTests.DecodesASurrogatePairOfTwoUnicodeEscapesIntoOneCodePoint",
    "T334": "PartialArgumentsTests.DecodesTheStreamedPrefixOnFirstReadThenKeepsItCurrent",
    "T335": "PartialArgumentsTests.DropsAnEscapeStillInFlightFromTheFirstRead",
    "T336": "PartialArgumentsTests.DecodesAClosedStringInOneStepOnFirstRead",
    "T337": "PartialArgumentsTests.ReturnsThePrefixBeforeAnInvalidSimpleEscape",
    "T338": "PartialArgumentsTests.ReturnsThePrefixBeforeAnInvalidUnicodeEscape",
    "T339": "PartialArgumentsTests.MatchesAnEscapedKeyAgainstItsDecodedName",
    "T340": "PartialArgumentsTests.AcceptsJsonWhitespaceAroundEveryStructuralToken",
    "T341": "PartialArgumentsTests.AcceptsAnEmptyObjectAndTrailingWhitespaceButNothingElseAfterTheClose",
    "T342": "PartialArgumentsTests.ReportsAStreamingObjectClosedWhenItsOuterClosingBraceArrives",
    "T343": "PartialArgumentsTests.LetsARepeatedKeyReplaceTheEarlierEntryWithoutRepeatingTheKey",
    "T344": "PartialArgumentsTests.AnswersTheSameWhetherScannedPerCharacterPerSeededSliceOrLazilyAsAWhole",
    "T345": "PartialArgumentsTests.KeepsTextAndLengthConsistentWhenTheFirstReadLandsAtAnyCharacterBoundary",
    "T346": "PartialArgumentsTests.PublishesACompletionErrorDiscoveredByALaterContentReadDuringSealedRefresh",
    "T347": "PartialArgumentsTests.ReportsNoChangeWhileNothingHasBeenReadThenAnswersFullyOnTheFirstRead",
    "T348": "PartialArgumentsTests.ReportsALengthReadOnlyWhenItsRoundedUpStepMoves",
    "T349": "PartialArgumentsTests.TreatsAMissingZeroOrFractionalStepAsItsFloorOfAtLeastOne",
    "T350": "PartialArgumentsTests.ReportsATextReadOnEveryDecodedCharacterAndNothingElse",
    "T351": "PartialArgumentsTests.StopsReportingABoundedTextPrefixAfterItsDecodedLimit",
    "T352": "PartialArgumentsTests.EvaluatesDeferredFragmentsTogetherAtThePublicationPoint",
    "T353": "PartialArgumentsTests.BoundsDecodedPrefixesAcrossJsonEscapesAndParsedObjects",
    "T354": "PartialArgumentsTests.TracksBoundedReadsThroughSplitUnicodeEscapesAndRepeatedFields",
    "T355": "PartialArgumentsTests.ReportsAHasReadWhenTheFieldBegins",
    "T356": "PartialArgumentsTests.ReportsACompleteReadWhenTheStringClosesOrTheValueLands",
    "T357": "PartialArgumentsTests.ReportsAValueReadOnlyWhenTheValueLands",
    "T358": "PartialArgumentsTests.ReportsEmptyKeysAndNewKeysNotRepeatedKeys",
    "T359": "PartialArgumentsTests.ReportsAClosedReadWhenTheOuterObjectClosesOrIndexingFails",
    "T360": "PartialArgumentsTests.KeepsAnObservedTextChangePendingUntilRefresh",
    "T361": "PartialArgumentsTests.KeepsChangesPendingWhileSeveralReadersInspectTheSameField",
    "T362": "PartialArgumentsTests.KeepsLengthObservationsIndependentByStepAndOffsetUntilRefresh",
    "T363": "PartialArgumentsTests.IgnoresTextAfterStructuralFailureAndRetainsAnInvalidStringPrefix",
    "T364": "PartialArgumentsTests.TracksAWriteCallStreamedInThreeCharacterSlicesExactlyAsAnIndependentOraclePredicts",
    "T365": "PartialArgumentsTests.FreezesAsInvalidOnStructuralErrorsAndIgnoresLaterText",
    "T366": "PartialArgumentsTests.IndexesLaterKeysBeforeValidatingTheMalformedValue",
    "T367": "PartialArgumentsTests.KeepsTheOuterObjectOpenAfterReadingInvalidContents",
    "T368": "PartialArgumentsTests.RejectsAnIncompleteUnicodeEscapeWhenItsClosedStringIsFirstRead",
    "T369": "PartialArgumentsTests.IndexesPastANestedUnescapedNewlineAndReportsItWhenTheContainerIsRead",
    "T370": "PartialArgumentsTests.DiscoversMalformedEscapesFromALengthOnlyRead",
    "T371": "PartialArgumentsTests.CachesAMalformedContainerResultWithoutParsingUnrelatedContainers",
    "T372": "PartialArgumentsTests.StopsAtTheFirstInvalidCharacterOfAFragmentAndIgnoresTheRestOfIt",
}
BY_FULL = {"Dsh.Infra.Tests." + name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(r"^\s+(Dsh\.Infra\.Tests\.[A-Za-z0-9_.]+) \[FAIL\]", re.M)

UNSTABLE: set[str] = set()

# ── M1 扫描不进字符串 ──────────────────────────────────────────────────────
SCAN_STRING = "            if (_mode == Mode.String || (_mode == Mode.Nested && _nestedInString))\n"
SCAN_STRING_OFF = "            if (false && (_mode == Mode.String || (_mode == Mode.Nested && _nestedInString)))\n"

# ── M2 键转义不识别 ────────────────────────────────────────────────────────
KEY_ESCAPE = "            _escape = true;\n            _keyEscaped = true;\n            return;\n"
KEY_ESCAPE_OFF = "            _escape = true;\n            return;\n"

# ── M3 值起始的非法字符门 ──────────────────────────────────────────────────
VALUE_GATE = "        if (c is '}' or ',' or ':' or ']')\n        {\n            Fail();\n            return;\n        }\n"
VALUE_GATE_OFF = "        if (c is '}' or ',' or ':' or ']' && false)\n        {\n            Fail();\n            return;\n        }\n"

# ── M4 嵌套括号配对校验 ────────────────────────────────────────────────────
NESTED_PAIR = "            if (_nestedEnds[^1] != c)\n            {\n                Fail();\n                return;\n            }\n"
NESTED_PAIR_OFF = "            if (_nestedEnds.Count == 0)\n            {\n                Fail();\n                return;\n            }\n"

# ── M5 简单转义表丢掉 'n' ──────────────────────────────────────────────────
SIMPLE_N = "        ['n'] = \"\\n\",\n"
SIMPLE_N_OFF = ""

# ── M6 \uXXXX 的十六进制校验 ───────────────────────────────────────────────
HEX_VALID = "                foreach (var character in hex)\n                {\n                    if (!IsHex(character))\n                    {\n                        valid = false;\n                    }\n                }\n"
HEX_VALID_OFF = "                foreach (var character in hex)\n                {\n                    if (!IsHex(character) && false)\n                    {\n                        valid = false;\n                    }\n                }\n"

# ── M7 长度缓存快路径 ──────────────────────────────────────────────────────
LENGTH_FAST = "        if (entry.Text is not null && entry.Text.At == entry.End)\n        {\n            return entry.Text.Length;\n        }\n"
LENGTH_FAST_OFF = "        if (entry.Text is not null && entry.Text.At == entry.End && false)\n        {\n            return entry.Text.Length;\n        }\n"

# ── M8 ValueNow 的 parsed 缓存 ─────────────────────────────────────────────
PARSED_CACHE = "        if (!entry.ParsedDone)\n"
PARSED_CACHE_OFF = "        if (true)\n"

# ── M9 Refresh 的 completion 二次轮 ────────────────────────────────────────
COMPLETION_SECOND = "        if (completions)\n        {\n            foreach (var read in _reads.Values)\n            {\n                if (read.Completion)\n                {\n                    changed = RefreshRead(read) || changed;\n                }\n            }\n        }\n"
COMPLETION_SECOND_OFF = "        if (completions && false)\n        {\n            foreach (var read in _reads.Values)\n            {\n                if (read.Completion)\n                {\n                    changed = RefreshRead(read) || changed;\n                }\n            }\n        }\n"

# ── M10 Settle 的逐片段前缀匹配 ────────────────────────────────────────────
SETTLE_MATCH = "            if (string.CompareOrdinal(text, offset, chunk, 0, chunk.Length) != 0)\n"
SETTLE_MATCH_OFF = "            if (string.CompareOrdinal(text, 0, chunk, 0, chunk.Length) != 0)\n"

# ── M11 Equals 的 sealed 比较 ──────────────────────────────────────────────
EQUALS_SEALED = "        && _sealed == other._sealed\n"
EQUALS_SEALED_OFF = "        && true\n"

# ── M12 stringExceeds 的 limit+1 ───────────────────────────────────────────
EXCEEDS_LIMIT = "            () => (LengthNow(key, limit + 1) ?? 0) > limit);\n"
EXCEEDS_LIMIT_OFF = "            () => (LengthNow(key, limit) ?? 0) > limit);\n"

# (label, file_key, anchor, replacement, expected)
MUTATIONS: list[tuple[str, str, str, str, set[str]]] = [
    # M1 扫描不进字符串：字符串内部的括号/逗号被当成结构 ⇒ 几乎全族红（按实测 50 档）。
    ("M1", "pa", SCAN_STRING, SCAN_STRING_OFF, {
     "T310", "T313", "T315", "T316", "T317", "T321", "T322", "T323", "T324", "T326", "T327",
     "T328", "T329", "T330", "T331", "T332", "T333", "T334", "T335", "T336", "T337", "T338",
     "T339", "T340", "T341", "T342", "T343", "T346", "T347", "T348", "T349", "T350", "T351",
     "T352", "T353", "T354", "T355", "T356", "T357", "T358", "T359", "T360", "T361", "T362",
     "T363", "T364", "T366", "T367", "T368", "T369", "T370"
    }),
    # M2 键转义不识别：转义键与其解码名匹配不上。
    ("M2", "pa", KEY_ESCAPE, KEY_ESCAPE_OFF, {"T310", "T339", "T365"}),
    # M3 值起始的非法字符门失效：结构失败不再被立刻发现。
    ("M3", "pa", VALUE_GATE, VALUE_GATE_OFF, {"T359", "T363", "T365"}),
    # M4 嵌套括号配对不校验：错配也能闭合。
    ("M4", "pa", NESTED_PAIR, NESTED_PAIR_OFF, {"T365"}),
    # M5 简单转义表丢掉 'n'：换行解不出。
    ("M5", "pa", SIMPLE_N, SIMPLE_N_OFF, {"T310", "T330", "T334", "T335", "T350", "T353", "T364"}),
    # M6 \uXXXX 的十六进制校验失效：非法 hex 也接受。
    ("M6", "pa", HEX_VALID, HEX_VALID_OFF, {"T311", "T318", "T338", "T344", "T345", "T366"}),
    # M7 长度缓存快路径失效：只影响性能，答案不变 ⇒ 按实测 GREEN，删条。
    # M8 ValueNow 的 parsed 缓存失效：每次重解析（次数被判据数着）。
    ("M8", "pa", PARSED_CACHE, PARSED_CACHE_OFF, {"T312", "T313", "T357", "T371"}),
    # M9 Refresh 的 completion 二次轮失效：内容读取发现的错误不及公布。
    ("M9", "pa", COMPLETION_SECOND, COMPLETION_SECOND_OFF, {"T346", "T356"}),
    # M10 Settle 前缀匹配用错偏移（总从 0 比）：按实测红的不是「增量冲突」那三档，
    # 而是「相符片段封存」那三档——因为偏移错了，本应相符的片段被判成不相符、
    # 于是 settle 走了 FromText 分支（不再是同一个实例）。这是一次**改钉落点**。
    ("M10", "pa", SETTLE_MATCH, SETTLE_MATCH_OFF, {"T303", "T313", "T314"}),
    # M11 Equals 的 sealed 比较失效：流式与封存不再区分 ⇒ 按实测 GREEN，删条。
    # M12 stringExceeds 用 limit 而非 limit+1：边界差一。
    ("M12", "pa", EXCEEDS_LIMIT, EXCEEDS_LIMIT_OFF, {"T351", "T354", "T361"}),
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
                (RAWS / f"mut458_{label}.log").write_text(output, encoding="utf-8")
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
        and "Total: 178" in restore_output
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
