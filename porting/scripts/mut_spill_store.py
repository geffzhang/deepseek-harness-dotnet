r"""§500 定向变异：落盘的真 POSIX 实现（WslOutputSpillStore ＋ PrivateSpillDirectory ＋ 绑定解析）。

改 src/Dsh.Tools/{WslOutputSpillStore,PrivateSpillDirectory,ManagedProcessBindingPreparation}.cs，
跑两个真 WSL 目标类。

M1 独占创建用 >|（绕过 noclobber）、M2 umask 放成 022（权限 644）、M3 追加写用 >（覆盖不是追加）、
M4 Remove 不删、M5 Close 报失败、M6 开失败不报原因、M7 懒建改成每次新建、M8 清理用 rm -rf（连内容删）、
M9 清理不判断建过没有、M10 绑定忽略调用方目录、M11 绑定忽略调用方上报者、M12 缺省上报者不写 stderr。

用法：python porting/scripts/mut_spill_store.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
import time
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {
    "store": REPO / "src/Dsh.Tools/WslOutputSpillStore.cs",
    "dir": REPO / "src/Dsh.Tools/PrivateSpillDirectory.cs",
    "bind": REPO / "src/Dsh.Tools/ManagedProcessBindingPreparation.cs",
}
PROJECT = REPO / "test/Dsh.Tools.Tests/Dsh.Tools.Tests.csproj"
EXE = REPO / "test/Dsh.Tools.Tests/bin/Debug/net11.0/Dsh.Tools.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C:/Users/geffz/AppData/Local/Temp"))

STORE_TESTS = {
    "T780": "WslOutputSpillStoreTests.TheSpillFileIsCreatedExclusivelyWithOwnerOnlyPermissions",
    "T781": "WslOutputSpillStoreTests.AnExclusiveOpenRefusesAPathThatAlreadyExists",
    "T782": "WslOutputSpillStoreTests.WritesAppendInOrderIncludingNulAndNewlines",
    "T783": "WslOutputSpillStoreTests.ClosingIsAlwaysSuccessfulBecauseNoLongLivedDescriptorIsHeld",
    "T784": "WslOutputSpillStoreTests.RemovingTheSpillFileReallyRemovesIt",
    "T785": "WslOutputSpillStoreTests.RemovingAnAbsentPathIsSilentlyTolerated",
    "T786": "WslOutputSpillStoreTests.OpeningInsideAGoneDirectoryReportsAFailureInsteadOfThrowing",
}
BIND_TESTS = {
    "T787": "SpillDirectoryAndBindingTests.TheDirectoryIsOnlyCreatedOnFirstUse",
    "T788": "SpillDirectoryAndBindingTests.EnsuringTwiceReturnsTheSameDirectory",
    "T789": "SpillDirectoryAndBindingTests.CleanupRemovesAnEmptyDirectoryButKeepsOneHoldingSpillFiles",
    "T790": "SpillDirectoryAndBindingTests.CleanupBeforeAnyDirectoryExistsIsANoOp",
    "T791": "SpillDirectoryAndBindingTests.ACallerSuppliedDirectoryWinsAndThePrivateOneIsNeverCreated",
    "T792": "SpillDirectoryAndBindingTests.TheDefaultDirectoryIsThePrivateOne",
    "T793": "SpillDirectoryAndBindingTests.ACallerSuppliedReporterWinsOverTheStderrDefault",
    "T794": "SpillDirectoryAndBindingTests.TheDefaultReporterWritesOneStderrLine",
}
CLASS = {
    "store": "Dsh.Tools.Tests.WslOutputSpillStoreTests",
    "bind": "Dsh.Tools.Tests.SpillDirectoryAndBindingTests",
}
BY_FULL = {
    "Dsh.Tools.Tests." + name: tid for tid, name in {**STORE_TESTS, **BIND_TESTS}.items()
}
FAIL_RE = re.compile(
    r"^\s+(Dsh\.Tools\.Tests\.(?:WslOutputSpillStoreTests|SpillDirectoryAndBindingTests)\.[A-Za-z0-9_]+)(?:\(.*\))? \[FAIL\]",
    re.M,
)

# ── M1 独占创建用 >| ───────────────────────────────────────────────────
NOCLOBBER = "set -C; umask 077; : > \\\"$DSH_ARG_PATH\\\" 2>&1 && echo OK || echo FAIL"
NOCLOBBER_OFF = "set -C; umask 077; : >| \\\"$DSH_ARG_PATH\\\" 2>&1 && echo OK || echo FAIL"

# ── M2 umask 022 ───────────────────────────────────────────────────────
UMASK = "set -C; umask 077; : >"
UMASK_OFF = "set -C; umask 022; : >"

# ── M3 追加写用 > ──────────────────────────────────────────────────────
APPEND = 'base64 -d >> \\\"$DSH_ARG_PATH\\\" 2>&1 && echo OK || echo FAIL'
APPEND_OFF = 'base64 -d > \\\"$DSH_ARG_PATH\\\" 2>&1 && echo OK || echo FAIL'

# ── M4 Remove 不删 ─────────────────────────────────────────────────────
REMOVE = '        _fileSystem.RunWithEnvironment("rm -f -- \\"$DSH_ARG_PATH\\" 2>/dev/null || true", [("DSH_ARG_PATH", path)]);'
REMOVE_OFF = '        _ = path;'

# ── M5 Close 报失败 ────────────────────────────────────────────────────
CLOSE = """        _ = handle;
        return true;"""
CLOSE_OFF = """        _ = handle;
        return false;"""

# ── M6 开失败不报原因 ──────────────────────────────────────────────────
OPEN_FAIL = '            failure = new IOException($"could not create the spill file exclusively: {stdout.Trim()}");'
OPEN_FAIL_OFF = '            failure = null;'

# ── M7 懒建改成每次新建 ────────────────────────────────────────────────
LAZY = "        _directory ??= _fileSystem.MakeTempDirectory(TempPrefix);"
LAZY_OFF = "        _directory = _fileSystem.MakeTempDirectory(TempPrefix);"

# ── M8 清理用 rm -rf ───────────────────────────────────────────────────
RMDIR = '"rmdir -- \\"$DSH_ARG_PATH\\" 2>/dev/null || true"'
RMDIR_OFF = '"rm -rf -- \\"$DSH_ARG_PATH\\" 2>/dev/null || true"'

# ── M9 清理不判断建过没有 ──────────────────────────────────────────────
CLEAN_GATE = """        if (_directory is null)
        {
            return;
        }"""
CLEAN_GATE_OFF = """        if (_directory is null)
        {
            _directory = "/tmp/never";
        }"""

# ── M10 绑定忽略调用方目录 ─────────────────────────────────────────────
BIND_DIR = "        var directory = spillDirectory ?? privateDirectory.Ensure();"
BIND_DIR_OFF = "        var directory = privateDirectory.Ensure();"

# ── M11 绑定忽略调用方上报者 ───────────────────────────────────────────
BIND_REPORTER = "        var reporter = onSpillFailure ?? ((error, label) =>"
BIND_REPORTER_OFF = "        var reporter = (Action<Exception, string>)((error, label) =>"

# ── M12 缺省上报者不写 stderr ──────────────────────────────────────────
STDERR_WRITE = "            writeStderr(SpillFailureMessages.StderrLine(label, error.ToString())));"
STDERR_WRITE_OFF = "            _ = writeStderr);"

MUTATIONS = [
    ("M1", "store", NOCLOBBER, NOCLOBBER_OFF, "store", {"T781"}),
    ("M2", "store", UMASK, UMASK_OFF, "store", {"T780"}),
    ("M3", "store", APPEND, APPEND_OFF, "store", {"T782"}),
    ("M4", "store", REMOVE, REMOVE_OFF, "store", {"T784"}),
    ("M5", "store", CLOSE, CLOSE_OFF, "store", {"T783"}),
    ("M6", "store", OPEN_FAIL, OPEN_FAIL_OFF, "store", {"T781", "T786"}),
    ("M7", "dir", LAZY, LAZY_OFF, "bind", {"T788"}),
    ("M8", "dir", RMDIR, RMDIR_OFF, "bind", {"T789"}),
    ("M9", "dir", CLEAN_GATE, CLEAN_GATE_OFF, "bind", {"T790"}),
    ("M10", "bind", BIND_DIR, BIND_DIR_OFF, "bind", {"T791"}),
    ("M11", "bind", BIND_REPORTER, BIND_REPORTER_OFF, "bind", {"T793"}),
    ("M12", "bind", STDERR_WRITE, STDERR_WRITE_OFF, "bind", {"T794"}),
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


def run_class(kind: str) -> tuple[int, str]:
    try:
        proc = subprocess.run(
            [str(EXE), "-class", CLASS[kind]],
            cwd=str(REPO), capture_output=True, text=True,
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
    last: Exception | None = None
    for attempt in range(12):
        try:
            path.write_bytes(payload)
            return
        except PermissionError as error:
            last = error
            time.sleep(0.25 * (attempt + 1))
    raise last if last is not None else RuntimeError("write failed")


def cleanup_wsl() -> None:
    """变异跑完清掉 WSL 里的残留（M8/M9 会故意留下目录）。"""
    try:
        subprocess.run(
            ["wsl.exe", "-e", "sh", "-c", "rm -rf /tmp/dsh-spill-* /tmp/dsh-dirprobe-* 2>/dev/null; true"],
            capture_output=True, timeout=60,
        )
    except Exception:
        pass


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
            label, key, anchor, replacement, kind, expected = row
            wait_writable(SOURCES[key])
            write(SOURCES[key], originals[key].replace(anchor, replacement, 1))
            try:
                build_code, build_out = build()
                if build_code != 0:
                    rows.append((label, expected, set(), "BUILD-FAIL"))
                    print(f"{label} BUILD-FAIL\n{build_out[-1200:]}")
                    continue
                outs = [run_class(kind) for _ in range(2)]
                (RAWS / f"mut500_{label}.log").write_text(outs[0][1], encoding="utf-8")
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
                cleanup_wsl()
    finally:
        for restore_key, path in SOURCES.items():
            wait_writable(path)
            write(path, originals[restore_key])
        cleanup_wsl()

    restore_code, _ = build()
    if restore_code == 0:
        c1, o1 = run_class("store")
        c2, o2 = run_class("bind")
        c3, o3 = run_class("store")
        c4, o4 = run_class("bind")
        baseline_ok = (
            c1 == 0 and c2 == 0 and c3 == 0 and c4 == 0
            and "Total: 7" in o1 and "Total: 8" in o2
            and "Total: 7" in o3 and "Total: 8" in o4
            and not reds(o1) and not reds(o2)
            and not reds(o3) and not reds(o4)
        )
    else:
        baseline_ok = False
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
