r"""§664 定向变异：本地后端接线的判据都能红。

M1 Contains 退化成裸前缀；M2 宿主路径无条件映射；M3 createIfAbsent 不再拒已存在；
M4 replaceIfVersion 不再比版本；M5 编辑的过期检查挪到字面量匹配之后；
M6 去掉逐目标锁；M7 lstat 不再拒空路径；M8 fileUrl 直接拼路径；M9 写目录不再前置拒绝。

`LocalFsReadBytes` 的"stat 之后再判一次字节数"没有变异：造一个"读的过程中文件被追加"
的夹具要么靠 sleep、要么靠替换内部边界，两条都不该进判据（§617 的时序假设）。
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
SOURCES = {"adapter": REPO / "src/Dsh.Fs.Local/LocalFileSystem.cs"}
SOURCE_PROJECT = REPO / "src/Dsh.Fs.Local/Dsh.Fs.Local.csproj"
TEST_PROJECT = REPO / "test/Dsh.Fs.Local.Tests/Dsh.Fs.Local.Tests.csproj"
EXE = REPO / "test/Dsh.Fs.Local.Tests/bin/Debug/net11.0/Dsh.Fs.Local.Tests.exe"
TEST_OUTPUT = REPO / "test/Dsh.Fs.Local.Tests/bin/Debug/net11.0"
TEST_FILES = [REPO / "test/Dsh.Fs.Local.Tests/LocalFileSystemTests.cs"]
# 基线数必须覆盖**整个工程**：本工程还有 71 条 §470–§474 的 helper 判据（65 通过 / 6 跳过）。
ALL_TEST_FILES = [*REPO.glob("test/Dsh.Fs.Local.Tests/*Tests.cs")]
EXPECTED_TEST_COUNT = sum(count_test_methods(f) for f in ALL_TEST_FILES)
FAIL_RE = re.compile(
    r"^\s+Dsh\.Fs\.Local\.Tests\.[A-Za-z0-9_]+\.[A-Za-z0-9_]+(?:\(.*\))? \[FAIL\]", re.M)
FAILED_NAME = re.compile(r"Dsh\.Fs\.Local\.Tests\.[A-Za-z0-9_]+\.([A-Za-z0-9_]+)")
METHOD_PATTERN = (
    r"\[(?:Fact|Theory)[^\]]*\]\s*\n(?:\s*\[[^\]]*\]\s*\n)*\s*"
    r"public (?:async )?(?:Task|void) ([A-Za-z0-9_]+)\("
)
TAGS = {
    "T2290RegistersAsFsWithTheConfiguredCwd": "T2290",
    "T2291MapsOnlyAbsoluteHostPathsIntoTheProcessNamespace": "T2291",
    "T2292RejectsUnusableDiffBasisLimits": "T2292",
    "T2293ResolveHonorsOptsCwdButIgnoresItForAnAbsolutePath": "T2293",
    "T2294ResolveHonorsAPreAbortedSignal": "T2294",
    "T2295ProjectsProcessPathsFileUrlsAndCanonicalContainment": "T2295",
    "T2296ReportsFileMetadataDirectoryTypeAndNullForAbsent": "T2296",
    "T2297LstatReportsPathMetadataAndRejectsAnEmptyPath": "T2297",
    "T2298ReadsWholeTextStreamsTheSameTextAndRejectsNonText": "T2298",
    "T2299ReadsRawBytesAndEnforcesTheInclusiveCap": "T2299",
    "T2300ReadsAWindowShorteningAtTheEndAndEmptyPastIt": "T2300",
    "T2301ListsChildrenInStableOrderWithResolvedTargets": "T2301",
    "T2302CreateIfAbsentCreatesAndRejectsAnExistingFile": "T2302",
    "T2303ReplaceIfVersionGuardsTheObservedVersion": "T2303",
    "T2304RejectsWritingOntoADirectoryAndReportsTheDiffBasis": "T2304",
    "T2305AnOverwriteOfABinaryPriorFileReportsNoBasisAndStillSucceeds": "T2305",
    "T2306AppliesALiteralEditAtTheMatchingVersionAndChecksStaleFirst": "T2306",
    "T2307ReportsLiteralMatchCodesAndHonorsReplaceAll": "T2307",
    "T2308ConcurrentGuardedWritesLeaveExactlyOneWinner": "T2308",
    "T2309ASuccessfulEditRefreshesTheVersionForAnImmediateFollowUp": "T2309",
}

# M1：Contains 退化成裸前缀——T2295。
CONTAINS = """        var relative = Path.GetRelativePath(ProcessPath(parent), ProcessPath(child));
        return relative.Length == 0
            ? true
            : relative != ".."
              && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
              && !Path.IsPathRooted(relative);"""
CONTAINS_OFF = """        // 变异 M1：裸前缀判包含（/a/b 会包含 /a/bc）。
        return ProcessPath(child).StartsWith(ProcessPath(parent), StringComparison.Ordinal);"""
# M2：宿主路径无条件映射——T2291。
HOST_PATH = """        return Path.IsPathRooted(hostPath) ? Path.GetFullPath(hostPath) : null;"""
HOST_PATH_OFF = """        // 变异 M2：无条件映射（相对路径也"能映射"）。
        return Path.GetFullPath(hostPath);"""
# **没有 M3**：原计划变异"createIfAbsent 不再拒已存在"。实测它**打不红** T2302——
# 下层的受保护创建自己就拒（同码同措辞），于是适配器里那道判定是重复的、已被删掉。
# 这条判据保留（它观察整条链），但如实承认它对适配器没有判别力。
# M4：replaceIfVersion 不再比版本——T2303/T2308。
VERSION_GUARD = """                if (!existing.Version.Equals(replace.Version))"""
VERSION_GUARD_OFF = """                if (false && !existing.Version.Equals(replace.Version))"""
# M5：编辑的过期检查挪到字面量匹配之后——T2306。
EDIT_ORDER = """            if (expected is not null && !existing.Version.Equals(expected.Version))
            {
                throw new FsError(
                    $"cannot edit \\"{target.DisplayPath}\\": file changed since it was read",
                    FsErrorCodes.StaleVersion);
            }

            var original = LocalFsList.ReadForEdit(target.TargetKey.Value, target.DisplayPath, token);
            var edited = LiteralEdit.Apply(
                original.Content, edit.OldString, edit.NewString, edit.ReplaceAll, target.DisplayPath);"""
EDIT_ORDER_OFF = """            var original = LocalFsList.ReadForEdit(target.TargetKey.Value, target.DisplayPath, token);
            var edited = LiteralEdit.Apply(
                original.Content, edit.OldString, edit.NewString, edit.ReplaceAll, target.DisplayPath);

            // 变异 M5：先匹配、后比版本（"找不到"会盖掉"文件变了"）。
            if (expected is not null && !existing.Version.Equals(expected.Version))
            {
                throw new FsError(
                    $"cannot edit \\"{target.DisplayPath}\\": file changed since it was read",
                    FsErrorCodes.StaleVersion);
            }"""
# M6：锁退化成"只记账不排队"——T2308。
LOCK = """        Task prior;
        lock (_locks)
        {
            prior = _locks.TryGetValue(targetKey, out var existing) ? existing : Task.CompletedTask;
        }"""
LOCK_OFF = """        // 变异 M6：不再等前一个（锁只记账、不排队）。
        Task prior = Task.CompletedTask;"""
# M7：lstat 不再拒空路径——T2297。
LSTAT_EMPTY = """        if (path.Trim().Length == 0)
        {
            throw new FsError("file_path must be a non-empty string", FsErrorCodes.NotFound);
        }"""
LSTAT_EMPTY_OFF = """        // 变异 M7：空路径当成普通路径处理。
        _ = path.Trim();"""
# M8：fileUrl 直接拼——T2295。
FILE_URL = """        return new Uri(Path.GetFullPath(ProcessPath(target))).AbsoluteUri;"""
FILE_URL_OFF = """        // 变异 M8：不走 Uri 编码。
        return "file://" + ProcessPath(target);"""
# M9：写目录不再前置拒绝——T2304。
WRITE_DIR = """            if (existing is not null && existing.Type != FsEntryType.File)
            {
                throw new FsError(
                    $"cannot write \\"{target.DisplayPath}\\": not a regular file",
                    FsErrorCodes.NotRegularFile);
            }"""
WRITE_DIR_OFF = """            // 变异 M9：写之前不判"是不是普通文件"。
            _ = existing;"""

MUTATIONS = [
    ("M1", "adapter", CONTAINS, CONTAINS_OFF, {"T2295"}),
    ("M2", "adapter", HOST_PATH, HOST_PATH_OFF, {"T2291"}),
    ("M4", "adapter", VERSION_GUARD, VERSION_GUARD_OFF, {"T2303", "T2308"}),
    ("M5", "adapter", EDIT_ORDER, EDIT_ORDER_OFF, {"T2306"}),
    ("M6", "adapter", LOCK, LOCK_OFF, {"T2308"}),
    ("M7", "adapter", LSTAT_EMPTY, LSTAT_EMPTY_OFF, {"T2297"}),
    ("M8", "adapter", FILE_URL, FILE_URL_OFF, {"T2295"}),
    ("M9", "adapter", WRITE_DIR, WRITE_DIR_OFF, {"T2304"}),
]


def build(rebuild_tests=False):
    ok, output = build_source_only(REPO, SOURCE_PROJECT)
    if not ok:
        return 1, output
    if rebuild_tests:
        # ⚠️ 判据侧的改动也必须重编：只换 `Dsh.Fs.Local.dll` 的话，跑的是**旧的测试程序集**
        #    （本片第一次跑 M3/M5 就是这么假绿的：断言改了、二进制没变）。
        proc = subprocess.run(
            ["dotnet", "build", str(TEST_PROJECT), "-v", "q", "--nologo"],
            cwd=str(REPO), capture_output=True, text=True, encoding="utf-8", errors="replace")
        if proc.returncode != 0:
            return 1, output + "\n" + proc.stdout + proc.stderr
        return 0, output
    try:
        install_output(locate_output(REPO, SOURCE_PROJECT, "Dsh.Fs.Local"), TEST_OUTPUT)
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
                              encoding="utf-8", errors="replace", timeout=180)
    except subprocess.TimeoutExpired:
        return -1, "TIMEOUT"
    if proc.returncode != 0 and "Total:" not in (proc.stdout + proc.stderr):
        return -2, proc.stdout + proc.stderr + f"\nCRASH rc={proc.returncode}\n"
    return 0, proc.stdout + proc.stderr


def reds(output):
    """红了的判据集合；**未知方法记成 OTHER:xxx**，这样意外红会变成 extra 而不是被静默丢掉（§575）。"""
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
