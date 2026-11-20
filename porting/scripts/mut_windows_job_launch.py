r"""§507 定向变异：Windows Job runner 的事件编排（WindowsJobLaunch）。

只改 src/Dsh.Tools/WindowsJobLaunch.cs，只跑 Dsh.Tools.Tests.exe 的目标类。

M1 正常退出不等 IPC 就结算、M2 断连后仍等 IPC、M3 退出状态只写 exit code、
M4 非零退出不失败、M5 重复结果不拒、M6 坏结果不杀、M7 spawn 前 error 也拒 range、
M8 spawn 后 error 只拒 direct、M9 start 消息不带 cwd、M10 start 消息不带 env、
M11 control 不传、M12 send 失败不杀、M13 send 抛不杀、
M14 ignore stdin 仍给句柄、M15 直接结果晚到不结算、M16 失败路径不设 rangeExit。

用法：python porting/scripts/mut_windows_job_launch.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
import time
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {"wjl": REPO / "src/Dsh.Tools/WindowsJobLaunch.cs"}
PROJECT = REPO / "test/Dsh.Tools.Tests/Dsh.Tools.Tests.csproj"
EXE = REPO / "test/Dsh.Tools.Tests/bin/Debug/net11.0/Dsh.Tools.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C:/Users/geffz/AppData/Local/Temp"))

TESTS = {
    "T848": "WindowsJobLaunchTests.ATargetExitResolvesDirectAndACleanCloseSettlesTheRange",
    "T849": "WindowsJobLaunchTests.ADirectResultMayArriveAfterTheProcessExits",
    "T850": "WindowsJobLaunchTests.ACleanExitWithADisconnectButNoResultIsAFailure",
    "T851": "WindowsJobLaunchTests.AnAbnormalRunnerExitNamesItsStatus",
    "T852": "WindowsJobLaunchTests.ALatchedTargetExitKeepsItsOutcomeEvenWhenTheRunnerThenFails",
    "T853": "WindowsJobLaunchTests.AStartCancellationIsRestoredToTheOriginalReason",
    "T854": "WindowsJobLaunchTests.AStrictProviderErrorIsNotReplacedByTheCancellationReason",
    "T855": "WindowsJobLaunchTests.ADuplicateDirectResultFailsClosedAndKillsTheRunner",
    "T856": "WindowsJobLaunchTests.AMalformedDirectResultFailsClosed",
    "T857": "WindowsJobLaunchTests.AnErrorBeforeSpawnRejectsOnlyTheDirectResult",
    "T858": "WindowsJobLaunchTests.AnErrorAfterSpawnRejectsBothDirectAndRange",
    "T859": "WindowsJobLaunchTests.ASpawnSendsTheStartMessageWithCwdAndEnvironment",
    "T860": "WindowsJobLaunchTests.AControlRequestIsCarriedIntoTheStartMessage",
    "T861": "WindowsJobLaunchTests.AStartSendFailureFailsBothAndKillsTheRunner",
    "T862": "WindowsJobLaunchTests.AThrownStartSendFailsBothAndKillsTheRunner",
    "T863": "WindowsJobLaunchTests.AnIgnoredStdinYieldsNoStdinHandle",
    "T864": "WindowsJobLaunchTests.APipedStdinYieldsTheFdFourHandle",
}
BY_FULL = {"Dsh.Tools.Tests." + name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(
    r"^\s+(Dsh\.Tools\.Tests\.WindowsJobLaunchTests\.[A-Za-z0-9_]+)(?:\(.*\))? \[FAIL\]",
    re.M,
)

# ── M1 正常退出不等 IPC 就结算 ────────────────────────────────────────
WAIT_IPC = """                // 私有 IPC 结果可能晚于进程退出通知到达。
                if (!ipcDisconnected)
                {
                    return;
                }"""
WAIT_IPC_OFF = """                // 不等待（变异体仍读一下，否则 CS0219）。
                _ = ipcDisconnected;"""

# ── M2 断连后仍等 IPC ─────────────────────────────────────────────────
DISCONNECT_GATE = "                if (!ipcDisconnected)"
DISCONNECT_GATE_OFF = "                if (ipcDisconnected || true)"

# ── M3 退出状态只写 exit code ─────────────────────────────────────────
STATUS_TEXT = """            var status = exit.Signal is not null
                ? "signal " + exit.Signal
                : exit.ExitCode is null
                    ? "without an exit status"
                    : "exit code " + exit.ExitCode.Value.ToString(CultureInfo.InvariantCulture);"""
STATUS_TEXT_OFF = """            var status = "exit code " + (exit.ExitCode ?? 0).ToString(CultureInfo.InvariantCulture);"""

# ── M4 非零退出不失败 ─────────────────────────────────────────────────
ZERO_GATE = "            if (exit.ExitCode == 0 && exit.Signal is null)"
ZERO_GATE_OFF = "            if (exit.ExitCode is not null || exit.Signal is null)"

# ── M5 重复结果不拒 ───────────────────────────────────────────────────
DUP_GATE = """            if (directResultType is not null)
            {
                FailInfrastructure(new IOException(
                    "subprocess-local: Windows runner emitted more than one direct result"));
                owner.TerminateForHostExit();
                return;
            }"""
DUP_GATE_OFF = """            if (directResultType is null && false)
            {
                return;
            }"""

# ── M6 坏结果不杀 ─────────────────────────────────────────────────────
BAD_RESULT_KILL = """            catch (Exception error)
            {
                FailInfrastructure(error);
                owner.TerminateForHostExit();
                return;
            }"""
BAD_RESULT_KILL_OFF = """            catch (Exception error)
            {
                FailInfrastructure(error);
                return;
            }"""

# ── M7 spawn 前 error 也拒 range ──────────────────────────────────────
PRE_SPAWN = """            if (!runnerSpawned)
            {
                // 根本没起来：没有范围要等。
                _ = direct.TrySetException(error);
                _ = rangeExit.TrySetResult();
                return;
            }"""
PRE_SPAWN_OFF = """            if (!runnerSpawned)
            {
                FailInfrastructure(error);
                return;
            }"""

# ── M8 spawn 后 error 只拒 direct ─────────────────────────────────────
POST_SPAWN = """            FailInfrastructure(error);
        });

        process.OnExit("""
POST_SPAWN_OFF = """            _ = direct.TrySetException(error);
        });

        process.OnExit("""

# ── M9 start 消息不带 cwd ─────────────────────────────────────────────
START_CWD = 'new WindowsStartRequest(spec.Cwd, targetEnvironment, spec.StdioControl ? "pipe" : null)'
START_CWD_OFF = 'new WindowsStartRequest(string.Empty, targetEnvironment, spec.StdioControl ? "pipe" : null)'

# ── M10 start 消息不带 env ────────────────────────────────────────────
START_ENV = 'new WindowsStartRequest(spec.Cwd, targetEnvironment, spec.StdioControl ? "pipe" : null)'
START_ENV_OFF = 'new WindowsStartRequest(spec.Cwd, new Dictionary<string, string>(), spec.StdioControl ? "pipe" : null)'

# ── M11 control 不传 ──────────────────────────────────────────────────
START_CONTROL = 'spec.StdioControl ? "pipe" : null)'
START_CONTROL_OFF = 'null)'

# ── M12 send 失败不杀 ─────────────────────────────────────────────────
SEND_KILL = """                    FailInfrastructure(error);
                    owner.TerminateForHostExit();"""
SEND_KILL_OFF = """                    FailInfrastructure(error);"""

# ── M13 send 抛不杀 ───────────────────────────────────────────────────
THROW_KILL = """            catch (Exception error)
            {
                FailInfrastructure(error);
                owner.TerminateForHostExit();
            }
        });"""
THROW_KILL_OFF = """            catch (Exception error)
            {
                FailInfrastructure(error);
            }
        });"""

# ── M14 ignore stdin 仍给句柄 ─────────────────────────────────────────
STDIN_IGNORE = "            Stdin: spec.StdinIsIgnore ? null : process.GetStdio(4),"
STDIN_IGNORE_OFF = "            Stdin: process.GetStdio(4),"

# ── M16 失败路径不设 rangeExit ────────────────────────────────────────
FAIL_BOTH = """            _ = direct.TrySetException(error);
            _ = rangeExit.TrySetException(error);"""
FAIL_BOTH_OFF = """            _ = direct.TrySetException(error);"""

MUTATIONS = [
    ("M1", "wjl", WAIT_IPC, WAIT_IPC_OFF, {"T849"}),
    ("M2", "wjl", DISCONNECT_GATE, DISCONNECT_GATE_OFF, {"T850"}),
    ("M3", "wjl", STATUS_TEXT, STATUS_TEXT_OFF, {"T851"}),
    ("M4", "wjl", ZERO_GATE, ZERO_GATE_OFF, {"T851", "T852"}),
    ("M5", "wjl", DUP_GATE, DUP_GATE_OFF, {"T855"}),
    ("M6", "wjl", BAD_RESULT_KILL, BAD_RESULT_KILL_OFF, {"T856"}),
    ("M7", "wjl", PRE_SPAWN, PRE_SPAWN_OFF, {"T857"}),
    ("M8", "wjl", POST_SPAWN, POST_SPAWN_OFF, {"T858"}),
    ("M9", "wjl", START_CWD, START_CWD_OFF, {"T859"}),
    ("M10", "wjl", START_ENV, START_ENV_OFF, {"T859"}),
    ("M11", "wjl", START_CONTROL, START_CONTROL_OFF, {"T860"}),
    ("M12", "wjl", SEND_KILL, SEND_KILL_OFF, {"T861"}),
    ("M13", "wjl", THROW_KILL, THROW_KILL_OFF, {"T862"}),
    ("M14", "wjl", STDIN_IGNORE, STDIN_IGNORE_OFF, {"T863"}),
    ("M16", "wjl", FAIL_BOTH, FAIL_BOTH_OFF, {"T850", "T851", "T852", "T855", "T858", "T861"}),
]


def build() -> tuple[int, str]:
    proc = subprocess.run(
        ["dotnet", "build", str(PROJECT), "--no-restore"], cwd=str(REPO), capture_output=True,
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
            [str(EXE), "-class", "Dsh.Tools.Tests.WindowsJobLaunchTests"],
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
                (RAWS / f"mut507_{label}.log").write_text(outs[0][1], encoding="utf-8")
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
        and all("Total: 19" in out for _, out in restore_outs)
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
