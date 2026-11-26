r"""§665 定向变异：沙箱包含判定的判据都能红。

M1 前缀退化成裸 StartsWith（相邻目录被当成子目录）；M2 "相等算包含"失效；
M3 可写根不再分模式（read-only 也给可写面）。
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
SOURCES = {"containment": REPO / "src/Dsh.Fs.Sandbox/Containment.cs"}
SOURCE_PROJECT = REPO / "src/Dsh.Fs.Sandbox/Dsh.Fs.Sandbox.csproj"
TEST_PROJECT = REPO / "test/Dsh.Fs.Sandbox.Tests/Dsh.Fs.Sandbox.Tests.csproj"
EXE = REPO / "test/Dsh.Fs.Sandbox.Tests/bin/Debug/net11.0/Dsh.Fs.Sandbox.Tests.exe"
TEST_OUTPUT = REPO / "test/Dsh.Fs.Sandbox.Tests/bin/Debug/net11.0"
TEST_FILES = [REPO / "test/Dsh.Fs.Sandbox.Tests/ContainmentTests.cs"]
EXPECTED_TEST_COUNT = sum(count_test_methods(f) for f in TEST_FILES)
FAIL_RE = re.compile(
    r"^\s+Dsh\.Fs\.Sandbox\.Tests\.ContainmentTests\.[A-Za-z0-9_]+(?:\(.*\))? \[FAIL\]", re.M)
FAILED_NAME = re.compile(r"Dsh\.Fs\.Sandbox\.Tests\.ContainmentTests\.([A-Za-z0-9_]+)")
METHOD_PATTERN = (
    r"\[(?:Fact|Theory)[^\]]*\]\s*\n(?:\s*\[[^\]]*\]\s*\n)*\s*"
    r"public (?:async )?(?:Task|void) ([A-Za-z0-9_]+)\("
)
TAGS = {
    "T2310AcceptsEqualPathsDescendantsAndTheFilesystemRootBoundary": "T2310",
    "T2311ComparesCaseInsensitivelyWhenAskedTo": "T2311",
    "T2312DeniesUnrelatedAndSiblingPrefixPaths": "T2312",
    "T2313WritableRootsExistOnlyInWorkspaceWriteMode": "T2313",
    "T2314WritableRootsAreCanonicalizedAndDeduplicated": "T2314",
}

SEGMENT = """            : canonicalRoot + Path.DirectorySeparatorChar;"""
SEGMENT_OFF = """            // 变异 M1：裸前缀（相邻目录会被当成子目录）。
            : canonicalRoot;"""
EQUAL = """        if (comparer.Equals(target, canonicalRoot))
        {
            return true;
        }"""
EQUAL_OFF = """        // 变异 M2：相等不算包含（根自己反而写不进去）。
        if (false && comparer.Equals(target, canonicalRoot))
        {
            return true;
        }"""
MODE_GATE = """        if (policy.Mode != SandboxMode.WorkspaceWrite)
        {
            return [];
        }"""
MODE_GATE_OFF = """        // 变异 M3：不分模式，任何模式都给可写面。
        _ = policy.Mode;"""

MUTATIONS = [
    ("M1", "containment", SEGMENT, SEGMENT_OFF, {"T2312"}),
    ("M2", "containment", EQUAL, EQUAL_OFF, {"T2310", "T2311"}),
    ("M3", "containment", MODE_GATE, MODE_GATE_OFF, {"T2313"}),
]


def build(rebuild_tests=False):
    ok, output = build_source_only(REPO, SOURCE_PROJECT)
    if not ok:
        return 1, output
    if rebuild_tests:
        proc = subprocess.run(
            ["dotnet", "build", str(TEST_PROJECT), "-v", "q", "--nologo"],
            cwd=str(REPO), capture_output=True, text=True, encoding="utf-8", errors="replace")
        if proc.returncode != 0:
            return 1, output + "\n" + proc.stdout + proc.stderr
        return 0, output
    try:
        install_output(locate_output(REPO, SOURCE_PROJECT, "Dsh.Fs.Sandbox"), TEST_OUTPUT)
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
                              encoding="utf-8", errors="replace", timeout=120)
    except subprocess.TimeoutExpired:
        return -1, "TIMEOUT"
    if proc.returncode != 0 and "Total:" not in (proc.stdout + proc.stderr):
        return -2, proc.stdout + proc.stderr + f"\nCRASH rc={proc.returncode}\n"
    return 0, proc.stdout + proc.stderr


def reds(output):
    found = set()
    for line in FAIL_RE.findall(output):
        name = FAILED_NAME.search(line).group(1)
        found.add(TAGS.get(name, "OTHER:" + name))
    return found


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

    rc, out = build(rebuild_tests=True)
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
    rc, out = build(rebuild_tests=True)
    if rc != 0:
        print("RESTORE BUILD FAILED")
        return 4
    print(f"MUTATION DONE problems={failures}")
    return 0 if failures == 0 else 1


if __name__ == "__main__":
    sys.exit(main())
