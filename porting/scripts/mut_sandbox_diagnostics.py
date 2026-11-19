r"""§481 定向变异：沙箱 runner 失败诊断。

只改 src/Dsh.Tools/SandboxDiagnostics.cs，只跑 Dsh.Tools.Tests.exe。

M1 去掉 cwd 可用性闸门、M2 放宽 spawn 码集合、M3 放宽 syscall 校验、
M4 放宽 path 校验、M5 有 path 时不接受裸 "spawn"、
M6 去掉退出码闸门、M7 不清空空白签名、M8 不排除信息行、
M9 返回小写行、M10 去掉签名匹配的非零退出闸门。

用法：python porting/scripts/mut_sandbox_diagnostics.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {"sd": REPO / "src/Dsh.Tools/SandboxDiagnostics.cs"}
PROJECT = REPO / "test/Dsh.Tools.Tests/Dsh.Tools.Tests.csproj"
EXE = REPO / "test/Dsh.Tools.Tests/bin/Debug/net11.0/Dsh.Tools.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

TESTS = {
    "T568": "SandboxDiagnosticsTests.AttributesProvenExecutableSpawnCodeToArgv0",
    "T569": "SandboxDiagnosticsTests.KeepsUnprovenExecutableCodeOrdinary",
    "T570": "SandboxDiagnosticsTests.RequiresAUsableCallerCwd",
    "T571": "SandboxDiagnosticsTests.RejectsResourceNonSpawnMismatchedAndUnstructuredFailures",
    "T572": "SandboxDiagnosticsTests.AcceptsOnlyFactsThatIdentifyTheExactRunner",
    "T573": "SandboxDiagnosticsTests.IgnoresEmptyAndWhitespaceOnlyFatalSignatures",
    "T574": "SandboxDiagnosticsTests.KeepsValidFatalSignaturesActiveBesideAnIgnoredEmptyEntry",
    "T575": "SandboxDiagnosticsTests.RequiresExit125PlusANonNoticeFatalLineAndReturnsTheOriginalLine",
    "T576": "SandboxDiagnosticsTests.KeepsKnownAndFutureFatalDiagnosticsFailClosed",
    "T577": "SandboxDiagnosticsTests.IgnoresCleanOrSignalExitsAndAcceptsAnUngatedRule",
    "T578": "SandboxDiagnosticsTests.MatchesDenialSignaturesOnlyOnFailedExits",
}
BY_FULL = {"Dsh.Tools.Tests." + name: tid for tid, name in TESTS.items()}
# ⚠️ Theory 的失败行名字带 `(code: "...")` 参数后缀，正则必须允许它（§481 实测）。
FAIL_RE = re.compile(
    r"^\s+(Dsh\.Tools\.Tests\.SandboxDiagnosticsTests\.[A-Za-z0-9_]+)(?:\(.*\))? \[FAIL\]",
    re.M,
)

# ── M1 去掉 cwd 可用性闸门 ────────────────────────────────────────────────
CWD_GATE = '''        if (runnerProgram is null || !IsUsableWorkdir(workdir)) return false;'''
CWD_GATE_OFF = '''        if (runnerProgram is null) return false;'''

# ── M2 放宽 spawn 码集合（把未证明的也收进来）─────────────────────────────
CODE_SET = '''new(StringComparer.Ordinal) { "EACCES", "ENOENT" }'''
CODE_SET_OFF = '''new(StringComparer.Ordinal) { "EACCES", "ENOENT", "ENOEXEC", "ENOTDIR", "EPERM" }'''

# ── M3 放宽 syscall 校验（任意 syscall 都算）──────────────────────────────
SYSCALL_CHECK = '''        if (failure.Syscall is not string syscall) return false;'''
SYSCALL_CHECK_OFF = '''        if (failure.Syscall is not string syscall) return true;'''

# ── M4 放宽 path 校验（非 runner 的 path 也接受）──────────────────────────
PATH_CHECK = '''        if (failure.Path is not string path || path.Length == 0 || path != runnerProgram) return false;'''
PATH_CHECK_OFF = '''        if (failure.Path is not string path || path.Length == 0) return false;'''

# ── M5 有 path 时不再接受裸 "spawn" ───────────────────────────────────────
BARE_SPAWN = '''        return syscall == "spawn" || syscall == exactSyscall;'''
BARE_SPAWN_OFF = '''        return syscall == exactSyscall;'''

# ── M6 去掉退出码闸门（干净退出也会去匹配签名）────────────────────────────
EXIT_GATE = '''        if (exitCode is null or 0) return null;

        // JS 的 /\\r?\\n/ 保留空行'''
EXIT_GATE_OFF = '''        if (exitCode is null) return null;

        // JS 的 /\\r?\\n/ 保留空行'''

# ── M7 不清空空白签名（任意非空 stderr 行都命中）──────────────────────────
TRIM_SIG = '''                .Where(signature => signature.Trim().Length > 0)'''
TRIM_SIG_OFF = '''                .Where(signature => true)'''

# ── M8 不排除信息行 ────────────────────────────────────────────────────────
INFO_LINE = '''                if (informational.Contains(lowered)) continue;'''
INFO_LINE_OFF = '''                if (false && informational.Contains(lowered)) continue;'''

# ── M9 返回小写行而不是原始行 ──────────────────────────────────────────────
ORIGINAL_LINE = '''                    return new RunnerFailureMatch(line);'''
ORIGINAL_LINE_OFF = '''                    return new RunnerFailureMatch(lowered);'''

# ── M10 去掉共享匹配器的非零退出闸门 ───────────────────────────────────────
MATCH_GATE = '''        if (exitCode is null or 0) return false;
        var lowered = stderr.ToLowerInvariant();'''
MATCH_GATE_OFF = '''        var lowered = stderr.ToLowerInvariant();'''

MUTATIONS = [
    ("M1", "sd", CWD_GATE, CWD_GATE_OFF, {"T570"}),
    ("M2", "sd", CODE_SET, CODE_SET_OFF, {"T569"}),
    ("M3", "sd", SYSCALL_CHECK, SYSCALL_CHECK_OFF, {"T571"}),
    ("M4", "sd", PATH_CHECK, PATH_CHECK_OFF, {"T571"}),
    ("M5", "sd", BARE_SPAWN, BARE_SPAWN_OFF, {"T572"}),
    ("M6", "sd", EXIT_GATE, EXIT_GATE_OFF, {"T577"}),
        # M7 连带 T574：那条里也有空白签名，去掉过滤后 notice 行先命中。
    ("M7", "sd", TRIM_SIG, TRIM_SIG_OFF, {"T573", "T574"}),
        # T576 只喂一行 fatal（不含信息行）⇒ M8 影响不到它，绿得有理。
    ("M8", "sd", INFO_LINE, INFO_LINE_OFF, {"T574", "T575"}),
        # M9 连带 T575：extended 行含大写 ABI，返回小写行会破坏逐字相等。
        # T576 的七距里也有大写（Permission denied 等）⇒连带。
    ("M9", "sd", ORIGINAL_LINE, ORIGINAL_LINE_OFF, {"T575", "T576", "T577"}),
    ("M10", "sd", MATCH_GATE, MATCH_GATE_OFF, {"T578"}),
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
                (RAWS / f"mut481_{label}.log").write_text(outs[0][1], encoding="utf-8")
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
        and all("Total: 531" in out for _, out in restore_outs)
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
