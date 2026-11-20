r"""§501 定向变异：Linux execve 的决策半边（LinuxExecveBinding）。

只改 src/Dsh.Tools/LinuxExecveBinding.cs，只跑 Dsh.Tools.Tests.exe 的目标类。

M1 不清 cloexec 直接 execve、M2 读标志失败仍继续、M3 清标志失败仍继续、
M4 不清就跳过（flags==0 也清）、M5 清位用 | 而不是 &~、M6 控制通道 fd 写错、
M7 argv 不补 null、M8 envp 不补 null、M9 env 用 ':' 而不是 '='、
M10 errno 不取负、M11 未知 errno 猜成 ENOENT、M12 错误消息不含 path。

用法：python porting/scripts/mut_linux_execve.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
import time
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {"lex": REPO / "src/Dsh.Tools/LinuxExecveBinding.cs"}
PROJECT = REPO / "test/Dsh.Tools.Tests/Dsh.Tools.Tests.csproj"
EXE = REPO / "test/Dsh.Tools.Tests/bin/Debug/net11.0/Dsh.Tools.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C:/Users/geffz/AppData/Local/Temp"))

TESTS = {
    "T795": "LinuxExecveBindingTests.ClearsCloseOnExecOnInheritedStreamsAndReportsExecveErrno",
    "T796": "LinuxExecveBindingTests.ADescriptorWithoutCloseOnExecIsNotRewritten",
    "T797": "LinuxExecveBindingTests.OnlyTheCloseOnExecBitIsCleared",
    "T798": "LinuxExecveBindingTests.TheControlDescriptorIsUntouchedWithoutAControlPipe",
    "T799": "LinuxExecveBindingTests.AFailureToReadDescriptorFlagsAbortsBeforeReplacingTheProcess",
    "T800": "LinuxExecveBindingTests.AFailureToClearCloseOnExecAbortsBeforeReplacingTheProcess",
    "T801": "LinuxExecveBindingTests.TheErrnoBecomesANegativeLibuvCode",
    "T802": "LinuxExecveBindingTests.AnUnknownErrnoIsReportedAsUnknownRatherThanGuessed",
}
BY_FULL = {"Dsh.Tools.Tests." + name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(
    r"^\s+(Dsh\.Tools\.Tests\.LinuxExecveBindingTests\.[A-Za-z0-9_]+)(?:\(.*\))? \[FAIL\]",
    re.M,
)

# ── M1 不清 cloexec 直接 execve ────────────────────────────────────────
CLEAR_LOOP = """        foreach (var descriptor in descriptors)
        {
            var flags = seams.Fcntl(descriptor, GetFileDescriptorFlags, 0);
            if (flags == -1)
            {
                throw NodeError(seams.Errno(), "fcntl", null);
            }

            // 已经是 0 就不用清（上游 `if ((flags & FD_CLOEXEC) === 0) continue`）。
            if ((flags & CloseOnExec) == 0)
            {
                continue;
            }

            if (seams.Fcntl(descriptor, SetFileDescriptorFlags, flags & ~CloseOnExec) == -1)
            {
                throw NodeError(seams.Errno(), "fcntl", null);
            }
        }"""
CLEAR_LOOP_OFF = """        _ = descriptors;"""

# ── M2 读标志失败仍继续 ────────────────────────────────────────────────
READ_FAIL = """            if (flags == -1)
            {
                throw NodeError(seams.Errno(), "fcntl", null);
            }"""
READ_FAIL_OFF = """            if (flags == -1)
            {
                continue;
            }"""

# ── M3 清标志失败仍继续 ────────────────────────────────────────────────
SET_FAIL = """            if (seams.Fcntl(descriptor, SetFileDescriptorFlags, flags & ~CloseOnExec) == -1)
            {
                throw NodeError(seams.Errno(), "fcntl", null);
            }"""
SET_FAIL_OFF = """            _ = seams.Fcntl(descriptor, SetFileDescriptorFlags, flags & ~CloseOnExec);"""

# ── M4 flags==0 也清 ───────────────────────────────────────────────────
SKIP_ZERO = """            if ((flags & CloseOnExec) == 0)
            {
                continue;
            }"""
SKIP_ZERO_OFF = """            if (flags < 0)
            {
                continue;
            }"""

# ── M5 清位用 | ────────────────────────────────────────────────────────
CLEAR_BIT = "flags & ~CloseOnExec"
CLEAR_BIT_OFF = "flags | CloseOnExec"

# ── M6 控制通道 fd 写错 ────────────────────────────────────────────────
CONTROL_FD = "        var descriptors = control\n            ? [.. StandardFileDescriptors, ControlFileDescriptor]\n            : StandardFileDescriptors;"
CONTROL_FD_OFF = "        var descriptors = control\n            ? [.. StandardFileDescriptors, 8]\n            : StandardFileDescriptors;"

# ── M7 argv 不补 null ──────────────────────────────────────────────────
ARGV_NULL = "        nativeArgv.Add(null);"
ARGV_NULL_OFF = "        _ = nativeArgv.Count;"

# ── M8 envp 不补 null ──────────────────────────────────────────────────
ENV_NULL = "        nativeEnvironment.Add(null);"
ENV_NULL_OFF = "        _ = nativeEnvironment.Count;"

# ── M9 env 用 ':' ─────────────────────────────────────────────────────
ENV_JOIN = '            nativeEnvironment.Add(key + "=" + value);'
ENV_JOIN_OFF = '            nativeEnvironment.Add(key + ":" + value);'

# ── M10 errno 不取负 ───────────────────────────────────────────────────
NEGATE = "        var uvError = -errno;"
NEGATE_OFF = "        var uvError = errno;"

# ── M11 未知 errno 猜成 ENOENT ─────────────────────────────────────────
UNKNOWN = '        var code = ErrnoNames.TryGetValue(errno, out var name) ? name : "UNKNOWN";'
UNKNOWN_OFF = '        var code = ErrnoNames.TryGetValue(errno, out var name) ? name : "ENOENT";'

# ── M12 错误消息不含 path ──────────────────────────────────────────────
SUBJECT = '        var subject = path is null ? syscall : $"{syscall} \'{path}\'";'
SUBJECT_OFF = '        var subject = syscall;'

MUTATIONS = [
    ("M1", "lex", CLEAR_LOOP, CLEAR_LOOP_OFF, {"T795", "T796", "T797", "T799", "T800"}),
    ("M2", "lex", READ_FAIL, READ_FAIL_OFF, {"T799"}),
    ("M3", "lex", SET_FAIL, SET_FAIL_OFF, {"T800"}),
    ("M4", "lex", SKIP_ZERO, SKIP_ZERO_OFF, {"T795", "T796", "T797"}),
    ("M5", "lex", CLEAR_BIT, CLEAR_BIT_OFF, {"T795", "T797", "T800"}),
    ("M6", "lex", CONTROL_FD, CONTROL_FD_OFF, {"T795"}),
    ("M7", "lex", ARGV_NULL, ARGV_NULL_OFF, {"T795"}),
    ("M8", "lex", ENV_NULL, ENV_NULL_OFF, {"T795"}),
    ("M9", "lex", ENV_JOIN, ENV_JOIN_OFF, {"T795"}),
    ("M10", "lex", NEGATE, NEGATE_OFF, {"T795", "T799", "T800", "T801", "T802"}),
    ("M11", "lex", UNKNOWN, UNKNOWN_OFF, {"T802"}),
    ("M12", "lex", SUBJECT, SUBJECT_OFF, {"T795"}),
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
            [str(EXE), "-class", "Dsh.Tools.Tests.LinuxExecveBindingTests"],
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
                (RAWS / f"mut501_{label}.log").write_text(outs[0][1], encoding="utf-8")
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
        and all("Total: 12" in out for _, out in restore_outs)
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
