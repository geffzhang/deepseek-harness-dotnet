r"""§499 定向变异：私有 shell 生命周期文件（状态机 ＋ 落盘准备）。

改 src/Dsh.Tools/{ShellActivityState,ShellActivityPreparation,PosixFileSystem}.cs，
按变异所属族跑对应的目标类（状态机类快、WSL 类约 18s）。

M1 正则去掉整串锚定、M2 正则允许 unknown 词、M3 invalidate 不记快照、
M4 内容比较用引用相等（永不相等）、M5 invalidate 不涨 revision、
M6 内容不变也涨 revision、M7 dispose 不删、M8 JoinPosix 少分隔符、
M9 准备层不支持也建目录、M10 准备层失败不清理、M11 bash argv 不加 --rcfile、
M12 zsh 不改 ZDOTDIR、M13 写文件用 >| 绕过 noclobber、M14 umask 放成 022（权限变 644）、
M15 RemoveTree 用 rm -r 不带 f（失败会抛）。

用法：python porting/scripts/mut_shell_activity_files.py [--check|--only M1]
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
    "st": REPO / "src/Dsh.Tools/ShellActivityState.cs",
    "pr": REPO / "src/Dsh.Tools/ShellActivityPreparation.cs",
    "fs": REPO / "src/Dsh.Tools/PosixFileSystem.cs",
}
PROJECT = REPO / "test/Dsh.Tools.Tests/Dsh.Tools.Tests.csproj"
EXE = REPO / "test/Dsh.Tools.Tests/bin/Debug/net11.0/Dsh.Tools.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C:/Users/geffz/AppData/Local/Temp"))

STATE_TESTS = {
    "T765": "ShellActivityStateTests.AcceptsOnlyFreshCompleteRecordsFromTheOriginalShell",
    "T766": "ShellActivityStateTests.AStaleRecordSnapshotIsNeverTreatedAsEvidence",
    "T767": "ShellActivityStateTests.OnlyTheExactRecordShapeYieldsAPositiveEvidenceWord",
    "T768": "ShellActivityStateTests.RevisionAdvancesOnEveryContentChangeAndOnInvalidate",
}
PREP_TESTS = {
    "T769": "ShellActivityPreparationTests.ThePrivateDirectoryIsCreatedWithOwnerOnlyPermissions",
    "T770": "ShellActivityPreparationTests.TheExclusiveWriteUsesOwnerOnlyPermissionsAndRefusesAnExistingPath",
    "T771": "ShellActivityPreparationTests.ReadingAGoneFileYieldsAnEmptyStringRatherThanThrowing",
    "T772": "ShellActivityPreparationTests.RemovingTheTreeReallyRemovesIt",
    "T773": "ShellActivityPreparationTests.ABashLaunchGetsAnRcFileAndTheSupportedArgv",
    "T774": "ShellActivityPreparationTests.AZshLaunchKeepsItsArgvAndRedirectsZDotDir",
    "T775": "ShellActivityPreparationTests.AnUnsetZdotdirIsUnsetBeforeSourcingUserFiles",
    "T776": "ShellActivityPreparationTests.AQuotedOriginalZdotdirIsRestoredBeforeSourcing",
    "T777": "ShellActivityPreparationTests.AnUnsupportedLaunchCreatesNoDirectoryAtAll",
    "T778": "ShellActivityPreparationTests.DisposalRemovesThePrivateDirectory",
    "T779": "ShellActivityPreparationTests.AWriteFailureRemovesTheAllocatedDirectory",
}
CLASS = {
    "state": "Dsh.Tools.Tests.ShellActivityStateTests",
    "prep": "Dsh.Tools.Tests.ShellActivityPreparationTests",
}
BY_FULL = {
    "Dsh.Tools.Tests." + name: tid
    for tid, name in {**STATE_TESTS, **PREP_TESTS}.items()
}
FAIL_RE = re.compile(
    r"^\s+(Dsh\.Tools\.Tests\.(?:ShellActivityStateTests|ShellActivityPreparationTests)\.[A-Za-z0-9_]+)(?:\(.*\))? \[FAIL\]",
    re.M,
)

# ── M1 正则去掉整串锚定 ────────────────────────────────────────────────
ANCHOR_RE = '        @"^(\\d+):(\\d+):(idle|busy)\\n?$",'
ANCHOR_RE_OFF = '        @"(\\d+):(\\d+):(idle|busy)",'

# ── M3 invalidate 不记快照 ─────────────────────────────────────────────
SNAPSHOT = "        _invalidated = Read();"
SNAPSHOT_OFF = "        _invalidated = null;"

# ── M4 内容比较用引用相等（字符串永不相等）──────────────────────────────
CONTENT_CMP = "        if (!string.Equals(record, _observed, StringComparison.Ordinal))"
CONTENT_CMP_OFF = "        if (record.Length < 0)"

# ── M5 invalidate 不涨 revision ────────────────────────────────────────
INV_REV = """        _invalidated = Read();
        _revision++;
        _state = TerminalActivityState.Unknown;"""
INV_REV_OFF = """        _invalidated = Read();
        _state = TerminalActivityState.Unknown;"""

# ── M6 内容不变也涨 revision ───────────────────────────────────────────
REV_GATE = "        if (!string.Equals(record, _observed, StringComparison.Ordinal))\n        {\n            _observed = record;\n            _revision++;\n        }"
REV_GATE_OFF = "        _observed = record;\n        _revision++;"

# ── M7 dispose 不删 ────────────────────────────────────────────────────
DISPOSE = "    public void Dispose() => _fileSystem.RemoveTree(_directory);"
DISPOSE_OFF = "    public void Dispose() => _ = _directory;"

# ── M8 JoinPosix 少分隔符 ──────────────────────────────────────────────
JOIN = '''        directory.EndsWith('/') ? directory + name : directory + "/" + name;'''
JOIN_OFF = '''        directory + name;'''

# ── M9 准备层不支持也建目录 ────────────────────────────────────────────
EARLY_OUT = """        if (!ShellActivityIntegration.ShouldIntegrate(spec, platform))
        {
            return null;
        }"""
EARLY_OUT_OFF = """        if (!ShellActivityIntegration.ShouldIntegrate(spec, platform))
        {
            _ = fileSystem.MakeTempDirectory(TempPrefix);
            return null;
        }"""

# ── M10 准备层失败不清理 ───────────────────────────────────────────────
CATCH_CLEAN = """        catch (Exception)
        {
            // ④ 失败：先删私有目录再抛——留着就是一个清不掉的半成品。
            activity.Dispose();
            throw;
        }"""
CATCH_CLEAN_OFF = """        catch (Exception)
        {
            throw;
        }"""

# ── M11 bash argv 不加 --rcfile ────────────────────────────────────────
BASH_ARGV = '''                var argv = new List<string> { spec.Argv[0], "--rcfile", rc, "-i" };'''
BASH_ARGV_OFF = '''                var argv = new List<string> { spec.Argv[0], "-i" };'''

# ── M12 zsh 不改 ZDOTDIR ───────────────────────────────────────────────
ZSH_ENV = '''                ["ZDOTDIR"] = directory,'''
ZSH_ENV_OFF = '''                ["ZDOTDIR"] = original ?? directory,'''

# ── M13 写文件用 >| 绕过 noclobber ─────────────────────────────────────
NOCLOBBER = "set -C; umask 077; printf '%s' \\\"$DSH_ARG_CONTENTS\\\" > \\\"$DSH_ARG_PATH\\\" || exit 8"
NOCLOBBER_OFF = "set -C; umask 077; printf '%s' \\\"$DSH_ARG_CONTENTS\\\" >| \\\"$DSH_ARG_PATH\\\" || exit 8"

# ── M14 umask 放成 022 ─────────────────────────────────────────────────
UMASK = "set -C; umask 077;"
UMASK_OFF = "set -C; umask 022;"


MUTATIONS = [
    ("M1", "st", ANCHOR_RE, ANCHOR_RE_OFF, {"state"}, {"T767"}),
    ("M3", "st", SNAPSHOT, SNAPSHOT_OFF, {"state"}, {"T765", "T766"}),
    ("M4", "st", CONTENT_CMP, CONTENT_CMP_OFF, {"state"}, {"T768"}),
    ("M5", "st", INV_REV, INV_REV_OFF, {"state"}, {"T765", "T768"}),
    ("M6", "st", REV_GATE, REV_GATE_OFF, {"state"}, {"T765", "T768"}),
    ("M7", "st", DISPOSE, DISPOSE_OFF, {"state"}, {"T765"}),
    ("M8", "st", JOIN, JOIN_OFF, {"state"}, {"T765", "T766", "T767", "T768"}),
    ("M9", "pr", EARLY_OUT, EARLY_OUT_OFF, {"prep"}, {"T777"}),
    ("M10", "pr", CATCH_CLEAN, CATCH_CLEAN_OFF, {"prep"}, {"T779"}),
    ("M11", "pr", BASH_ARGV, BASH_ARGV_OFF, {"prep"}, {"T773"}),
    ("M12", "pr", ZSH_ENV, ZSH_ENV_OFF, {"prep"}, {"T776"}),
    ("M13", "fs", NOCLOBBER, NOCLOBBER_OFF, {"prep"}, {"T770"}),
    ("M14", "fs", UMASK, UMASK_OFF, {"prep"}, {"T770"}),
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
            label, key, anchor, replacement, kinds, expected = row
            wait_writable(SOURCES[key])
            write(SOURCES[key], originals[key].replace(anchor, replacement, 1))
            try:
                build_code, build_out = build()
                if build_code != 0:
                    rows.append((label, expected, set(), "BUILD-FAIL"))
                    print(f"{label} BUILD-FAIL\n{build_out[-1200:]}")
                    continue
                outs = [run_class(next(iter(kinds))) for _ in range(2)]
                (RAWS / f"mut499_{label}.log").write_text(outs[0][1], encoding="utf-8")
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
    if restore_code == 0:
        c1, o1 = run_class("state")
        c2, o2 = run_class("prep")
        c3, o3 = run_class("state")
        c4, o4 = run_class("prep")
        baseline_ok = (
            c1 == 0 and c2 == 0 and c3 == 0 and c4 == 0
            and "Total: 11" in o1 and "Total: 11" in o2
            and "Total: 11" in o3 and "Total: 11" in o4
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
