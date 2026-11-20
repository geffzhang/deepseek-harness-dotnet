r"""§494 定向变异：Windows Job runner 的持有者七条语义（WindowsJobOwner）。

只改 src/Dsh.Tools/WindowsJobOwner.cs，只跑 Dsh.Tools.Tests.exe。

M1 取消原因每次都覆盖、M2 取消原因用 null 判空（丢掉「记过 null」）、
M3 终止每次都投递、M4 断连仍投递、M5 断连时不记 reason、
M6 回调失败只上报不强杀、M7 同步抛只上报不强杀、
M8 宿主退出强杀不上报（反例注入）、M9 kill 失败冒泡、M10 结果已到仍报投递失败、
M11 成功回执也报故障、M12 未 signal 也还原取消 reason、
M13 非取消错误也还原、M14 严格形状放宽（code 可为非 null）、
M15 严格形状放宽（message 任意）、M16 waitForExit 吞掉失败、
M17 构造不观察未处理拒绝。

用法：python porting/scripts/mut_windows_job_owner.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
import time
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {"wjo": REPO / "src/Dsh.Tools/WindowsJobOwner.cs"}
PROJECT = REPO / "test/Dsh.Tools.Tests/Dsh.Tools.Tests.csproj"
EXE = REPO / "test/Dsh.Tools.Tests/bin/Debug/net11.0/Dsh.Tools.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C:/Users/geffz/AppData/Local/Temp"))

TESTS = {
    "T701": "WindowsJobOwnerTests.TheCancellationReasonIsLatchedOnTheFirstSignalOnly",
    "T702": "WindowsJobOwnerTests.ALaterNullReasonDoesNotOverwriteTheLatchedOne",
    "T703": "WindowsJobOwnerTests.TerminationIsDeliveredExactlyOnceAcrossRepeatedSignals",
    "T704": "WindowsJobOwnerTests.ASignalOnADisconnectedRunnerDeliversNothingButStillLatchesTheReason",
    "T705": "WindowsJobOwnerTests.ACallbackDeliveryFailureFailsInfrastructureAndKillsTheRunner",
    "T706": "WindowsJobOwnerTests.ASynchronousSendThrowFailsInfrastructureAndKillsTheRunner",
    "T707": "WindowsJobOwnerTests.TerminateForHostExitUsesSynchronousSigkill",
    "T708": "WindowsJobOwnerTests.TerminateForHostExitSwallowsAKillFailure",
    "T709": "WindowsJobOwnerTests.ADelayedDeliveryFailureIsIgnoredOnceADirectResultHasArrived",
    "T710": "WindowsJobOwnerTests.ADelayedDeliveryFailureIsReportedWhenNoDirectResultHasArrived",
    "T711": "WindowsJobOwnerTests.ASuccessfulDeliveryDoesNotFailOrKill",
    "T712": "WindowsJobOwnerTests.AStartCancellationIsMappedBackToTheLatchedReason",
    "T713": "WindowsJobOwnerTests.AnExplicitNullReasonIsPreservedRatherThanTreatedAsUnset",
    "T714": "WindowsJobOwnerTests.AnImplicitReasonMapsBackToNull",
    "T715": "WindowsJobOwnerTests.AStrictProviderErrorIsNotMappedEvenAfterATerminationRequest",
    "T716": "WindowsJobOwnerTests.WithoutASignalEvenACancellationErrorIsNotMapped",
    "T717": "WindowsJobOwnerTests.TheCancellationShapeRequiresEveryOptionalFieldToBeAbsent",
    "T718": "WindowsJobOwnerTests.WaitForExitCompletesWithTheRunnerExit",
    "T719": "WindowsJobOwnerTests.WaitForExitPropagatesTheRunnerExitFailure",
    "T720": "WindowsJobOwnerTests.TheCancellationShapeRequiresTheExactNameAndMessage",
}
BY_FULL = {"Dsh.Tools.Tests." + name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(
    r"^\s+(Dsh\.Tools\.Tests\.WindowsJobOwnerTests\.[A-Za-z0-9_]+)(?:\(.*\))? \[FAIL\]",
    re.M,
)

# ── M1 取消原因每次覆盖 ────────────────────────────────────────────────
LATCH_REASON = """        if (!_cancellationReasonSet)
        {
            _cancellationReason = cancellationReason;
            _cancellationReasonSet = true;
        }
"""
LATCH_REASON_OFF = """        _cancellationReason = cancellationReason;
        _cancellationReasonSet = true;
"""

# ── M2 用 null 判「记过没有」────────────────────────────────────────────
LATCH_BOOL = "        return _cancellationReasonSet && IsWindowsStartCancellationError(serialized)"
LATCH_BOOL_OFF = "        return _cancellationReason is not null && IsWindowsStartCancellationError(serialized)"

# ── M3 终止每次都投递 ──────────────────────────────────────────────────
TERM_LATCH = """        if (_terminationSent || !_runner.Connected)
        {
            return;
        }

        _terminationSent = true;
"""
TERM_LATCH_OFF = """        if (!_runner.Connected)
        {
            return;
        }

        _terminationSent = true;
"""

# ── M4 断连仍投递 ──────────────────────────────────────────────────────
CONNECTED_GATE = """        if (_terminationSent || !_runner.Connected)
        {
            return;
        }
"""
CONNECTED_GATE_OFF = """        if (_terminationSent)
        {
            return;
        }
"""

# ── M5 断连时不记 reason（门挪到 latch 之前）───────────────────────────
REASON_BEFORE_GATE = """        if (!_cancellationReasonSet)
        {
            _cancellationReason = cancellationReason;
            _cancellationReasonSet = true;
        }

        if (_terminationSent || !_runner.Connected)
        {
            return;
        }
"""
REASON_BEFORE_GATE_OFF = """        if (_terminationSent || !_runner.Connected)
        {
            return;
        }

        if (!_cancellationReasonSet)
        {
            _cancellationReason = cancellationReason;
            _cancellationReasonSet = true;
        }
"""

# ── M6 回调失败只上报不强杀 ────────────────────────────────────────────
CALLBACK_KILL = """                    _failInfrastructure(error);
                    TerminateForHostExit();"""
CALLBACK_KILL_OFF = """                    _failInfrastructure(error);"""

# ── M7 同步抛只上报不强杀 ──────────────────────────────────────────────
THROW_KILL = """        catch (Exception error)
        {
            _failInfrastructure(error);
            TerminateForHostExit();
        }"""
THROW_KILL_OFF = """        catch (Exception error)
        {
            _failInfrastructure(error);
        }"""

# ── M8 宿主退出强杀前先上报（反例注入，判据断言 failures 为空）─────────
HOST_KILL = """        try
        {
            _runner.Kill("SIGKILL");
        }
        catch (Exception)
        {
            // Host exit continues with other live runners.
        }"""
HOST_KILL_OFF = """        _failInfrastructure(new InvalidOperationException("host exit"));
        try
        {
            _runner.Kill("SIGKILL");
        }
        catch (Exception)
        {
            // Host exit continues with other live runners.
        }"""

# ── M9 kill 失败冒泡 ───────────────────────────────────────────────────
KILL_SWALLOW = """        catch (Exception)
        {
            // Host exit continues with other live runners.
        }"""
KILL_SWALLOW_OFF = """        catch (Exception)
        {
            throw;
        }"""

# ── M10 结果已到仍报投递失败 ───────────────────────────────────────────
RESULT_GUARD = """                    if (error is null || _directResultType() is not null)
                    {
                        return;
                    }
"""
RESULT_GUARD_OFF = """                    if (error is null)
                    {
                        return;
                    }
"""

# ── M11 成功回执也报故障 ───────────────────────────────────────────────
# ⚠️ 锚点连 _failInfrastructure(error) 一起换：只去掉 `error is null` 门会让
#    error 的可空状态传进 Action<Exception> ⇒ CS8604（编译失败冒充红单）。
CALLBACK_BODY = """                    if (error is null || _directResultType() is not null)
                    {
                        return;
                    }

                    _failInfrastructure(error);
                    TerminateForHostExit();"""
CALLBACK_BODY_OFF = """                    if (_directResultType() is not null)
                    {
                        return;
                    }

                    _failInfrastructure(error ?? new Exception("delivery failed"));
                    TerminateForHostExit();"""

# ── M12 未 signal 也还原取消 reason ────────────────────────────────────
MAP_LATCH = "        return _cancellationReasonSet && IsWindowsStartCancellationError(serialized)"
MAP_LATCH_OFF = "        return IsWindowsStartCancellationError(serialized)"

# ── M13 非取消错误也还原 ───────────────────────────────────────────────
MAP_SHAPE = "        return _cancellationReasonSet && IsWindowsStartCancellationError(serialized)"
MAP_SHAPE_OFF = "        return _cancellationReasonSet"

# ── M14 严格形状放宽：code 可为非 null ─────────────────────────────────
SHAPE_CODE = "            && error.Code is null"
SHAPE_CODE_OFF = "            && true"

# ── M15 严格形状放宽：message 任意 ─────────────────────────────────────
SHAPE_MSG = '            && error.Message == "subprocess target start was cancelled"'
SHAPE_MSG_OFF = "            && error.Message is not null"

# ── M16 waitForExit 吞掉失败 ───────────────────────────────────────────
WAIT_RETURN = "    public Task WaitForExitAsync() => _exited;"
WAIT_RETURN_OFF = """    public async Task WaitForExitAsync()
    {
        try
        {
            await _exited;
        }
        catch (Exception)
        {
            // swallow
        }
    }"""


MUTATIONS = [
    ("M1", "wjo", LATCH_REASON, LATCH_REASON_OFF, {"T701", "T702", "T713"}),
    ("M2", "wjo", LATCH_BOOL, LATCH_BOOL_OFF, {"T713", "T714"}),
    ("M3", "wjo", TERM_LATCH, TERM_LATCH_OFF, {"T703"}),
    ("M4", "wjo", CONNECTED_GATE, CONNECTED_GATE_OFF, {"T704"}),
    ("M5", "wjo", REASON_BEFORE_GATE, REASON_BEFORE_GATE_OFF, {"T704"}),
    ("M6", "wjo", CALLBACK_KILL, CALLBACK_KILL_OFF, {"T705", "T710"}),
    ("M7", "wjo", THROW_KILL, THROW_KILL_OFF, {"T706"}),
    ("M8", "wjo", HOST_KILL, HOST_KILL_OFF, {"T705", "T706", "T707", "T708", "T710"}),
    ("M9", "wjo", KILL_SWALLOW, KILL_SWALLOW_OFF, {"T708"}),
    ("M10", "wjo", RESULT_GUARD, RESULT_GUARD_OFF, {"T709"}),
    ("M11", "wjo", CALLBACK_BODY, CALLBACK_BODY_OFF, {"T711"}),
    ("M12", "wjo", MAP_LATCH, MAP_LATCH_OFF, {"T716"}),
    ("M13", "wjo", MAP_SHAPE, MAP_SHAPE_OFF, {"T715"}),
    ("M14", "wjo", SHAPE_CODE, SHAPE_CODE_OFF, {"T717"}),
    ("M15", "wjo", SHAPE_MSG, SHAPE_MSG_OFF, {"T720"}),
    ("M16", "wjo", WAIT_RETURN, WAIT_RETURN_OFF, {"T719"}),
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
            [str(EXE), "-class", "Dsh.Tools.Tests.WindowsJobOwnerTests"], cwd=str(REPO), capture_output=True, text=True,
            encoding="utf-8", errors="replace", timeout=400,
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
                (RAWS / f"mut494_{label}.log").write_text(outs[0][1], encoding="utf-8")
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
        and all("Total: 22" in out for _, out in restore_outs)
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
