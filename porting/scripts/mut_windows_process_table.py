r"""§491 定向变异：Windows 进程表的真实 Win32 绑定。

只改 src/Dsh.Tools/WindowsProcessTable.cs，只跑 Dsh.Tools.Tests.exe。

M1 快照句柄无效时抛而不是给空表、M2 枚举过程中不还快照句柄、
M3 读进程状态时不还进程句柄、M4 GetProcessTimes 失败时返回空状态而不是 null、
M5 等待结果只认 WAIT_TIMEOUT（把 WAIT_OBJECT_0 也当成活的）、
M6 等待结果一律当成活的、M7 启动身份写成 low:high、
M8 启动身份写成十六进制、M9 dwSize 填 0、M10 访问掩码去掉 SYNCHRONIZE、
M11 继承标志设成真、M12 快照标志换成 SNAPTHREAD、
M13 只读第一行就停、M14 布局守卫改成不抛、M15 快照进程号传 1 而不是 0。

用法：python porting/scripts/mut_windows_process_table.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
import time
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {"wpt": REPO / "src/Dsh.Tools/WindowsProcessTable.cs"}
PROJECT = REPO / "test/Dsh.Tools.Tests/Dsh.Tools.Tests.csproj"
EXE = REPO / "test/Dsh.Tools.Tests/bin/Debug/net11.0/Dsh.Tools.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C:/Users/geffz/AppData/Local/Temp"))

TESTS = {
    "T657": "WindowsProcessTableTests.WalksTheLiveProcessTableFromTheTestRunnerItself",
    "T658": "WindowsProcessTableTests.ReportsUnreadableIdentitiesForAbsentProcessesAndNoOpsTreeSignalling",
    "T659": "WindowsProcessTableTests.TheToolhelp32RowLayoutIsPinnedToTheWindowsHeaders",
    "T659b": "WindowsProcessTableTests.TheLayoutGuardThrowsWhenTheRuntimeLayoutDoesNotMatch",
    "T660": "WindowsProcessTableTests.TheStartIdentityIsTheHighThenLowDecimalPair",
    "T661": "WindowsProcessTableTests.TheToolhelp32RowAlwaysCarriesItsOwnSize",
    "T662": "WindowsProcessTableTests.TheRealProcessTableHasRowsAndRealParentLinks",
    "T663": "WindowsProcessTableTests.TheRealProcessStateOfThisProcessReadsAsStillRunning",
    "T664": "WindowsProcessTableTests.AnAbsentProcessHasNoReadableStateAtAll",
    "T665": "WindowsProcessTableTests.AnInvalidSnapshotHandleYieldsAnEmptyTableRatherThanThrowing",
    "T666": "WindowsProcessTableTests.TheSnapshotHandleIsAlwaysReturned",
    "T667": "WindowsProcessTableTests.TheProcessHandleIsReturnedEvenWhenTheTimesCannotBeRead",
    "T668": "WindowsProcessTableTests.AnUnexpectedWaitResultMeansTheProcessCannotBeRead",
    "T669": "WindowsProcessTableTests.TheWaitResultDecidesWhetherTheProcessIsStillRunning",
    "T670": "WindowsProcessTableTests.AProcessWhoseHandleCannotBeOpenedIsUnreadableRatherThanFatal",
    "T671": "WindowsProcessTableTests.TheProcessIsOpenedWithTheUpstreamAccessMaskAndWithoutInheritance",
    "T672": "WindowsProcessTableTests.TheSnapshotFlagIsSnapshotProcessesOnly",
    "T673": "WindowsProcessTableTests.TheSnapshotReadsEveryRowUntilTheTableIsExhausted",
    "T674": "WindowsProcessTableTests.TheRealTreeCarriesTheSameIdentityAsADirectStateRead",
}
BY_FULL = {"Dsh.Tools.Tests." + name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(
    r"^\s+(Dsh\.Tools\.Tests\.WindowsProcessTableTests\.[A-Za-z0-9_]+)(?:\(.*\))? \[FAIL\]",
    re.M,
)

# ── M1 快照句柄无效时抛 ───────────────────────────────────────────────────
INVALID_SNAPSHOT = '''        var snapshot = bindings.CreateToolhelp32Snapshot(Th32CsSnapProcess, 0);
        if (WindowsNativeHandle.IsInvalid(snapshot))
        {
            return [];
        }'''
INVALID_SNAPSHOT_OFF = '''        var snapshot = bindings.CreateToolhelp32Snapshot(Th32CsSnapProcess, 0);
        if (WindowsNativeHandle.IsInvalid(snapshot))
        {
            throw new PlatformNotSupportedException("mutation: the snapshot handle was invalid");
        }'''

# ── M2 枚举过程中不还快照句柄 ───────────────────────────────────────────
SNAPSHOT_FINALLY = '''        finally
        {
            // 句柄一定要还回去：枚举失败也不能泄漏。
            _ = bindings.CloseHandle(snapshot);
        }'''
SNAPSHOT_FINALLY_OFF = '''        finally
        {
            // mutation: 故意不还句柄（句柄泄漏）。
        }'''

# ── M3 读进程状态时不还进程句柄 ─────────────────────────────────────────
PROCESS_FINALLY = '''        finally
        {
            // 句柄一定要还回去：读失败也不能泄漏。
            _ = bindings.CloseHandle(handle);
        }'''
PROCESS_FINALLY_OFF = '''        finally
        {
            // mutation: 故意不还句柄（句柄泄漏）。
        }'''

# ── M4 GetProcessTimes 失败时给空状态 ───────────────────────────────────
TIMES_FAIL = '''            if (!bindings.GetProcessTimes(handle, out var creation, out _, out _, out _))
            {
                return null;
            }'''
TIMES_FAIL_OFF = '''            if (!bindings.GetProcessTimes(handle, out var creation, out _, out _, out _))
            {
                return new WindowsProcessState(string.Empty, Active: false);
            }'''

# ── M5 等待只认 WAIT_TIMEOUT（WAIT_OBJECT_0 也算活）──────────────────────
WAIT_CHECK = '''            var wait = bindings.WaitForSingleObject(handle, 0);
            if (wait != WaitObject0 && wait != WaitTimeout)
            {
                return null;
            }'''
WAIT_CHECK_OFF = '''            var wait = bindings.WaitForSingleObject(handle, 0);
            if (wait != WaitTimeout)
            {
                return null;
            }'''

# ── M6 等待结果一律当成活的 ─────────────────────────────────────────────
# ⚠️ 只删掉那个「意外值 ⇒ 读不到」的判断**不够**：那样 `Active` 仍然按 `wait` 算，
#    `T669` 的「已退出」那半照样绿。必须**同时**把 `Active` 写成恒真，
#    才真的是「一律当成活的」。
WAIT_ALWAYS = '''            var wait = bindings.WaitForSingleObject(handle, 0);
            if (wait != WaitObject0 && wait != WaitTimeout)
            {
                return null;
            }

            return new WindowsProcessState(
                FormatStarted(creation.DwHighDateTime, creation.DwLowDateTime),
                Active: wait == WaitTimeout);'''
WAIT_ALWAYS_OFF = '''            var wait = bindings.WaitForSingleObject(handle, 0);
            _ = wait;

            return new WindowsProcessState(
                FormatStarted(creation.DwHighDateTime, creation.DwLowDateTime),
                Active: true);'''

# ── M7 启动身份写成 low:high ────────────────────────────────────────────
STARTED_FORMAT = '''    public static string FormatStarted(uint high, uint low) =>
        high.ToString(CultureInfo.InvariantCulture) + ":" + low.ToString(CultureInfo.InvariantCulture);'''
STARTED_FORMAT_OFF = '''    public static string FormatStarted(uint high, uint low) =>
        low.ToString(CultureInfo.InvariantCulture) + ":" + high.ToString(CultureInfo.InvariantCulture);'''

# ── M8 启动身份写成十六进制 ─────────────────────────────────────────────
STARTED_HEX = '''    public static string FormatStarted(uint high, uint low) =>
        high.ToString(CultureInfo.InvariantCulture) + ":" + low.ToString(CultureInfo.InvariantCulture);'''
STARTED_HEX_OFF = '''    public static string FormatStarted(uint high, uint low) =>
        high.ToString("X", CultureInfo.InvariantCulture) + ":" + low.ToString("X", CultureInfo.InvariantCulture);'''

# ── M9 dwSize 填 0 ──────────────────────────────────────────────────────
ENTRY_SIZE = '''    internal static ProcessEntry32W CreateEntry() => new()
    {
        DwSize = ProcessEntry32WSize,
    };'''
ENTRY_SIZE_OFF = '''    internal static ProcessEntry32W CreateEntry() => new()
    {
        DwSize = 0,
    };'''

# ── M10 访问掩码去掉 SYNCHRONIZE ────────────────────────────────────────
ACCESS_MASK = '''        var handle = bindings.OpenProcess(
            ProcessQueryLimitedInformation | Synchronize,
            inheritHandle: false,
            (uint)pid);'''
ACCESS_MASK_OFF = '''        var handle = bindings.OpenProcess(
            ProcessQueryLimitedInformation,
            inheritHandle: false,
            (uint)pid);'''

# ── M11 继承标志设成真 ──────────────────────────────────────────────────
INHERIT = '''            inheritHandle: false,
            (uint)pid);'''
INHERIT_OFF = '''            inheritHandle: true,
            (uint)pid);'''

# ── M12 快照标志换成 SNAPTHREAD ─────────────────────────────────────────
SNAP_FLAGS = '''        var snapshot = bindings.CreateToolhelp32Snapshot(Th32CsSnapProcess, 0);'''
SNAP_FLAGS_OFF = '''        var snapshot = bindings.CreateToolhelp32Snapshot(0x00000004, 0);'''

# ── M13 只读第一行就停 ─────────────────────────────────────────────────
READ_LOOP = '''            var ok = bindings.Process32FirstW(snapshot, ref entry);
            while (ok)
            {
                entries.Add(new ProcessEntry((int)entry.Th32ProcessId, (int)entry.Th32ParentProcessId));
                ok = bindings.Process32NextW(snapshot, ref entry);
            }'''
READ_LOOP_OFF = '''            var ok = bindings.Process32FirstW(snapshot, ref entry);
            if (ok)
            {
                entries.Add(new ProcessEntry((int)entry.Th32ProcessId, (int)entry.Th32ParentProcessId));
            }'''

# ── M14 布局守卫改成不抛 ────────────────────────────────────────────────
LAYOUT_GUARD = '''    internal static void EnsureProcessEntry32WLayout(int runtimeSize)
    {
        if (runtimeSize != ProcessEntry32WSize)
        {
            throw new PlatformNotSupportedException(
                $"PROCESSENTRY32W layout mismatch: the runtime computed {runtimeSize}, the Windows headers say {ProcessEntry32WSize}");
        }
    }'''
LAYOUT_GUARD_OFF = '''    internal static void EnsureProcessEntry32WLayout(int runtimeSize)
    {
        _ = runtimeSize;
    }'''

# ── M15 快照进程号传 1 而不是 0 ─────────────────────────────────────────
SNAPSHOT_PID = '''        var snapshot = bindings.CreateToolhelp32Snapshot(Th32CsSnapProcess, 0);'''
SNAPSHOT_PID_OFF = '''        var snapshot = bindings.CreateToolhelp32Snapshot(Th32CsSnapProcess, 1);'''

# ── M16 不检查无效句柄就去枚举 ─────────────────────────────────────────
NO_INVALID_CHECK = '''        var snapshot = bindings.CreateToolhelp32Snapshot(Th32CsSnapProcess, 0);
        if (WindowsNativeHandle.IsInvalid(snapshot))
        {
            return [];
        }'''
NO_INVALID_CHECK_OFF = '''        var snapshot = bindings.CreateToolhelp32Snapshot(Th32CsSnapProcess, 0);'''

MUTATIONS = [
    # M1 快照句柄无效时抛 ⇒ T665 期待空表。
    ("M1", "wpt", INVALID_SNAPSHOT, INVALID_SNAPSHOT_OFF, {"T665"}),
    # M2 不还快照句柄 ⇒ T666 期待 CloseHandleCalls == 1。
    ("M2", "wpt", SNAPSHOT_FINALLY, SNAPSHOT_FINALLY_OFF, {"T666"}),
    # M3 不还进程句柄 ⇒ T667 期待 CloseHandleCalls == 1。
    #    连带 T668：那条也用同一个 FakeBindings 断 CloseHandleCalls == 1。
    ("M3", "wpt", PROCESS_FINALLY, PROCESS_FINALLY_OFF, {"T667", "T668"}),
    # M4 GetProcessTimes 失败时给空状态 ⇒ T667 期待 null。
    ("M4", "wpt", TIMES_FAIL, TIMES_FAIL_OFF, {"T667"}),
    # M5 只认 WAIT_TIMEOUT ⇒ WAIT_OBJECT_0 被当成「读不到」⇒ T669 的 exited 那半会红。
    ("M5", "wpt", WAIT_CHECK, WAIT_CHECK_OFF, {"T669"}),
    # M6 等待结果一律当成活的 ⇒ T668 期待 null、且 T669 的 exited 那半会红。
    ("M6", "wpt", WAIT_ALWAYS, WAIT_ALWAYS_OFF, {"T668", "T669"}),
    # M7 启动身份顺序写反 ⇒ T660 会红。
    #    ⚠️ 不含 T674：那条断的是「树里的身份与直接读的身份同源」，
    #    两边都走 FormatStarted ⇒ 顺序写反时它们**仍然同源**。
    #    格式本身由 T660 独占。
    ("M7", "wpt", STARTED_FORMAT, STARTED_FORMAT_OFF, {"T660"}),
    # M8 启动身份写成十六进制 ⇒ T660 会红；
    #    连带 T669：那条断言身份形如 `\d+:\d+`，十六进制含字母就不匹配。
    #    ⚠️ 不含 T674：同上，同源不受格式影响。
    ("M8", "wpt", STARTED_HEX, STARTED_HEX_OFF, {"T660", "T669"}),
    # M9 dwSize 填 0 ⇒ T661 会红。
    #    连带 T657／T662／T674：真实枚举会因 ERROR_INSUFFICIENT_BUFFER 返回空表。
    #    ⚠️ 不含 T673：那条用注入的绑定，FakeBindings 不看 dwSize ⇒ 与它无关。
    ("M9", "wpt", ENTRY_SIZE, ENTRY_SIZE_OFF, {"T657", "T661", "T662", "T674"}),
    # M10 访问掩码去掉 SYNCHRONIZE ⇒ T671 会红。
    #    连带 T657／T663／T674：真实句柄没有同步权限 ⇒ 零超时等待失败 ⇒ 读不到状态。
    ("M10", "wpt", ACCESS_MASK, ACCESS_MASK_OFF, {"T657", "T663", "T671", "T674"}),
    # M11 继承标志设成真 ⇒ T671 会红。
    ("M11", "wpt", INHERIT, INHERIT_OFF, {"T671"}),
    # M12 快照标志换成 SNAPTHREAD ⇒ T672 会红。
    #    连带 T657／T662／T674：真实快照拿到的是线程表，不是进程表。
    ("M12", "wpt", SNAP_FLAGS, SNAP_FLAGS_OFF, {"T657", "T662", "T672", "T674"}),
    # M13 只读第一行就停 ⇒ T673 会红。
    #    连带 T657／T662／T674：真实枚举只拿到一行。
    ("M13", "wpt", READ_LOOP, READ_LOOP_OFF, {"T657", "T662", "T673", "T674"}),
    # M14 布局守卫改成不抛 ⇒ T659b 会红（守卫不再抛 ⇒ 判据期待抛）。
    ("M14", "wpt", LAYOUT_GUARD, LAYOUT_GUARD_OFF, {"T659b"}),
    # M15 快照进程号传 1 而不是 0 ⇒ T672 会红。
    ("M15", "wpt", SNAPSHOT_PID, SNAPSHOT_PID_OFF, {"T672"}),
    # M16 不检查无效句柄就去枚举 ⇒ T665 会红（断言「没去枚举」）。
    ("M16", "wpt", NO_INVALID_CHECK, NO_INVALID_CHECK_OFF, {"T665"}),
]


def build() -> tuple[int, str]:
    proc = subprocess.run(
        ["dotnet", "build", str(PROJECT)], cwd=str(REPO), capture_output=True,
        text=True, encoding="utf-8", errors="replace",
    )
    return proc.returncode, proc.stdout + proc.stderr


def wait_writable(path: Path, attempts: int = 40) -> None:
    """等源文件不再被占用。

    ⚠️ `dotnet build` 返回后，MSBuild 的节点进程偶尔还占着刚写过的源文件句柄。
    那时写回会撞 `PermissionError`——**看起来像变异失败，其实只是锁**。
    """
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
    payload = raw.encode("utf-8")
    # ⚠️ Windows 上 MSBuild 偶尔还占着刚写过的源文件句柄 ⇒ 写回会撞
    #    `PermissionError`。退避重试，别把它当变异失败。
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
                (RAWS / f"mut491_{label}.log").write_text(outs[0][1], encoding="utf-8")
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
        and all("Total: 629" in out for _, out in restore_outs)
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
