r"""§651 定向变异：严格解码器的判据都能红。

改 `src/Dsh.Goal.Domain/GoalChanges.cs`。四条：
M1 版本检查放宽；M2 字段集合放宽成子集；M3 短横线段首检查去掉；M4 非负整数放宽。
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
SOURCES = {"domain": REPO / "src/Dsh.Goal.Domain/GoalChanges.cs"}
SOURCE_PROJECT = REPO / "src/Dsh.Goal.Domain/Dsh.Goal.Domain.csproj"
EXE = REPO / "test/Dsh.Goal.Domain.Tests/bin/Debug/net11.0/Dsh.Goal.Domain.Tests.exe"
TEST_OUTPUT = REPO / "test/Dsh.Goal.Domain.Tests/bin/Debug/net11.0"
TEST_FILES = [REPO / "test/Dsh.Goal.Domain.Tests/GoalChangesTests.cs"]
EXPECTED_TEST_COUNT = sum(count_test_methods(f) for f in TEST_FILES)
RAWS = Path(os.environ.get("TEMP", r"C:/Users/geffz/AppData/Local/Temp"))

FAIL_RE = re.compile(
    r"^\s+(Dsh\.Goal\.Domain\.Tests\.GoalChangesTests\.[A-Za-z0-9_]+)(?:\(.*\))? \[FAIL\]", re.M)
METHOD_PATTERN = (
    r"\[(?:Fact|Theory)[^\]]*\]\s*\n(?:\s*\[[^\]]*\]\s*\n)*\s*"
    r"public (?:async )?(?:Task|void) ([A-Za-z0-9_]+)\("
)
TAGS = {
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

VERSION = """        if (!TryInteger(record, "version", out var version) || version != ChangeVersion)"""
VERSION_OFF = """        if (!TryInteger(record, "version", out var version) && false)"""
KEYS = """        if (record.Count != expected.Length || expected.Any(key => !record.ContainsKey(key)))"""
KEYS_OFF = """        if (!expected.All(key => record.ContainsKey(key)))"""
KEBAB = """                if (segmentStart) return false;"""
KEBAB_OFF = """                // 变异 M3：段首检查去掉（a--b 会被放行）。"""
NONNEG = """        if (value is not int number || number < 0)"""
NONNEG_OFF = """        if (value is not int number)"""

MUTATIONS = [
    ("M1", "domain", VERSION, VERSION_OFF, {"T2139"}),
    ("M2", "domain", KEYS, KEYS_OFF, {"T2141", "T2142"}),
    ("M3", "domain", KEBAB, KEBAB_OFF, {"T2147"}),
    ("M4", "domain", NONNEG, NONNEG_OFF, {"T2144", "T2150"}),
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
    return {TAGS[m.rsplit(".", 1)[-1]]
            for m in FAIL_RE.findall(output) if m.rsplit(".", 1)[-1] in TAGS}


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
