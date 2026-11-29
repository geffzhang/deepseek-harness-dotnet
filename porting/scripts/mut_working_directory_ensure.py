"""§725 定向变异：working-directory 全量六格各自有牙齿。

M1 不补记默认值 / M2 不恢复消失的目录 / M3 串行门不按会话 / M4 装配前不 ensure /
M5 钩子不 prepend / M6 通知失败回滚。逐条看哪几条判据红，共同依赖照实写全。

用法：python porting/scripts/mut_working_directory_ensure.py
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCE = REPO / "src/Dsh.WorkingDirectory/WorkingDirectoryService.cs"
PROJECT = REPO / "test/Dsh.WorkingDirectory.Tests/Dsh.WorkingDirectory.Tests.csproj"
EXE = REPO / "test/Dsh.WorkingDirectory.Tests/bin/Debug/net11.0/Dsh.WorkingDirectory.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

PREFIX = "Dsh.WorkingDirectory.Tests.WorkingDirectoryEnsureTests."
TESTS = {
    "T2429": PREFIX + "T2429EnsureRecordsTheFallbackWhenTheSessionHasNoHistory",
    "T2430": PREFIX + "T2430EnsureRestoresTheOriginalProjectAndSendsTheUnavailableNotice",
    "T2431": PREFIX + "T2431ConcurrentRelativeChangesAreSerialized",
    "T2432": PREFIX + "T2432AssemblyEnsuresBeforeRefreshingTheRequiredContext",
    "T2433": PREFIX + "T2433ThePrependHookRepairsADownstreamRemoval",
    "T2434": PREFIX + "T2434ANoticeFailureIsLoggedWithoutRollingBackTheCommit",
}
BY_FULL = {name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(r"^\s+(Dsh\.WorkingDirectory\.Tests\.[A-Za-z0-9_.]+) \[FAIL\]", re.M)

FALLBACK_EVENT = """                if (IsUnrecorded(session))
                {
                    // 没有显式记录时把默认值落进日志；**不投通知**——这不是一次用户发起的切换。
                    session.Append(new WorkingDirectoryChangeEvent(current));
                }
"""
FALLBACK_EVENT_OFF = """                // 变异 M1：不补记默认值。
"""
RECOVER = """            var original = session.Header.Cwd ?? DefaultDirectory;
            var restored = RequireDirectory(original, original, fileSystem, control);
            Commit(session, restored, recovered: true, control, notify);
            return restored;
"""
RECOVER_OFF = """            // 变异 M2：目录不在也照旧返回。
            return current;
"""
GATE = "        var gate = _gates.GetValue(session, static _ => new object());"
GATE_OFF = "        var gate = new object();  // 变异 M3：每次调用一把新锁，等于没有串行"
HOOK_ENSURE = "        Ensure(subject.Session, fileSystem, controller.Signal);"
HOOK_ENSURE_OFF = "        // 变异 M4：装配前不 ensure。"
HOOK_PREPEND = "args => OnAssemble(args, fileSystem), prepend: true"
HOOK_PREPEND_OFF = "args => OnAssemble(args, fileSystem), prepend: false"
NOTIFY = """        try
        {
            notify?.Invoke(text);
        }
        catch (Exception error)
        {
            _ctx.Logger.Log(
                LogLevel.Warning,
                $"working-directory: committed {Quote(directory)}, but could not queue its notice: {error}");
        }
"""
NOTIFY_OFF = """        notify?.Invoke(text);  // 变异 M6：通知失败让整次提交失败。
"""

# (label, anchor, replacement, expected)
MUTATIONS: list[tuple[str, str, str, set[str]]] = [
    ("M1", FALLBACK_EVENT, FALLBACK_EVENT_OFF, {"T2429"}),
    # T2433 的旁观监听器也读 ensure 后的目录，所以 M2/M4 是共同依赖，照实写全。
    ("M2", RECOVER, RECOVER_OFF, {"T2430", "T2432", "T2433"}),
    ("M3", GATE, GATE_OFF, {"T2431"}),
    ("M4", HOOK_ENSURE, HOOK_ENSURE_OFF, {"T2432", "T2433"}),
    ("M5", HOOK_PREPEND, HOOK_PREPEND_OFF, {"T2433"}),
    ("M6", NOTIFY, NOTIFY_OFF, {"T2434"}),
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
            encoding="utf-8", errors="replace", timeout=120,
        )
    except subprocess.TimeoutExpired:
        return -1, "TIMEOUT"
    return 0, proc.stdout + proc.stderr


def reds(output: str) -> set[str]:
    return {BY_FULL.get(full, full) for full in FAIL_RE.findall(output)}


def read(path: Path) -> str:
    with path.open("r", encoding="utf-8", newline="") as handle:
        return handle.read()


def write(path: Path, text: str) -> None:
    with path.open("w", encoding="utf-8", newline="") as handle:
        handle.write(text)


def main() -> int:
    original = read(SOURCE)
    problems = 0
    for label, anchor, replacement, _ in MUTATIONS:
        count = original.count(anchor)
        if count != 1:
            print(f"ANCHOR {label}: expected 1 hit, got {count}")
            problems += 1
        if anchor == replacement:
            print(f"NO-OP {label}")
            problems += 1
    if problems:
        print(f"ANCHOR CHECK problems={problems}")
        return 2

    rows: list[tuple[str, set[str], set[str], str]] = []
    try:
        for label, anchor, replacement, expected in MUTATIONS:
            write(SOURCE, original.replace(anchor, replacement, 1))
            try:
                build_code, build_out = build()
                if build_code != 0:
                    rows.append((label, expected, set(), "BUILD-FAIL"))
                    print(f"{label} BUILD-FAIL\n{build_out[-1500:]}")
                    continue
                run_code, output = run_all()
                (RAWS / f"mut725ensure_{label}.log").write_text(output, encoding="utf-8")
                actual = reds(output)
                verdict = "TIMEOUT" if run_code == -1 else "RED" if actual else "GREEN"
                rows.append((label, expected, actual, verdict))
                print(f"{label} {verdict} expected={sorted(expected)} actual={sorted(actual)}")
            finally:
                write(SOURCE, original)
    finally:
        write(SOURCE, original)

    restore_code, restore_out = build()
    restore_run, restore_output = run_all() if restore_code == 0 else (1, "")
    baseline_ok = (
        restore_code == 0
        and restore_run == 0
        and not reds(restore_output)
        and re.search(r"(?:Total:|总计:)\s*27\b", restore_output) is not None
    )
    print(f"RESTORE build={restore_code} run={restore_run} baseline_ok={baseline_ok}")
    if not baseline_ok:
        print(restore_out[-1000:])
        print(restore_output[-1000:])

    print("\n=== VERDICT TABLE ===")
    all_ok = True
    red = green = other = 0
    for label, expected, actual, verdict in rows:
        missed = sorted(expected - actual)
        extra = sorted(actual - expected)
        ok = verdict == "RED" and not missed and not extra
        all_ok &= ok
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
        f"{'ALL DISCRIMINATING' if all_ok else 'NEEDS WORK'} "
        f"problems={problems} restore_ok={baseline_ok}"
    )
    return 0 if all_ok and baseline_ok and problems == 0 else 1


if __name__ == "__main__":
    sys.exit(main())
