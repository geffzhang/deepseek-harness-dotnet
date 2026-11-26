r"""§661 定向变异：文件系统接缝的判据都能红。

只打**有牙的那一组**（T2251/T2252/T2253/T2256/T2257/T2261/T2262/T2263）：
M1 沙箱模式默认值改成"有约束"；M2 宿主路径映射改成原样返回；M3 watch 默认不再拒绝；
M4 取消检查挪到拒绝之后（等于没有）；M5 构造函数不注册服务；M6 目标键工厂加校验；
M7 版本工厂做归一化；M8 错误码被忽略；M9 原因链不转发；M10 服务名写错；M11 码值漂一格。

M11–M13 打的是 `FsErrorCodes` 的**常量值**，它们必须重编测试工程才看得见：
`public const string` 会被内联进调用方程序集的 IL，只换 `Dsh.Fs.dll` 的话
两边用的都还是旧字面量 ⇒ 变异"跑了但什么都没有变"（本片实测发现，
`FsErrorCodes`／`GoalErrorCodes` 这类全仓都受影响）。

T2254/T2255/T2258/T2259/T2260 观察的是**假后端**，`src` 上没有可打的东西——
它们在 `FileSystemSeamTests` 的类注释里被如实标成"契约形状"，不在这里凑数。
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
    "seam": REPO / "src/Dsh.Fs/FileSystem.cs",
    "types": REPO / "src/Dsh.Fs/FsTypes.cs",
}
SOURCE_PROJECT = REPO / "src/Dsh.Fs/Dsh.Fs.csproj"
TEST_PROJECT = REPO / "test/Dsh.Fs.Tests/Dsh.Fs.Tests.csproj"
EXE = REPO / "test/Dsh.Fs.Tests/bin/Debug/net11.0/Dsh.Fs.Tests.exe"
TEST_OUTPUT = REPO / "test/Dsh.Fs.Tests/bin/Debug/net11.0"
TEST_FILES = [REPO / "test/Dsh.Fs.Tests/FileSystemSeamTests.cs"]
EXPECTED_TEST_COUNT = sum(count_test_methods(f) for f in TEST_FILES)
FAIL_RE = re.compile(
    r"^\s+(Dsh\.Fs\.Tests\.FileSystemSeamTests\.[A-Za-z0-9_]+)(?:\(.*\))? \[FAIL\]", re.M)
METHOD_PATTERN = (
    r"\[(?:Fact|Theory)[^\]]*\]\s*\n(?:\s*\[[^\]]*\]\s*\n)*\s*"
    r"public (?:async )?(?:Task|void) ([A-Za-z0-9_]+)\("
)
TAGS = {
    "T2251RegistersAsFsAndServesThePrimitives": "T2251",
    "T2252RejectsASecondImplementationInTheSameContext": "T2252",
    "T2253RemovesTheServiceWithTheProvidingFiber": "T2253",
    "T2254StreamTextYieldsTheSameTextReadTextReturns": "T2254",
    "T2255ReadByteRangeReturnsTheWindowShorterAtTheEndAndEmptyPastIt": "T2255",
    "T2256ReadBytesReturnsRawContentAndEnforcesTheByteCap": "T2256",
    "T2257RejectsWatchingWhenTheProviderDoesNotImplementObservation": "T2257",
    "T2258ListDirReturnsChildEntryTargetsWithoutReadingContent": "T2258",
    "T2259StatReturnsNullForAnAbsentTarget": "T2259",
    "T2260LstatReturnsPathMetadataBeforeResolvingATarget": "T2260",
    "T2261BrandFactoriesAreIdentityAtRuntimeAndValidateNothing": "T2261",
    "T2262CarriesAStableCodeAndTheHarnessErrorIdentity": "T2262",
    "T2263ChainsAnUnderlyingCause": "T2263",
    # §663 从旧词表判据迁来：这两条观察的是假后端与品牌类型，`src` 上没有可打的锚点
    # （`Contains` 是抽象方法；品牌的值相等性是 record struct 给的），因此不进变异表。
    "T2288ContainsTreatsPathSegmentsNotRawPrefixes": "T2288",
    "T2289TheTwoBrandsAreDistinctTypesThatStillCompareByValue": "T2289",
}

# M1：沙箱模式默认值改成"有约束"——T2251。
SANDBOX = """    public virtual SandboxMode? SandboxMode => null;"""
SANDBOX_OFF = """    // 变异 M1：默认就要约束。
    public virtual SandboxMode? SandboxMode => Dsh.Session.SandboxMode.WorkspaceWrite;"""
# M2：宿主路径映射原样返回——T2251。
HOST_PATH = """    public virtual string? ProcessPathFromHostPath(string hostPath)
    {
        // 参数刻意不校验：这是"我不支持"的默认实现，对任何输入都返回 null。
        _ = hostPath;
        return null;
    }"""
HOST_PATH_OFF = """    // 变异 M2：把宿主路径原样当成进程路径。
    public virtual string? ProcessPathFromHostPath(string hostPath) => hostPath;"""
# M3：watch 默认不再拒绝——T2257。
WATCH = """        return Task.FromException<Func<Task>>(new FsError(
            "Filesystem watching is not supported by this provider.",
            FsErrorCodes.IoError));"""
WATCH_OFF = """        // 变异 M3：给一个"成功但永远不触发"的 watcher。
        return Task.FromResult<Func<Task>>(static () => Task.CompletedTask);"""
# M4：取消检查挪到拒绝之后（等于没有）——T2257。
ABORT_FIRST = """        // ⚠️ 顺序是上游的：先看取消，再报"不支持"。
        signal.ThrowIfAborted();"""
ABORT_FIRST_OFF = """        // 变异 M4：不再先看取消。
        _ = signal.IsAborted;"""
# M5：构造函数不注册服务——T2251/T2252/T2253 ＋ 所有走夹具的那七条。
PROVIDE = """        _ = ctx.Provide(ServiceName, this);"""
PROVIDE_OFF = """        // 变异 M5：不把自己提供出去。"""
# M6：目标键工厂加校验——T2261。
KEY_OF = """    public static FsTargetKey Of(string key) => new(key);"""
KEY_OF_OFF = """    // 变异 M6：工厂开始校验。
    public static FsTargetKey Of(string key)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        return new(key);
    }"""
# M7：版本工厂做归一化——T2261。
VERSION_OF = """    public static FsVersion Of(string v) => new(v);"""
VERSION_OF_OFF = """    // 变异 M7：工厂开始归一化大小写。
    public static FsVersion Of(string v) => new(v.ToLowerInvariant());"""
# M8：错误码被忽略——T2262/T2263。
ERROR_CTOR = """public sealed class FsError(string message, string code, Exception? innerException = null)
    : HarnessError(message, code, innerException);"""
ERROR_CTOR_CODE_OFF = """public sealed class FsError : HarnessError
{
    // 变异 M8：码被忽略（永远报 IO）。
    public FsError(string message, string code, Exception? innerException = null)
        : base(message, FsErrorCodes.IoError, innerException) => _ = code;
}"""
# M9：原因链不转发——T2263。
ERROR_CTOR_CAUSE_OFF = """public sealed class FsError : HarnessError
{
    // 变异 M9：原因链不转发。
    public FsError(string message, string code, Exception? innerException = null)
        : base(message, code) => _ = innerException;
}"""
# M10：服务名写错——T2251/T2252/T2253 ＋ 走夹具的七条。
SERVICE_NAME = """    public const string ServiceName = "fs";"""
SERVICE_NAME_OFF = """    // 变异 M10：服务名漂一格。
    public const string ServiceName = "filesystem";"""
# M11：码值漂一格——T2256。M12/M13 同理，打 T2262/T2263。
# ⚠️ 这三个必须**重编测试工程**：`const` 会被内联进调用方程序集，只换 `Dsh.Fs.dll`
#    的话项目里那两份字面量都还是旧的 ⇒ 变异"看不见"（本片实测，见 docstring）。
TOO_LARGE = """    public const string TooLarge = "FS_TOO_LARGE";"""
TOO_LARGE_OFF = """    // 变异 M11：码值漂一格。
    public const string TooLarge = "FS_TOOLARGE";"""
NOT_FOUND = """    public const string NotFound = "FS_NOT_FOUND";"""
NOT_FOUND_OFF = """    // 变异 M12：码值漂一格。
    public const string NotFound = "FS_NOTFOUND";"""
ABORTED = """    public const string Aborted = "FS_ABORTED";"""
ABORTED_OFF = """    // 变异 M13：码值漂一格。
    public const string Aborted = "FS_ABORTED_CALLER";"""

# M5/M10 打掉的是**共同依赖**：服务不在场（或名字不对）⇒ 夹具取不到后端 ⇒
# 除三个纯类型判据之外的十条全红。照实写全，不假装影响面小（§628）。
SERVICE_GONE = {
    "T2251", "T2252", "T2253", "T2254", "T2255",
    "T2256", "T2257", "T2258", "T2259", "T2260",
}

MUTATIONS = [
    ("M1", "seam", SANDBOX, SANDBOX_OFF, {"T2251"}),
    ("M2", "seam", HOST_PATH, HOST_PATH_OFF, {"T2251"}),
    ("M3", "seam", WATCH, WATCH_OFF, {"T2257"}),
    ("M4", "seam", ABORT_FIRST, ABORT_FIRST_OFF, {"T2257"}),
    ("M5", "seam", PROVIDE, PROVIDE_OFF, SERVICE_GONE),
    ("M6", "types", KEY_OF, KEY_OF_OFF, {"T2261"}),
    ("M7", "types", VERSION_OF, VERSION_OF_OFF, {"T2261"}),
    # M8 打红三条：T2262/T2263 直接读 `.Code`，T2256 读的是**假后端抛出来的**那个码
    # （假后端用 `FsErrorCodes.TooLarge` 构造，码被忽略后它变成 IO）——同一件事的第三个观察面，
    # 照实写全（§628）。
    ("M8", "types", ERROR_CTOR, ERROR_CTOR_CODE_OFF, {"T2256", "T2262", "T2263"}),
    ("M9", "types", ERROR_CTOR, ERROR_CTOR_CAUSE_OFF, {"T2263"}),
    ("M10", "seam", SERVICE_NAME, SERVICE_NAME_OFF, SERVICE_GONE),
    ("M11", "types", TOO_LARGE, TOO_LARGE_OFF, {"T2256"}),
    ("M12", "types", NOT_FOUND, NOT_FOUND_OFF, {"T2262"}),
    ("M13", "types", ABORTED, ABORTED_OFF, {"T2263"}),
]

# 常量被内联进调用方程序集 ⇒ 这几个变异必须重编测试工程才看得见。
FULL_REBUILD = {"M11", "M12", "M13"}


def build(rebuild_tests=False):
    ok, output = build_source_only(REPO, SOURCE_PROJECT)
    if not ok:
        return 1, output
    if rebuild_tests:
        # 常量漂移那几个变异只能这样看见：测试工程里内联的是旧字面量。
        proc = subprocess.run(
            ["dotnet", "build", str(TEST_PROJECT), "-v", "q", "--nologo"],
            cwd=str(REPO), capture_output=True, text=True, encoding="utf-8", errors="replace")
        if proc.returncode != 0:
            return 1, output + "\n" + proc.stdout + proc.stderr
        return 0, output
    try:
        install_output(locate_output(REPO, SOURCE_PROJECT, "Dsh.Fs"), TEST_OUTPUT)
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

    # ⚠️ 基线也必须重编测试工程：上一轮若有"常量漂移"的变异跑过，测试程序集里内联的
    #    还是那个被改过的字面量，只换 `Dsh.Fs.dll` 修不回来 ⇒ 基线会莫名红一条。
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
            rc, out = build(label in FULL_REBUILD)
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
    # 收尾同样要重编测试工程，理由同上（且这是恢复后能被下一个人信任的唯一保证）。
    rc, out = build(rebuild_tests=True)
    if rc != 0:
        print("RESTORE BUILD FAILED")
        return 4
    print(f"MUTATION DONE problems={failures}")
    return 0 if failures == 0 else 1


if __name__ == "__main__":
    sys.exit(main())
