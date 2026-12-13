r"""§1052 定向变异：POSIX 具体信号判据各有牙齿。

判据：Dsh.Sdk.Client.Tests 的 SdkProcessSignalsTests（7 条，Windows 上 1 条 Skip）。

  M1052-A SIGTERM 信号号从 15 改成 9 → SignalNamesResolveToTheExactPosixNumbers 红。
  M1052-B SIGKILL 信号号从 9 改成 15 → 同上红。
  M1052-C POSIX / Windows 平台分支取反 → 平台相关判据成片红（collateral 按实测）。
  M1052-D POSIX 信号发送改成一律 refused → 转发判据红。
  M1052-E Windows 强制终止不真的杀进程 → 两条 Windows 判据红。
  M1052-F POSIX 发送转给错误 pid → pid 转发判据红。
  M1052-G Windows 未知信号不拒绝 → 名字守卫判据红。

用法：python porting/scripts/mut_sdk_client_signals.py [M1052-A ...]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path("E:/GitHub/deepseek-harness-dotnet")
SIGNALS = REPO / "src/Dsh.Sdk.Client/SdkProcessSignals.cs"
PROJECT = REPO / "test/Dsh.Sdk.Client.Tests/Dsh.Sdk.Client.Tests.csproj"
LOGDIR = Path(os.environ.get("TEMP", r"C:/Users/geffz/AppData/Local/Temp"))

# ---- 锚点 ---------------------------------------------------------------
TERM_NUMBER = r"    public const int TermNumber = 15;"
TERM_NUMBER_OFF = r"    public const int TermNumber = 9;"

KILL_NUMBER = r"    public const int KillNumber = 9;"
KILL_NUMBER_OFF = r"    public const int KillNumber = 15;"

PLATFORM_BRANCH = r"            if (_isWindows)"
PLATFORM_BRANCH_OFF = r"            if (!_isWindows)"

POSIX_SEND = r"            return _sender.Send(_pid, signal);"
POSIX_SEND_OFF = r"            return false;"

POSIX_PID = r"            return _sender.Send(_pid, signal);"
POSIX_PID_OFF = r"            return _sender.Send(0, signal);"

TREE_KILL = r"""                _killTree();
                return true;
"""
TREE_KILL_OFF = r"""                // forced termination removed
                return true;
"""

NAME_GUARD = r"                if (signal is not (SdkSignals.Term or SdkSignals.Kill)) return false;"
NAME_GUARD_OFF = r"                // unknown-signal guard removed"


def replace_once(text: str, old: str, new: str) -> str:
    if text.count(old) != 1:
        raise SystemExit(f"anchor count {text.count(old)} for {old[:60]!r}")
    return text.replace(old, new, 1)


MUTATIONS = [
    ("M1052-A", lambda t: replace_once(t, TERM_NUMBER, TERM_NUMBER_OFF),
     {"SdkProcessSignalsTests.SignalNamesResolveToTheExactPosixNumbers"}),
    ("M1052-B", lambda t: replace_once(t, KILL_NUMBER, KILL_NUMBER_OFF),
     {"SdkProcessSignalsTests.SignalNamesResolveToTheExactPosixNumbers"}),
    ("M1052-C", lambda t: replace_once(t, PLATFORM_BRANCH, PLATFORM_BRANCH_OFF),
     {"SdkProcessSignalsTests.PosixKillForwardsPidAndTheExactSignalName",
      "SdkProcessSignalsTests.PosixKillReportsRefusalWithoutFallingBackToTreeKill",
      "SdkProcessSignalsTests.WindowsMapsBothSignalsToTheSameForcedTermination",
      "SdkProcessSignalsTests.ForcedTerminationFailureIsReportedAsRefused",
      "SdkProcessSignalsTests.UnknownSignalIsRefusedBeforeAnyOsCall"}),
    ("M1052-D", lambda t: replace_once(t, POSIX_SEND, POSIX_SEND_OFF),
     {"SdkProcessSignalsTests.PosixKillForwardsPidAndTheExactSignalName"}),
    ("M1052-E", lambda t: replace_once(t, TREE_KILL, TREE_KILL_OFF),
     {"SdkProcessSignalsTests.WindowsMapsBothSignalsToTheSameForcedTermination",
      "SdkProcessSignalsTests.ForcedTerminationFailureIsReportedAsRefused"}),
    ("M1052-F", lambda t: replace_once(t, POSIX_PID, POSIX_PID_OFF),
     {"SdkProcessSignalsTests.PosixKillForwardsPidAndTheExactSignalName",
      "SdkProcessSignalsTests.PosixKillReportsRefusalWithoutFallingBackToTreeKill"}),
    ("M1052-G", lambda t: replace_once(t, NAME_GUARD, NAME_GUARD_OFF),
     {"SdkProcessSignalsTests.UnknownSignalIsRefusedBeforeAnyOsCall"}),
]


def build() -> tuple[int, str]:
    proc = subprocess.run(
        ["dotnet", "build", str(PROJECT), "--nologo", "--no-restore"],
        cwd=str(REPO), capture_output=True, text=True,
        encoding="utf-8", errors="replace",
    )
    return proc.returncode, proc.stdout + proc.stderr


def run() -> tuple[int, str]:
    proc = subprocess.run(
        ["dotnet", "test", str(PROJECT), "--no-build",
         "--logger", "console;verbosity=minimal"],
        cwd=str(REPO), capture_output=True, text=True,
        encoding="utf-8", errors="replace", timeout=180,
    )
    return proc.returncode, proc.stdout + proc.stderr


FAIL_RE = re.compile(r"失败\s+Dsh\.Sdk\.Client\.Tests\.(\w+)\.(\w+)(?:\(([^)]*)\))?")


def red_cases(output: str) -> set[str]:
    found: set[str] = set()
    for line in output.splitlines():
        if "失败 " not in line and "[FAIL]" not in line:
            continue
        match = FAIL_RE.search(line)
        if match:
            cls, method, _ = match.groups()
            found.add(f"{cls}.{method}")
    return found


def read(path: Path) -> tuple[str, str]:
    raw = path.read_bytes()
    newline = "\r\n" if b"\r\n" in raw else "\n"
    return raw.decode("utf-8").replace("\r\n", "\n"), newline


def write(path: Path, text: str, newline: str) -> None:
    payload = text.replace("\r\n", "\n").replace("\n", newline).encode("utf-8")
    tmp = path.with_name(path.name + ".muttmp")
    tmp.write_bytes(payload)
    os.replace(tmp, path)


def main() -> int:
    base, newline = read(SIGNALS)
    anchors = [
        TERM_NUMBER, KILL_NUMBER, PLATFORM_BRANCH, POSIX_SEND,
        TREE_KILL, NAME_GUARD,
    ]
    counts = [base.count(a) for a in anchors]
    if any(c != 1 for c in counts):
        print(f"ANCHOR {counts}")
        return 2

    only = {arg for arg in sys.argv[1:] if arg.startswith("M1052")}
    rows = []
    try:
        for label, transform, expected in MUTATIONS:
            if only and label not in only:
                continue
            mutated = transform(base)
            write(SIGNALS, mutated, newline)
            try:
                code, out = build()
                if code != 0:
                    rows.append((label, "INVALID_BUILD", set(), expected, set()))
                    print(f"{label} INVALID_BUILD\n{out[-1200:]}")
                    continue
                run_code, output = run()
                (LOGDIR / f"mut1052_{label}.log").write_text(output, encoding="utf-8")
                actual = red_cases(output)
                verdict = "TIMEOUT" if run_code < 0 else "RED" if actual else "FAKE_GREEN"
                missed = expected - actual
                rows.append((label, verdict, actual, expected, missed))
                print(f"{label} {verdict} actual={sorted(actual)} missed={sorted(missed)}")
            finally:
                write(SIGNALS, base, newline)
    finally:
        write(SIGNALS, base, newline)

    code, out = build()
    run_code, output = run() if code == 0 else (1, "")
    baseline_ok = (
        code == 0 and run_code == 0
        and "已通过!" in output
        and "失败:     0" in output
        and re.search(r"总计:\s*78", output) is not None
    )
    print(f"RESTORE build={code} run={run_code} baseline_ok={baseline_ok}")
    if not baseline_ok:
        print(out[-800:])
        print(output[-800:])

    ok = baseline_ok
    for label, verdict, actual, expected, missed in rows:
        good = verdict == "RED" and not missed
        # collateral 不等于失败：只要求每个变异至少有一条判据打中，且预期集合全部覆盖。
        ok &= good
        print(f"{label}: {verdict} missed={sorted(missed)} {'OK' if good else 'NOT-DISCRIMINATING'}")
    print("ALL DISCRIMINATING" if ok else "NEEDS WORK")
    return 0 if ok else 1


if __name__ == "__main__":
    sys.exit(main())
