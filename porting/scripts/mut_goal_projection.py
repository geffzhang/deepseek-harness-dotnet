r"""§655 定向变异：goal 投影单元的判据都能红。

M1 状态 schema 的 updatedAt>=createdAt 失效；M2 roundsStarted<=max 失效；
M3 已失败状态的短路失效；M4 缺时间戳不再抛；M5 无关事件的同引用闸门失效。
"""

from __future__ import annotations

import re
import subprocess
import sys
import time
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
from mut_support import (  # noqa: E402
    assert_tag_table_matches, baseline_ok as check_baseline, build_source_only,
    count_test_methods, install_output, locate_output,
)

REPO = Path(__file__).resolve().parents[2]
SOURCES = {
    "schema": REPO / "src/Dsh.Goal.Domain/GoalProjectionStateSchema.cs",
    "unit": REPO / "src/Dsh.Goal.Domain/GoalProjectionUnit.cs",
}
SOURCE_PROJECT = REPO / "src/Dsh.Goal.Domain/Dsh.Goal.Domain.csproj"
EXE = REPO / "test/Dsh.Goal.Domain.Tests/bin/Debug/net11.0/Dsh.Goal.Domain.Tests.exe"
TEST_OUTPUT = REPO / "test/Dsh.Goal.Domain.Tests/bin/Debug/net11.0"
# §652：同工程所有判据文件都列，基线数才是 88。
TEST_FILES = [
    REPO / "test/Dsh.Goal.Domain.Tests/GoalProjectionTests.cs",
    REPO / "test/Dsh.Goal.Domain.Tests/GoalValidationTests.cs",
    REPO / "test/Dsh.Goal.Domain.Tests/GoalEventsTests.cs",
    REPO / "test/Dsh.Goal.Domain.Tests/GoalChangesTests.cs",
    REPO / "test/Dsh.Goal.Domain.Tests/GoalFoldTests.cs",
]
EXPECTED_TEST_COUNT = sum(count_test_methods(f) for f in TEST_FILES)
FAIL_RE = re.compile(
    r"^\s+(Dsh\.Goal\.Domain\.Tests\.GoalProjectionTests\.[A-Za-z0-9_]+)(?:\(.*\))? \[FAIL\]", re.M)
METHOD_PATTERN = (
    r"\[(?:Fact|Theory)[^\]]*\]\s*\n(?:\s*\[[^\]]*\]\s*\n)*\s*"
    r"public (?:async )?(?:Task|void) ([A-Za-z0-9_]+)\("
)

TAGS = {
    "StateSchemaAcceptsACanonicalState": "T2199",
    "StateSchemaRejectsAMissingSeenGoalId": "T2200",
    "StateSchemaRejectsAnUpdateBeforeCreation": "T2201",
    "StateSchemaRejectsRoundsBeyondTheBudget": "T2202",
    "InitStatePassesTheSchema": "T2203",
    "APlainUserMessageKeepsTheSameState": "T2204",
    "AIrrelevantEventKeepsTheSameState": "T2205",
    "AFailedStateShortCircuitsEveryEvent": "T2206",
    "AnAdmittedRoundAdvancesTheProjectionCounter": "T2207",
    "AQueuedRoundInAnInboxSpliceIsIgnored": "T2208",
    "AMalformedGoalChangeRetainsAFailure": "T2209",
    "AMalformedGoalChangeOnAnEmptyStateRetainsAFailure": "T2210",
    "ADeclaredGoalChangeWithAForeignKindRetainsAFailure": "T2211",
    "MissingTimestampsRetainAFailure": "T2212",
    "TheUnitCarriesTheGoalKeyAndCheckpointVersion": "T2213",
    "TheWireCropsTheStateToItsCurrentValue": "T2214",
    "TheWireViewRejectsTheWholeStateAsACurrentValue": "T2215",
}
# 同工程其它判据文件（§652：assert_tag_table_matches 取 TEST_FILES 的方法并集）。
for name, tag in {
    "UsesUpstreamDefaultOf256": "T2184", "AppliesConfiguredDefaultAndTrimsObjective": "T2185",
    "RequestCapOverridesConfiguredDefault": "T2186", "RejectsBlankObjective": "T2187",
    "RejectsNonStringObjective": "T2188", "RejectsNonPositiveMaxRounds": "T2189",
    "RejectsFractionalMaxRounds": "T2190", "RejectsBeyondSafeIntegerMaxRounds": "T2191",
    "RejectsInvalidDirectConfiguration": "T2192", "AcceptsBlockReasonAndTrimsMessage": "T2193",
    "RejectsNonObjectBlockReason": "T2194", "RejectsNonStringBlockReasonFields": "T2195",
    "RejectsNonCanonicalBlockerCode": "T2196", "RejectsBlankBlockerMessage": "T2197",
    "GoalErrorCarriesMachineCodeAndIsHarnessError": "T2198",
    "IgnoresUnrelatedMessagesAndEvents": "T2171", "AMalformedGoalSourceFailsLoud": "T2172",
    "AnAdmittedRoundAdvancesTheCounter": "T2173", "AFoldOverEventsAdvancesRoundsAfterCreate": "T2174",
    "RejectsRoundsAttributedToAnotherGoal": "T2175", "RejectsASkippedRoundNumber": "T2176",
    "RejectsARoundAgainstAStaleRevision": "T2177", "RejectsARoundBeyondTheBudget": "T2178",
    "RejectsARoundWhenTheGoalIsPaused": "T2179", "RejectsARoundBeforeAnyGoalExists": "T2180",
    "AGoalChangeEventIsDecodedAndApplied": "T2181", "AGoalChangeEventWithUnrelatedDataFailsLoud": "T2182",
    "AMalformedGoalChangeEventPropagatesTheDecoderFailure": "T2183",
    "IgnoresUnrelatedMetadata": "T2138", "RejectsUnsupportedVersions": "T2139",
    "RejectsInvalidOperations": "T2140", "RejectsExtraTopLevelFields": "T2141",
    "RejectsExtraFieldsOnAClearChange": "T2142", "RejectsUpdatedAtBeforeCreatedAt": "T2143",
    "RejectsWrongIntegerShapes": "T2144", "RejectsUnnormalizedObjective": "T2145",
    "RejectsABlockedSnapshotWithoutABlockReason": "T2146", "RejectsNonLowerKebabBlockerCode": "T2147",
    "AcceptsAValidBlockedSnapshot": "T2148", "DecodesAClearTombstone": "T2149",
    "RejectsInvalidTombstoneIntegers": "T2150", "DecodesACanonicalSnapshotChange": "T2151",
    "AcceptsAFreshActiveRevisionOneCreateWithZeroRounds": "T2152", "RejectsAnInvalidCreate": "T2153",
    "RejectsReusingAGoalIdentityAfterClear": "T2154", "AllowsANewGoalAfterThePreviousOneIsComplete": "T2155",
    "AnEditWithoutACurrentGoalFails": "T2156", "AClearWithoutACurrentGoalFails": "T2157",
    "RejectsStaleIdentityOrNonConsecutiveRevision": "T2158", "RejectsChangedCountersOrTimestamps": "T2159",
    "RejectsTimestampsGoingBackwards": "T2160", "OnlyEditCanChangeTheObjectiveOrRoundBudget": "T2161",
    "AnEditMayChangeTheObjectiveButNotThePhase": "T2162", "AnEditCannotChangeThePhase": "T2163",
    "RejectsAnInvalidPauseTransition": "T2164", "ResumeIsRejectedWhenTheRoundBudgetIsExhausted": "T2165",
    "CompleteCannotBeAppliedTwice": "T2166", "BlockRequiresAnActiveCurrentPhase": "T2167",
    "AClearReturnsTheFoldToItsEmptyShapeButKeepsTheTombstoneRef": "T2168",
    "AClearTimestampCannotPrecedeTheCurrentUpdate": "T2169", "AClearMustAdvanceExactlyOneRevision": "T2170",
}.items():
    TAGS[name] = tag

# M1：updatedAt >= createdAt 的 superRefine 失效。
UPD = """        if (updatedAt < createdAt)"""
UPD_OFF = """        // 变异 M1：updatedAt >= createdAt 失效。
        if (false && updatedAt < createdAt)"""
# M2：roundsStarted <= max 失效。
RND = """        if (rounds > maxRounds)"""
RND_OFF = """        // 变异 M2：回合预算失效。
        if (false && rounds > maxRounds)"""
# M3：已留住 failure 的状态不再短路（会重新回放、产生新对象）。
FAIL_GATE = """        if (state.Failure is not null)
        {
            return state;
        }"""
FAIL_GATE_OFF = """        // 变异 M3：失败状态不再短路。
        if (false && state.Failure is not null)
        {
            return state;
        }"""
# M4：缺时间戳不再抛（补成 0），失败分支不可达。
TS = """            var createdAt = folded.CreatedAt
                ?? throw new InvalidOperationException("current goal fold lacks timestamps");
            var updatedAt = folded.UpdatedAt
                ?? throw new InvalidOperationException("current goal fold lacks timestamps");"""
TS_OFF = """            // 变异 M4：缺时间戳不再抛。
            var createdAt = folded.CreatedAt ?? 0;
            var updatedAt = folded.UpdatedAt ?? 0;"""
# M5：无关事件的同引用闸门失效（把门改成永不匹配）。
GATE = """        if (@event is not GoalChangeEvent
            && !(@event is UserMessageEvent message
                && string.Equals(message.Message.Source.Kind, GoalRoundSource.KindValue, StringComparison.Ordinal)))
        {
            return state;
        }"""
GATE_OFF = """        // 变异 M5：无关事件闸门失效。
        if (false && @event is not GoalChangeEvent)
        {
            return state;
        }"""
# M6：wire 视图不再裁到 current（把整个状态当视图）。
WIRE = """        static state => state is JsonObject record ? record["current"]?.DeepClone() : null);"""
WIRE_OFF = """        // 变异 M6：wire 不再裁到 current。
        static state => state?.DeepClone());"""
# M7：视图 schema 不再拒绝"整个状态当视图"（T2215 直接测 schema，不经过 wire）。
VSchema = """        var issue = ValidateCurrent(current, seenOfOne);
        return issue is null
            ? ConfigValidationResult.Ok(current.DeepClone())
            : ConfigValidationResult.Invalid(issue);"""
VSchema_OFF = """        // 变异 M7：视图 schema 无条件通过。
        return ConfigValidationResult.Ok(current.DeepClone());"""

MUTATIONS = [
    ("M1", "schema", UPD, UPD_OFF, {"T2201"}),
    ("M2", "schema", RND, RND_OFF, {"T2202"}),
    ("M3", "unit", FAIL_GATE, FAIL_GATE_OFF, {"T2206"}),
    ("M4", "unit", TS, TS_OFF, {"T2212"}),
    ("M5", "unit", GATE, GATE_OFF, {"T2204", "T2205", "T2208"}),
    ("M6", "unit", WIRE, WIRE_OFF, {"T2214"}),
    ("M7", "schema", VSchema, VSchema_OFF, {"T2215"}),
]


def build():
    ok, output = build_source_only(REPO, SOURCE_PROJECT)
    if not ok:
        return 1, output
    try:
        install_output(locate_output(REPO, SOURCE_PROJECT, "Dsh.Goal.Domain"), TEST_OUTPUT)
    except (FileNotFoundError, RuntimeError) as error:
        return 1, f"{output}\nINSTALL FAILED: {error}"
    return 0, output


def wait_writable(path, attempts=40):
    for _ in range(attempts):
        try:
            with path.open("ab"):
                pass
            return
        except PermissionError:
            time.sleep(0.25)
    raise TimeoutError(path)


def run_all():
    try:
        proc = subprocess.run([str(EXE)], cwd=str(REPO), capture_output=True, text=True,
                              encoding="utf-8", errors="replace", timeout=60)
    except subprocess.TimeoutExpired:
        return -1, "TIMEOUT"
    if proc.returncode != 0 and "Total:" not in (proc.stdout + proc.stderr):
        return -2, proc.stdout + proc.stderr + f"\nCRASH rc={proc.returncode}\n"
    return 0, proc.stdout + proc.stderr


def reds(output):
    return {TAGS[m.rsplit(".", 1)[-1]] for m in FAIL_RE.findall(output)
            if m.rsplit(".", 1)[-1] in TAGS}


def read(path):
    with path.open("r", encoding="utf-8", newline="") as handle:
        return handle.read().replace("\r\n", "\n")


ORIGINAL_CRLF = {path: b"\r\n" in path.read_bytes() for path in SOURCES.values()}


def write(path, text):
    raw = text.replace("\n", "\r\n") if ORIGINAL_CRLF[path] else text
    payload = raw.encode("utf-8")
    for attempt in range(12):
        try:
            path.write_bytes(payload)
            return
        except PermissionError:
            time.sleep(0.25 * (attempt + 1))
    raise RuntimeError("write failed")


def main():
    originals = {key: read(path) for key, path in SOURCES.items()}
    problems = assert_tag_table_matches(TAGS, TEST_FILES, method_pattern=METHOD_PATTERN)
    if problems:
        for problem in problems:
            print("TAGS:", problem)
        return 2
    only = None
    if len(sys.argv) > 2 and sys.argv[1] == "--only":
        only = sys.argv[2]
    if "--check" in sys.argv:
        bad = 0
        for label, key, anchor, _r, _e in MUTATIONS:
            if only and label != only:
                continue
            count = originals[key].count(anchor)
            if count != 1:
                print(f"ANCHOR {label}: got {count}")
                bad += 1
        print("ANCHOR CHECK ok" if not bad else f"problems={bad}")
        return 0 if not bad else 2

    rc, out = build()
    if rc != 0:
        print("BASELINE BUILD-FAIL\n" + out[-2000:])
        return 3
    rc, out = run_all()
    ok, issues = check_baseline([out], EXPECTED_TEST_COUNT, label="baseline")
    for issue in issues:
        print("BASELINE", issue)
    if rc != 0 or not ok:
        print(f"BASELINE FAILED rc={rc} expected={EXPECTED_TEST_COUNT}")
        return 3
    print(f"BASELINE ok expected={EXPECTED_TEST_COUNT}")

    failures = 0
    for label, key, anchor, replacement, expected in MUTATIONS:
        if only and label != only:
            continue
        path = SOURCES[key]
        mutated = originals[key].replace(anchor, replacement)
        assert mutated != originals[key]
        print(f"-- {label} --")
        try:
            wait_writable(path)
            write(path, mutated)
            rc, out = build()
            if rc != 0:
                print(f"{label}: BUILD FAILED\n{out[-3000:]}")
                failures += 1
                continue
            rc, out = run_all()
            if rc != 0:
                print(f"{label}: RUN FAILED\n{out[-3000:]}")
                failures += 1
                continue
            observed = reds(out)
            verdict = "ok" if observed == expected else "MISMATCH"
            print(f"{label}: red={sorted(observed)} expected={sorted(expected)} {verdict}")
            if observed != expected:
                print(f"  missing={sorted(expected - observed)} extra={sorted(observed - expected)}")
                print(out[-3000:])
                failures += 1
        finally:
            wait_writable(path)
            write(path, originals[key])
    rc, out = build()
    if rc != 0:
        print("RESTORE BUILD FAILED")
        return 4
    print(f"MUTATION DONE problems={failures}")
    return 0 if failures == 0 else 1


if __name__ == "__main__":
    sys.exit(main())
