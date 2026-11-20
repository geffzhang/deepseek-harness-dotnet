r"""§503 定向变异：私有 runner 的父侧启动事实（RunnerLaunch）。

只改 src/Dsh.Tools/RunnerLaunch.cs，只跑 Dsh.Tools.Tests.exe 的目标类。

M1 消费选择器不删、M2 没有选择器也返回「空串」、M3 目标 argv 允许分隔符不在首位、
M4 目标 argv 不要求至少一段、M5 环境不剔 NODE_/TSX_、M6 前缀比较区分大小写、
M7 前缀匹配不用下划线（NODE 也剔）、M8 不注入选择器、M9 不注入 SYSTEMD_LOG_TARGET、
M10 源码入口不补 tsconfig、M11 构建产物也补 tsconfig、M12 直接启动的控制通道不补齐、
M13 直接启动的控制通道不追 overlapped、M14 ipc 前缀不是三个 ignore、
M15 ipc 不把 inherit 映射成 1/2、M16 ipc 不带控制也追 overlapped、
M17 可用性不查入口只查可执行、M18 可用性异常往上冒、M19 IsAbsolute 不认盘符。

用法：python porting/scripts/mut_runner_launch.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
import time
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {"rl": REPO / "src/Dsh.Tools/RunnerLaunch.cs"}
PROJECT = REPO / "test/Dsh.Tools.Tests/Dsh.Tools.Tests.csproj"
EXE = REPO / "test/Dsh.Tools.Tests/bin/Debug/net11.0/Dsh.Tools.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C:/Users/geffz/AppData/Local/Temp"))

TESTS = {
    "T812": "RunnerLaunchTests.ConsumingTheSelectorAlsoRemovesIt",
    "T813": "RunnerLaunchTests.ConsumingWithoutASelectorReturnsNullAndChangesNothing",
    "T814": "RunnerLaunchTests.TheTargetArgvIsEverythingAfterTheDelimiter",
    "T815": "RunnerLaunchTests.AMissingDelimiterIsRejected",
    "T816": "RunnerLaunchTests.ADelimiterWithAnEmptyTailIsRejected",
    "T817": "RunnerLaunchTests.AnEmptyArgvIsRejected",
    "T818": "RunnerLaunchTests.TheDelimiterMustBeTheFirstEntryNotJustAnywhere",
    "T819": "RunnerLaunchTests.TheBootstrapEnvironmentKeepsTargetStateOutAndMarksTheSelection",
    "T820": "RunnerLaunchTests.AmbientNodeAndTsxControlsAreRemoved",
    "T821": "RunnerLaunchTests.OnlyTheUnderscoreSuffixedPrefixesAreRemoved",
    "T822": "RunnerLaunchTests.ASourceEntryGetsTheTsconfigPathAndABuiltEntryDoesNot",
    "T823": "RunnerLaunchTests.AnAmbientTsconfigPathIsReplacedNotInherited",
    "T824": "RunnerLaunchTests.TheBaseEnvironmentIsNeverMutated",
    "T825": "RunnerLaunchTests.ADirectLaunchCarriesTheTargetStreamsDirectly",
    "T826": "RunnerLaunchTests.ADirectLaunchWithControlPadsToFd7ThenAddsOverlapped",
    "T827": "RunnerLaunchTests.AnIpcLaunchIsolatesRunnerStreamsAndMovesTargetStreamsToFd4Through6",
    "T828": "RunnerLaunchTests.AnIpcLaunchMapsInheritedStdoutAndStderrToDescriptorsOneAndTwo",
    "T829": "RunnerLaunchTests.AnIpcLaunchWithControlAppendsOverlapped",
    "T830": "RunnerLaunchTests.AnIpcLaunchAcceptsANumericStdinCarrier",
    "T831": "RunnerLaunchTests.AnAbsoluteExecutableAndEntryAreBothChecked",
    "T832": "RunnerLaunchTests.AMissingConcretePathMakesTheInvocationUnavailableWithoutThrowing",
    "T833": "RunnerLaunchTests.RelativeNamesAreNotPathChecked",
    "T834": "RunnerLaunchTests.AThrowingProbeMakesTheInvocationUnavailable",
    "T835": "RunnerLaunchTests.APackagedFormChecksTheExecutableOnlyOnce",
    "T836": "RunnerLaunchTests.AbsolutePathsAreRecognisedOnBothPlatforms",
}
BY_FULL = {"Dsh.Tools.Tests." + name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(
    r"^\s+(Dsh\.Tools\.Tests\.RunnerLaunchTests\.[A-Za-z0-9_]+)(?:\(.*\))? \[FAIL\]",
    re.M,
)

# ── M1 消费选择器不删 ──────────────────────────────────────────────────
CONSUME_DELETE = "        environment.Remove(RunnerSelectionVariable);"
CONSUME_DELETE_OFF = "        _ = environment.Count;"

# ── M2 没有选择器返回空串 ──────────────────────────────────────────────
CONSUME_MISS = """        if (!environment.TryGetValue(RunnerSelectionVariable, out var selection))
        {
            return null;
        }"""
CONSUME_MISS_OFF = """        if (!environment.TryGetValue(RunnerSelectionVariable, out var selection))
        {
            selection = string.Empty;
        }"""

# ── M3 分隔符允许不在首位 ──────────────────────────────────────────────
DELIM_FIRST = "        if (argv.Count < 2 || argv[0] != TargetDelimiter)"
DELIM_FIRST_OFF = "        if (argv.Count < 2 || !argv.Contains(TargetDelimiter))"

# ── M4 不要求至少一段 ──────────────────────────────────────────────────
DELIM_MIN = "        if (argv.Count < 2 || argv[0] != TargetDelimiter)"
DELIM_MIN_OFF = "        if (argv.Count < 1 || argv[0] != TargetDelimiter)"

# ── M5 不剔 NODE_/TSX_ ────────────────────────────────────────────────
CONTROL_FILTER = """            var controlled = false;
            foreach (var prefix in ControlEnvironmentPrefixes)
            {
                if (normalized.StartsWith(prefix, StringComparison.Ordinal))
                {
                    controlled = true;
                    break;
                }
            }"""
CONTROL_FILTER_OFF = """            var controlled = false;"""

# ── M6 前缀比较区分大小写 ──────────────────────────────────────────────
PREFIX_CASE = "            var normalized = key.ToUpperInvariant();"
PREFIX_CASE_OFF = "            var normalized = key;"

# ── M7 前缀匹配不用下划线 ──────────────────────────────────────────────
PREFIX_UNDERSCORE = "public static readonly string[] ControlEnvironmentPrefixes = [\"NODE_\", \"TSX_\"];"
PREFIX_UNDERSCORE_OFF = "public static readonly string[] ControlEnvironmentPrefixes = [\"NODE\", \"TSX\"];"

# ── M8 不注入选择器 ────────────────────────────────────────────────────
INJECT_SELECTION = "        environment[RunnerSelectionVariable] = selection;"
INJECT_SELECTION_OFF = "        _ = selection;"

# ── M9 不注入 SYSTEMD_LOG_TARGET ───────────────────────────────────────
INJECT_SYSTEMD = '        environment["SYSTEMD_LOG_TARGET"] = "null";'
INJECT_SYSTEMD_OFF = '        _ = environment.Count;'

# ── M10 源码入口不补 tsconfig ──────────────────────────────────────────
TS_CONFIG = """        if (entry is not null && entry.EndsWith(".ts", StringComparison.Ordinal))
        {
            environment["TSX_TSCONFIG_PATH"] = sourceTsconfigPath;
        }"""
TS_CONFIG_OFF = """        _ = sourceTsconfigPath;"""

# ── M11 构建产物也补 tsconfig ──────────────────────────────────────────
TS_GATE = '''        if (entry is not null && entry.EndsWith(".ts", StringComparison.Ordinal))'''
TS_GATE_OFF = "        if (true)"

# ── M12 直接启动的控制通道不补齐 ───────────────────────────────────────
PAD_LOOP = """                while (target.Count < ControlFileDescriptor)
                {
                    target.Add("ignore");
                }"""
PAD_LOOP_OFF = """                _ = ControlFileDescriptor;"""

# ── M13 直接启动的控制通道不追 overlapped ──────────────────────────────
PAD_OVERLAP = """                target.Add("overlapped");
            }

            return target;"""
PAD_OVERLAP_OFF = """            }

            return target;"""

# ── M14 ipc 前缀不是三个 ignore ────────────────────────────────────────
IPC_PREFIX = """        var runner = new List<object>
        {
            "ignore",
            "ignore",
            "ignore",
            "ipc","""
IPC_PREFIX_OFF = """        var runner = new List<object>
        {
            "pipe",
            "ignore",
            "ignore",
            "ipc","""

# ── M15 ipc 不把 inherit 映射成 1/2 ───────────────────────────────────
IPC_MAP = """            spec.Stdout == StdioMode.Inherit ? 1 : "pipe",
            spec.Stderr == StdioMode.Inherit ? 2 : "pipe","""
IPC_MAP_OFF = """            "pipe",
            "pipe","""

# ── M16 ipc 不带控制也追 overlapped ───────────────────────────────────
IPC_OVERLAP = """        if (spec.Control)
        {
            runner.Add("overlapped");
        }"""
IPC_OVERLAP_OFF = """        runner.Add("overlapped");"""

# ── M17 可用性不查入口 ────────────────────────────────────────────────
CHECK_ENTRY = """            if (!string.Equals(entry, invocation.Program, StringComparison.Ordinal)
                && IsAbsolute(entry)
                && !seams.IsReadable(entry))
            {
                return false;
            }"""
CHECK_ENTRY_OFF = """            _ = entry;"""

# ── M18 可用性异常往上冒 ───────────────────────────────────────────────
SWALLOW = """        catch (Exception)
        {
            // 上游那个 `catch { return false }`：判可用性不该把异常冒给调用方。
            return false;
        }"""
SWALLOW_OFF = """        catch (Exception)
        {
            throw;
        }"""

# ── M19 IsAbsolute 不认盘符 ───────────────────────────────────────────
ABSOLUTE_DRIVE = """        return path.Length >= 3
            && char.IsLetter(path[0])
            && path[1] == ':'
            && (path[2] == '\\\\' || path[2] == '/');"""
ABSOLUTE_DRIVE_OFF = """        return false;"""

MUTATIONS = [
    ("M1", "rl", CONSUME_DELETE, CONSUME_DELETE_OFF, {"T812"}),
    ("M2", "rl", CONSUME_MISS, CONSUME_MISS_OFF, {"T813"}),
    ("M3", "rl", DELIM_FIRST, DELIM_FIRST_OFF, {"T818"}),
    ("M4", "rl", DELIM_MIN, DELIM_MIN_OFF, {"T816"}),
    ("M5", "rl", CONTROL_FILTER, CONTROL_FILTER_OFF, {"T820", "T823"}),
    ("M6", "rl", PREFIX_CASE, PREFIX_CASE_OFF, {"T820"}),
    ("M7", "rl", PREFIX_UNDERSCORE, PREFIX_UNDERSCORE_OFF, {"T821"}),
    ("M8", "rl", INJECT_SELECTION, INJECT_SELECTION_OFF, {"T819"}),
    ("M9", "rl", INJECT_SYSTEMD, INJECT_SYSTEMD_OFF, {"T819"}),
    ("M10", "rl", TS_CONFIG, TS_CONFIG_OFF, {"T822", "T823"}),
    ("M11", "rl", TS_GATE, TS_GATE_OFF, {"T822", "T823"}),
    ("M12", "rl", PAD_LOOP, PAD_LOOP_OFF, {"T826"}),
    ("M13", "rl", PAD_OVERLAP, PAD_OVERLAP_OFF, {"T826"}),
    ("M14", "rl", IPC_PREFIX, IPC_PREFIX_OFF, {"T827", "T828", "T829", "T830"}),
    ("M15", "rl", IPC_MAP, IPC_MAP_OFF, {"T827", "T828", "T829", "T830"}),
    ("M16", "rl", IPC_OVERLAP, IPC_OVERLAP_OFF, {"T827", "T828", "T830"}),
    ("M17", "rl", CHECK_ENTRY, CHECK_ENTRY_OFF, {"T832"}),
    ("M18", "rl", SWALLOW, SWALLOW_OFF, {"T832", "T834"}),
    ("M19", "rl", ABSOLUTE_DRIVE, ABSOLUTE_DRIVE_OFF, {"T836"}),
]


def build() -> tuple[int, str]:
    proc = subprocess.run(
        ["dotnet", "build", str(PROJECT)], cwd=str(REPO), capture_output=True,
        text=True, encoding="utf-8", errors="replace",
    )
    return proc.returncode, proc.stdout + proc.stderr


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
            [str(EXE), "-class", "Dsh.Tools.Tests.RunnerLaunchTests"],
            cwd=str(REPO), capture_output=True, text=True,
            encoding="utf-8", errors="replace", timeout=120,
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
                    print(f"{label} BUILD-FAIL\n{build_out[-1200:]}")
                    continue
                outs = [run_all() for _ in range(2)]
                (RAWS / f"mut503_{label}.log").write_text(outs[0][1], encoding="utf-8")
                actual = reds(outs[0][1]) & reds(outs[1][1])
                verdict = (
                    "TIMEOUT" if any(c == -1 for c, _ in outs)
                    else "RED" if actual else "GREEN"
                )
                rows.append((label, expected, actual, verdict))
                print(f"{label} {verdict} n={len(actual)} actual={sorted(actual)}")
            finally:
                for restore_key, path in SOURCES.items():
                    wait_writable(path)
                    write(path, originals[restore_key])
    finally:
        for restore_key, path in SOURCES.items():
            wait_writable(path)
            write(path, originals[restore_key])

    restore_code, _ = build()
    restore_outs = [run_all() for _ in range(2)] if restore_code == 0 else [(1, "")]
    baseline_ok = (
        restore_code == 0
        and all(code == 0 for code, _ in restore_outs)
        and all("Total: 37" in out for _, out in restore_outs)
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
