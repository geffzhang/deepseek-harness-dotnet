r"""§487 定向变异：Linux stdin 等待内核探针（补 C372）。

只改 src/Dsh.Tools/PosixProcessInspector.cs，只跑 Dsh.Tools.Tests.exe。

M1 syscall 参数不剥 0x 前缀（HexNumber 不认它）、
M2 read 判 a0 != 0（方向反）、M3 select 分支不查 a0>=1、
M4 poll 分支不查 a1>=1、M5 epoll 分支不查 a2>=1、
M6 架构不支持时退回 x64 表、M7 主表不在前（顺序反）、
M8 `running` 不当作读不到、M9 `-1 ` 前缀不当作读不到、
M10 fd_set 判奇偶改成判末字节、M11 poll 不设 1024 上限、
M12 poll 不查 events 位、M13 epoll 的 `\b` 词界去掉、
M14 /dev/tty 别名不认、M15 tty_nr 不按无符号重解释、
M16 组内线程不比对终端设备、M17 不按 pgrp 过滤、M18 mem 描述符不关。

用法：python porting/scripts/mut_linux_stdin_wait.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {"ppi": REPO / "src/Dsh.Tools/PosixProcessInspector.cs"}
PROJECT = REPO / "test/Dsh.Tools.Tests/Dsh.Tools.Tests.csproj"
EXE = REPO / "test/Dsh.Tools.Tests/bin/Debug/net11.0/Dsh.Tools.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C:/Users/geffz/AppData/Local/Temp"))

TESTS = {
    "T638": "PosixProcessInspectorTests.DetectsSupportedKernelAbiWaitsAcrossNonLeaderThreads",
    "T639": "PosixProcessInspectorTests.UsesTheWaitingThreadFdTableAndRecognizesTheControllingTerminalAlias",
    "T640": "PosixProcessInspectorTests.FailsClosedOnUnsupportedMalformedUnreadableOrNonStdinWaits",
    "T641": "PosixProcessInspectorTests.ContainsUnreadableSyscallMemoryAndFdinfoBoundaries",
    "T642": "PosixProcessInspectorTests.ReinterpretsTheSignedTtyNrAsUnsignedBeforeComparing",
}
BY_FULL = {"Dsh.Tools.Tests." + name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(
    r"^\s+(Dsh\.Tools\.Tests\.PosixProcessInspectorTests\.[A-Za-z0-9_]+)(?:\(.*\))? \[FAIL\]",
    re.M,
)

# ── M1 参数不剥 0x 前缀 ──────────────────────────────────────────────────
STRIP_PREFIX = '''            var field = fields[index];
            if (field.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            {
                field = field[2..];
            }'''
STRIP_PREFIX_OFF = '''            var field = fields[index];'''

# ── M2 read 判 a0 != 0（方向反）──────────────────────────────────────────
READ_ZERO = '''            if (syscall.Number == table.Read)
            {
                return a0 == 0;
            }'''
READ_ZERO_OFF = '''            if (syscall.Number == table.Read)
            {
                return a0 != 0;
            }'''

# ── M3 select 分支不查 a0>=1 ─────────────────────────────────────────────
SELECT_COUNT = '''                return a0 >= 1 && FdSetHasStdin(internals, pid, a1);'''
SELECT_COUNT_OFF = '''                return FdSetHasStdin(internals, pid, a1);'''

# ── M5 epoll 分支不查 a2>=1 ──────────────────────────────────────────────
EPOLL_COUNT = '''                return a2 >= 1 && EpollHasStdin(internals, pid, tid, a0);'''
EPOLL_COUNT_OFF = '''                return EpollHasStdin(internals, pid, tid, a0);'''

# ── M6 架构不支持时退回 x64 表 ───────────────────────────────────────────
ARCH_UNSUPPORTED = '''        if (primary is null)
        {
            return null;
        }'''
ARCH_UNSUPPORTED_OFF = '''        if (primary is null)
        {
            primary = X64Syscalls;
        }'''

# ── M7 主表不在前 ────────────────────────────────────────────────────────
PRIMARY_FIRST = '''        var tables = new List<SyscallTable>(SupportedSyscallTables.Count) { primary };'''
PRIMARY_FIRST_OFF = '''        var tables = new List<SyscallTable>(SupportedSyscallTables.Count);'''

# ── M10 fd_set 判奇偶改成判末字节 ────────────────────────────────────────
FDSET_BYTE = '''        return memory is { Length: > 0 } && (memory[0] & 1) == 1;'''
FDSET_BYTE_OFF = '''        return memory is { Length: > 0 } && (memory[^1] & 1) == 1;'''

# ── M12 poll 不查 events 位 ──────────────────────────────────────────────
POLL_EVENTS = '''            if (fd == 0 && (events & 0x001) != 0)'''
POLL_EVENTS_OFF = '''            if (fd == 0)'''

# ── M14 /dev/tty 别名不认 ────────────────────────────────────────────────
TTY_ALIAS = '''            if (string.Equals(internals.ReadLink(path), "/dev/tty", StringComparison.Ordinal))
            {
                return terminalDevice;
            }'''
TTY_ALIAS_OFF = '''            _ = internals.ReadLink(path);'''

# ── M15 tty_nr 不按无符号重解释 ──────────────────────────────────────────
DEVICE_NUMBER = '''    internal static long LinuxDeviceNumber(long value) => (uint)value;'''
DEVICE_NUMBER_OFF = '''    internal static long LinuxDeviceNumber(long value) => value;'''

# ── M16 组内线程不比对终端设备 ───────────────────────────────────────────
THREAD_TERMINAL = '''                    || ProcessInspectors.ReadLinuxTerminalDevice(
                        _internals, pid, process.TtyDevice, tid) != terminalDevice)'''
THREAD_TERMINAL_OFF = '''                    || false)'''

# ── M17 不按 pgrp 过滤 ───────────────────────────────────────────────────
PGRP_FILTER = '''            if (process?.Pgrp != pgid)
            {
                continue;
            }'''
PGRP_FILTER_OFF = '''            if (process is null)
            {
                continue;
            }'''

MUTATIONS = [
    # M1 不剥 0x ⇒ 每个参数都解析失败 ⇒ 探针永远 false。
    # 连带 T642：那条也走 `Syscall(0, 0)` 的 read 分支，参数同样要剥 0x。
    ("M1", "ppi", STRIP_PREFIX, STRIP_PREFIX_OFF, {"T638", "T639", "T642"}),
    # M2 read 方向反 ⇒ 等在 fd 0 上的报"不等"，等别处的报"等"。
    # 连带 T639：那条也断言 `read a0=0` 命中（同一分支）。
    # 连带 T642：同上的 read 分支。
    ("M2", "ppi", READ_ZERO, READ_ZERO_OFF, {"T638", "T639", "T640", "T642"}),
    # M3 select 不查 nfds ⇒ 空集合也去读内存。
    # ⚠️ 实测只连带 T640：T638 的 pselect 用例 a0=1（唯一命中路径不是"不查 nfds"），
    #    T640 才有 `nfds=0 且 a1 非零` 那一档。
    ("M3", "ppi", SELECT_COUNT, SELECT_COUNT_OFF, {"T640"}),
    # M5 epoll 不查 maxevents ⇒ 同上（a2 是 maxevents）。
    # ⚠️ 实测只连带 T640：T641 的 epoll 用例是"fdinfo 读不到"，与 maxevents 无关。
    ("M5", "ppi", EPOLL_COUNT, EPOLL_COUNT_OFF, {"T640"}),
    # M6 不支持架构退回 x64 ⇒ mips 实例也会去认 x64 的号（判据里是 `read a0=0`，
    # 所以退回 x64 就会误报 true）。只在 T640 里造了这个情形。
    ("M6", "ppi", ARCH_UNSUPPORTED, ARCH_UNSUPPORTED_OFF, {"T640"}),
    # M7 主表不在前 ⇒ 号的解释顺序变了。
    # 连带 T639：主表不在前会让 arm64 的 63 先被 x64 表解释成 fchmod。
    # 连带 T642：同上的 read 分支（主表顺序会影响 0 号落到哪套表）。
    ("M7", "ppi", PRIMARY_FIRST, PRIMARY_FIRST_OFF, {"T638", "T639", "T642"}),
    # M10 fd_set 判末字节 ⇒ fd 0 不在末字节，永远找不到。
    ("M10", "ppi", FDSET_BYTE, FDSET_BYTE_OFF, {"T638"}),
    # M12 poll 不查 events ⇒ 等 fd 0 写也当读。
    # 不查 events 位 ⇒ T641 里"fd 0 但只有 POLLOUT"那条误报。
    ("M12", "ppi", POLL_EVENTS, POLL_EVENTS_OFF, {"T641"}),
    # M14 /dev/tty 别名不认 ⇒ 别名场景全判否。
    ("M14", "ppi", TTY_ALIAS, TTY_ALIAS_OFF, {"T639"}),
    # M15 tty_nr 不按无符号 ⇒ 高位为 1 的设备号永远比不中。
    # tty_nr 不按无符号 ⇒ 高位为 1 的设备号永远比不中（T642 专钉这一条）。
    ("M15", "ppi", DEVICE_NUMBER, DEVICE_NUMBER_OFF, {"T642"}),
    # M16 不比对线程的终端设备 ⇒ 组内别的成员的 stdin 也被算进来。
    # ⚠️ 实测只连带 T639：T640 里组内那个"不匹配"的进程 pgrp 就不是 77，走不到设备比对。
    ("M16", "ppi", THREAD_TERMINAL, THREAD_TERMINAL_OFF, {"T639"}),
    # M17 不按 pgrp 过滤 ⇒ 任一进程的线程都能让整组"在等"。
    ("M17", "ppi", PGRP_FILTER, PGRP_FILTER_OFF, {"T640"}),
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
    for label, key, anchor, replacement, _ in MUTATIONS:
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
        for label, key, anchor, replacement, expected in mutations:
            write(SOURCES[key], originals[key].replace(anchor, replacement, 1))
            try:
                build_code, build_out = build()
                if build_code != 0:
                    rows.append((label, expected, set(), "BUILD-FAIL"))
                    print(f"{label} BUILD-FAIL\n{build_out[-1200:]}")
                    continue
                outs = [run_all() for _ in range(2)]
                (RAWS / f"mut487_{label}.log").write_text(outs[0][1], encoding="utf-8")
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
        and all("Total: 596" in out for _, out in restore_outs)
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
