r"""§652 定向变异：状态转移折叠的判据都能红。

改 `src/Dsh.Goal.Domain/GoalFold.cs`。五条：
M1 create 前置去掉 revision/phase/rounds 检查；M2 精确一版递增放宽；
M3 计数器/时间戳保持放宽；M4 定义字段只有 edit 可改的限制放宽；
M5 clear 不重置累加器。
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
    assert_tag_table_matches, baseline_ok as check_baseline, build_source_only,
    count_test_methods, install_output, locate_output,
)

REPO = Path(__file__).resolve().parents[2]
SOURCES = {"fold": REPO / "src/Dsh.Goal.Domain/GoalFold.cs"}
SOURCE_PROJECT = REPO / "src/Dsh.Goal.Domain/Dsh.Goal.Domain.csproj"
EXE = REPO / "test/Dsh.Goal.Domain.Tests/bin/Debug/net11.0/Dsh.Goal.Domain.Tests.exe"
TEST_OUTPUT = REPO / "test/Dsh.Goal.Domain.Tests/bin/Debug/net11.0"
TEST_FILES = [
    REPO / "test/Dsh.Goal.Domain.Tests/GoalFoldTests.cs",
    REPO / "test/Dsh.Goal.Domain.Tests/GoalChangesTests.cs",
]
EXPECTED_TEST_COUNT = sum(count_test_methods(f) for f in TEST_FILES)
FAIL_RE = re.compile(
    r"^\s+(Dsh\.Goal\.Domain\.Tests\.GoalFoldTests\.[A-Za-z0-9_]+)(?:\(.*\))? \[FAIL\]", re.M)
METHOD_PATTERN = (
    r"\[(?:Fact|Theory)[^\]]*\]\s*\n(?:\s*\[[^\]]*\]\s*\n)*\s*"
    r"public (?:async )?(?:Task|void) ([A-Za-z0-9_]+)\("
)
TAGS = {
    "AcceptsAFreshActiveRevisionOneCreateWithZeroRounds": "T2152",
    "RejectsAnInvalidCreate": "T2153",
    "RejectsReusingAGoalIdentityAfterClear": "T2154",
    "AllowsANewGoalAfterThePreviousOneIsComplete": "T2155",
    "AnEditWithoutACurrentGoalFails": "T2156",
    "AClearWithoutACurrentGoalFails": "T2157",
    "RejectsStaleIdentityOrNonConsecutiveRevision": "T2158",
    "RejectsChangedCountersOrTimestamps": "T2159",
    "RejectsTimestampsGoingBackwards": "T2160",
    "OnlyEditCanChangeTheObjectiveOrRoundBudget": "T2161",
    "AnEditMayChangeTheObjectiveButNotThePhase": "T2162",
    "AnEditCannotChangeThePhase": "T2163",
    "RejectsAnInvalidPauseTransition": "T2164",
    "ResumeIsRejectedWhenTheRoundBudgetIsExhausted": "T2165",
    "CompleteCannotBeAppliedTwice": "T2166",
    "BlockRequiresAnActiveCurrentPhase": "T2167",
    "AClearReturnsTheFoldToItsEmptyShapeButKeepsTheTombstoneRef": "T2168",
    "AClearTimestampCannotPrecedeTheCurrentUpdate": "T2169",
    "AClearMustAdvanceExactlyOneRevision": "T2170",
    "IgnoresUnrelatedMetadata": "T2138",
    "RejectsUnsupportedVersions": "T2139",
    "RejectsInvalidOperations": "T2140",
    "RejectsExtraTopLevelFields": "T2141",
    "RejectsExtraFieldsOnAClearChange": "T2142",
    "RejectsUpdatedAtBeforeCreatedAt": "T2143",
    "RejectsWrongIntegerShapes": "T2144",
    "RejectsUnnormalizedObjective": "T2145",
    "RejectsABlockedSnapshotWithoutABlockReason": "T2146",
    "RejectsNonLowerKebabBlockerCode": "T2147",
    "AcceptsAValidBlockedSnapshot": "T2148",
    "DecodesAClearTombstone": "T2149",
    "RejectsInvalidTombstoneIntegers": "T2150",
    "DecodesACanonicalSnapshotChange": "T2151",
}

# M1：create 前置只留 seenGoalIds（去掉 revision/phase/rounds 检查）
CREATE = """        if (goal.Revision != 1
            || goal.Phase != GoalPhase.Active
            || change.RoundsStarted != 0
            || (state.Goal is { } current && current.Phase != GoalPhase.Complete)
            || state.SeenGoalIds.Contains(goal.Id))"""
CREATE_OFF = """        // 变异 M1：create 前置只剩身份去重。
        if (state.SeenGoalIds.Contains(goal.Id))"""

# M2：精确一版递增放宽成"不相等就拒"之外的恒真
REV = """        if (next.Id != current.Id || next.Revision != current.Revision + 1)"""
REV_OFF = """        // 变异 M2：revision 前置失效。
        if (false)"""

# M3：计数器/时间戳保持检查失效
COUNTERS = """        if (change.CreatedAt != state.CreatedAt
            || change.UpdatedAt < state.UpdatedAt
            || change.RoundsStarted != state.RoundsStarted)"""
COUNTERS_OFF = """        // 变异 M3：计数器/时间戳保持失效。
        if (false)"""

# M4：RequireSameDefinition 失效
DEFN = """        if (!string.Equals(next.Objective, current.Objective, StringComparison.Ordinal)
            || next.MaxGoalRounds != current.MaxGoalRounds)"""
DEFN_OFF = """        // 变异 M4：定义字段限制失效（pause/resume/complete/block 也能改 objective）。
        if (false)"""

# M5：clear 不重置累加器（只挪 lastRef）
CLEAR = """        state.Goal = null;
        state.RoundsStarted = 0;
        state.CreatedAt = null;
        state.UpdatedAt = null;
        state.LastRef = reference;"""
CLEAR_OFF = """        // 变异 M5：clear 不重置（墓碑之后仍留着旧目标）。
        state.LastRef = reference;"""

MUTATIONS = [
    ("M1", "fold", CREATE, CREATE_OFF, {"T2153"}),
    ("M2", "fold", REV, REV_OFF, {"T2158", "T2170"}),
    ("M3", "fold", COUNTERS, COUNTERS_OFF, {"T2159", "T2160"}),
    ("M4", "fold", DEFN, DEFN_OFF, {"T2161"}),
    ("M5", "fold", CLEAR, CLEAR_OFF, {"T2168"}),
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
