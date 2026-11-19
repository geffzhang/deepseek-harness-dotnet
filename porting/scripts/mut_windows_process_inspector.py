r"""§484 定向变异：Windows 进程表检查器。

只改 src/Dsh.Tools/WindowsProcessInspector.cs，只跑 Dsh.Tools.Tests.exe。

M1 根缺席不再返回空（把根缺席当成"整棵树"）、
M2 走树时把子代提到父代之前（顺序反过来）、
M3 去掉已访问集合（父指针成环时死循环）、
M4 身份读不到时也进结果（伪装成空身份）、
M5 存活判定不看 Active、M6 存活判定不看 Started（PID 复用护栏失效）、
M7 进程表每次都重新枚举（不再复用同一次观察）、
M8 存活判定也去枚举进程表（提前付 Toolhelp32 的代价）、
M9 SIGKILL 不映射强制、M10 非 SIGKILL 也映射强制、
M11 身份不匹配时仍然发信号（围栏失效）、
M12 pid<=0 不再 no-op、M13 taskkill 的 argv 少一个 /T、
M14 taskkill 的 argv 少一个 /F、M15 启动信息不设无窗口、M16 无效句柄少判一种形式。

用法：python porting/scripts/mut_windows_process_inspector.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {"wpi": REPO / "src/Dsh.Tools/WindowsProcessInspector.cs"}
PROJECT = REPO / "test/Dsh.Tools.Tests/Dsh.Tools.Tests.csproj"
EXE = REPO / "test/Dsh.Tools.Tests/bin/Debug/net11.0/Dsh.Tools.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

TESTS = {
    "T602": "WindowsProcessInspectorTests.EnumeratesTheProcessTableOnlyForQuestionsThatNeedIt",
    "T603": "WindowsProcessInspectorTests.WalksATableChildrenFirstWithReadableIdentitiesOnly",
    "T604": "WindowsProcessInspectorTests.ReturnsAnEmptyWalkForAnAbsentRoot",
    "T605": "WindowsProcessInspectorTests.TerminatesOnAParentCycleInsteadOfRecursingForever",
    "T606": "WindowsProcessInspectorTests.HidesTheDefaultTaskkillHelperWindowForBothTerminationTiers",
    "T607": "WindowsProcessInspectorTests.TheDefaultTaskkillHelperRunsWithoutAVisibleWindow",
    "T608": "WindowsProcessInspectorTests.ExposesTheShellPidAsThePseudoForegroundGroupAndNeverProvesStdinWaits",
    "T609": "WindowsProcessInspectorTests.DelegatesTreeWalksAndIdentityChecksToTheInternals",
    "T610": "WindowsProcessInspectorTests.MapsSigkillToAForcedTaskkillAndOtherSignalsToTheGraceForm",
    "T611": "WindowsProcessInspectorTests.SignalsAProcessOnlyWhileItsStartIdentityMatches",
    "T612": "WindowsProcessInspectorTests.AcceptsAnInjectedInternalsFactoryThroughTheCreator",
    "T613": "WindowsProcessInspectorTests.RejectsNullZeroAndTheAllOnesInvalidHandleValueForms",
    "T614": "WindowsProcessInspectorTests.TheWindowsSnapshotNeverClaimsToHaveVerifiedTheTable",
    "T615": "WindowsProcessInspectorTests.TheDefaultTaskkillHelperIsNeverStartedForANonPositivePid",
}
BY_FULL = {"Dsh.Tools.Tests." + name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(
    r"^\s+(Dsh\.Tools\.Tests\.WindowsProcessInspectorTests\.[A-Za-z0-9_]+)(?:\(.*\))? \[FAIL\]",
    re.M,
)

# ── M1 根缺席不再返回空 ────────────────────────────────────────────────────
ROOT_ABSENT = '''        if (!byPid.TryGetValue(rootPid, out var root))
        {
            return [];
        }'''
ROOT_ABSENT_OFF = '''        if (!byPid.TryGetValue(rootPid, out var root))
        {
            root = new ProcessEntry(rootPid, 0);
        }'''

# ── M2 走树时把子代提到父代之前（顺序反过来）────────────────────────────
CHILDREN_FIRST = '''            if (byParent.TryGetValue(entry.Pid, out var children))
            {
                foreach (var child in children)
                {
                    Visit(child);
                }
            }

            var identity = started(entry.Pid);
            if (identity is not null)
            {
                result.Add(new ProcessIdentity(entry.Pid, identity));
            }'''
CHILDREN_FIRST_OFF = '''            var identity = started(entry.Pid);
            if (identity is not null)
            {
                result.Add(new ProcessIdentity(entry.Pid, identity));
            }

            if (byParent.TryGetValue(entry.Pid, out var children))
            {
                foreach (var child in children)
                {
                    Visit(child);
                }
            }'''

# ── M3 去掉已访问集合（父指针成环时死循环）────────────────────────────────
VISITED = '''            if (!visited.Add(entry.Pid))
            {
                return;
            }'''
VISITED_OFF = '''            visited.Add(entry.Pid);'''

# ── M4 身份读不到时也进结果（伪装成空身份）───────────────────────────────
IDENTITY_NULL = '''            var identity = started(entry.Pid);
            if (identity is not null)
            {
                result.Add(new ProcessIdentity(entry.Pid, identity));
            }'''
IDENTITY_NULL_OFF = '''            var identity = started(entry.Pid) ?? string.Empty;
            result.Add(new ProcessIdentity(entry.Pid, identity));'''

# ── M5 存活判定不看 Active ────────────────────────────────────────────────
ALIVE_CHECK = '''        return state is { Active: true } && state.Started == identity.Started;'''
ALIVE_CHECK_OFF = '''        return state is not null && state.Started == identity.Started;'''

# ── M6 存活判定不看 Started（PID 复用护栏失效）───────────────────────────
ALIVE_STARTED = '''        return state is { Active: true } && state.Started == identity.Started;'''
ALIVE_STARTED_OFF = '''        return state is { Active: true };'''

# ── M7 进程表每次都重新枚举（不再复用同一次观察）─────────────────────────
ENTRIES_CACHE = '''        IReadOnlyList<ProcessEntry>? entries = null;
        return new WindowsProcessSnapshot(this, () => entries ??= _internals.Snapshot());'''
ENTRIES_CACHE_OFF = '''        return new WindowsProcessSnapshot(this, () => _internals.Snapshot());'''

# ── M8 存活判定也去枚举进程表（提前付 Toolhelp32 的代价）────────────────
SNAPSHOT_RETURN = '''        return new WindowsProcessSnapshot(this, () => entries ??= _internals.Snapshot());'''
SNAPSHOT_RETURN_OFF = '''        _ = entries ??= _internals.Snapshot();
        return new WindowsProcessSnapshot(this, () => entries ??= _internals.Snapshot());'''

# ── M9 SIGKILL 不映射强制 ─────────────────────────────────────────────────
GROUP_FORCE = '''        _internals.Taskkill(pgid, signal == SubprocessTerminalSignal.Sigkill);'''
GROUP_FORCE_OFF = '''        _internals.Taskkill(pgid, false);'''

# ── M10 非 SIGKILL 也映射强制 ─────────────────────────────────────────────
GROUP_FORCE_OFF2 = '''        _internals.Taskkill(pgid, signal == SubprocessTerminalSignal.Sigkill);'''
GROUP_FORCE_OFF2_ON = '''        _internals.Taskkill(pgid, true);'''

# ── M11 身份不匹配时仍然发信号（围栏失效）───────────────────────────────
PROCESS_FENCE = '''        if (IsAlive(identity))
        {
            _internals.Taskkill(identity.Pid, signal == ProcessTerminationSignal.Sigkill);
        }'''
PROCESS_FENCE_OFF = '''        _internals.Taskkill(identity.Pid, signal == ProcessTerminationSignal.Sigkill);'''

# ── M12 pid<=0 不再 no-op ─────────────────────────────────────────────────
PID_GUARD = '''    public static bool ShouldSkipTaskkill(int pid) => pid <= 0;'''
PID_GUARD_OFF = '''    public static bool ShouldSkipTaskkill(int pid) => pid < -1;'''

# ── M13 taskkill 的 argv 少一个 /T ───────────────────────────────────────
TASKKILL_T = '''        var arguments = new List<string> { "/PID", pid.ToString(System.Globalization.CultureInfo.InvariantCulture), "/T" };'''
TASKKILL_T_OFF = '''        var arguments = new List<string> { "/PID", pid.ToString(System.Globalization.CultureInfo.InvariantCulture) };'''

# ── M14 taskkill 的 argv 少一个 /F ───────────────────────────────────────
TASKKILL_F = '''        if (force)
        {
            arguments.Add("/F");
        }'''
TASKKILL_F_OFF = '''        if (force && false)
        {
            arguments.Add("/F");
        }'''

# ── M15 启动信息不设无窗口 ───────────────────────────────────────────────
NOWINDOW = '''            UseShellExecute = false,
            CreateNoWindow = true,'''
NOWINDOW_OFF = '''            UseShellExecute = false,
            CreateNoWindow = false,'''

# ── M16 无效句柄少判一种形式 ─────────────────────────────────────────────
INVALID_HANDLE = '''        return value.Value == 0 || value.Value == -1;'''
INVALID_HANDLE_OFF = '''        return value.Value == 0;'''

MUTATIONS = [
    # M1 根缺席不再返回空 ⇒ 拿缺席的根去走树，根被当成进程表里的一行。
    ("M1", "wpi", ROOT_ABSENT, ROOT_ABSENT_OFF, {"T604"}),
    # M2 子代提到父代之前 ⇒ 顺序反过来，拆除时先杀父进程。
    ("M2", "wpi", CHILDREN_FIRST, CHILDREN_FIRST_OFF, {"T603", "T609"}),
    # M3 去掉已访问集合 ⇒ 父指针成环时无限递归。
    #     ⚠️ 这是**崩溃型**判别：栈溢出不是 `[FAIL]`，xunit 抓不住它，进程直接崩。
    #     所以它**单条跑**目标判据，红集由「进程崩在 T605 上」判定，而不是 `[FAIL]` 提取。
    ("M3", "wpi", VISITED, VISITED_OFF, {"T605"},
     "Dsh.Tools.Tests.WindowsProcessInspectorTests.TerminatesOnAParentCycleInsteadOfRecursingForever"),
    # M4 身份读不到时也进结果（伪装成空身份）⇒ "漏检"与"缺席"变成同一件事。
    ("M4", "wpi", IDENTITY_NULL, IDENTITY_NULL_OFF, {"T603"}),
    # M5 存活判定不看 Active ⇒ 已退出的进程仍算存活。
    ("M5", "wpi", ALIVE_CHECK, ALIVE_CHECK_OFF, {"T609", "T611"}),
    # M6 存活判定不看 Started ⇒ PID 复用的护栏失效。
    ("M6", "wpi", ALIVE_STARTED, ALIVE_STARTED_OFF, {"T609", "T611"}),
    # M7 进程表每次都重新枚举 ⇒ 同一份快照里第二个树问题又付一次枚举。
    ("M7", "wpi", ENTRIES_CACHE, ENTRIES_CACHE_OFF, {"T602"}),
    # M8 存活判定也去枚举进程表 ⇒ 只问存活也付 Toolhelp32 的代价。
    ("M8", "wpi", SNAPSHOT_RETURN, SNAPSHOT_RETURN_OFF, {"T602"}),
    # M9 SIGKILL 不映射强制 ⇒ 强制终止退化成优雅终止。
    ("M9", "wpi", GROUP_FORCE, GROUP_FORCE_OFF, {"T610"}),
    # M10 非 SIGKILL 也映射强制 ⇒ 优雅终止被升级成强制。
    ("M10", "wpi", GROUP_FORCE_OFF2, GROUP_FORCE_OFF2_ON, {"T610"}),
    # M11 身份不匹配时仍然发信号 ⇒ 围栏失效，信号会发给 PID 复用后的那个进程。
    ("M11", "wpi", PROCESS_FENCE, PROCESS_FENCE_OFF, {"T611"}),
    # M12 pid<=0 不再 no-op ⇒ pid==0 会真的去起 taskkill（误伤整棵树）。
    ("M12", "wpi", PID_GUARD, PID_GUARD_OFF, {"T615"}),
    # M13 taskkill 的 argv 少一个 /T ⇒ 只杀根，子孙活下来。
    ("M13", "wpi", TASKKILL_T, TASKKILL_T_OFF, {"T606", "T607"}),
    # M14 taskkill 的 argv 少一个 /F ⇒ 强制终止退化成优雅终止。
    ("M14", "wpi", TASKKILL_F, TASKKILL_F_OFF, {"T606", "T607"}),
    # M15 启动信息不设无窗口 ⇒ taskkill 辅助进程会弹窗口。
    ("M15", "wpi", NOWINDOW, NOWINDOW_OFF, {"T607"}),
    # M16 无效句柄少判一种形式 ⇒ INVALID_HANDLE_VALUE 被当成有效句柄。
    ("M16", "wpi", INVALID_HANDLE, INVALID_HANDLE_OFF, {"T613"}),
]


def build() -> tuple[int, str]:
    proc = subprocess.run(
        ["dotnet", "build", str(PROJECT)], cwd=str(REPO), capture_output=True,
        text=True, encoding="utf-8", errors="replace",
    )
    return proc.returncode, proc.stdout + proc.stderr


def run_all() -> tuple[int, str]:
    try:
        proc = subprocess.run(
            [str(EXE)], cwd=str(REPO), capture_output=True, text=True,
            encoding="utf-8", errors="replace", timeout=300,
        )
    except subprocess.TimeoutExpired:
        return -1, "TIMEOUT"
    return 0, proc.stdout + proc.stderr


def run_one(method: str) -> tuple[int, str]:
    """只跑一条判据。崩溃型变异用这个：栈溢出不是 `[FAIL]`，整份跑会被它带崩。"""
    try:
        proc = subprocess.run(
            [str(EXE), "-method", method], cwd=str(REPO), capture_output=True, text=True,
            encoding="utf-8", errors="replace", timeout=300,
        )
    except subprocess.TimeoutExpired:
        return -1, "TIMEOUT"
    return proc.returncode, proc.stdout + proc.stderr


CRASH_RE = re.compile(r"^(?:Stack overflow\.|Fatal error\.)", re.M)


def crashed_on(output: str, method: str) -> bool:
    """进程是不是崩在指定的那条判据上。

    栈溢出这类崩溃不会被 xunit 收成 `[FAIL]`——进程直接死，汇总行都没有。
    所以判据：日志里出现致命错误，且栈里出现那条判据的方法名。
    """
    return bool(CRASH_RE.search(output)) and method in output


def reds(output: str) -> set[str]:
    return {BY_FULL[m] for m in FAIL_RE.findall(output) if m in BY_FULL}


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
            crash_target = row[5] if len(row) > 5 else ""
            write(SOURCES[key], originals[key].replace(anchor, replacement, 1))
            try:
                build_code, build_out = build()
                if build_code != 0:
                    rows.append((label, expected, set(), "BUILD-FAIL"))
                    print(f"{label} BUILD-FAIL\n{build_out[-1200:]}")
                    continue
                if crash_target:
                    # 崩溃型：只跑目标判据，红集由「进程崩在它上面」判定。
                    outs = [run_one(crash_target) for _ in range(2)]
                    (RAWS / f"mut484_{label}.log").write_text(outs[0][1], encoding="utf-8")
                    crashed = [crashed_on(out, crash_target) for _, out in outs]
                    actual = expected if all(crashed) else set()
                    verdict = (
                        "TIMEOUT" if any(c == -1 for c, _ in outs)
                        else "RED" if all(crashed) else "GREEN"
                    )
                    rows.append((label, expected, actual, verdict))
                    print(f"{label} {verdict} crash={crashed} actual={sorted(actual)}")
                    continue
                outs = [run_all() for _ in range(2)]
                (RAWS / f"mut484_{label}.log").write_text(outs[0][1], encoding="utf-8")
                actual = reds(outs[0][1]) & reds(outs[1][1])
                verdict = (
                    "TIMEOUT" if any(c == -1 for c, _ in outs)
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
    restore_outs = [run_all() for _ in range(2)] if restore_code == 0 else [(1, "")]
    baseline_ok = (
        restore_code == 0
        and all(code == 0 for code, _ in restore_outs)
        and all("Total: 568" in out for _, out in restore_outs)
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
