r"""§1143 变异：C313 持久 REPL 子进程服务（runPersistentMain）。

判据：Dsh.Tools.Tests 本刀新增的 16 个 test case（PtcPersistentProcessTests T2849–T2861 + PtcLaunchTests T2862，T2849 Theory 3 例）。
按用户口径只实跑本脚本必要子集，其余既有 ACP/SDK/RPC/Fs/Sandbox/Tools 脚本未跑单列。
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path("E:/GitHub/deepseek-harness-dotnet")
LOGDIR = Path(os.environ.get("TEMP", "C:/Windows/Temp"))
ARTIFACTS = os.environ.get("DSH_MUT_ARTIFACTS")

TARGETS = {
    "tools": (
        REPO / "test/Dsh.Tools.Tests/Dsh.Tools.Tests.csproj",
        "Dsh.Tools.Tests",
        None,
    ),
}


def exe_of(target: str) -> Path:
    _, name, _ = TARGETS[target]
    base = Path(ARTIFACTS) / f"bin/{name}/debug" if ARTIFACTS else REPO / f"test/{name}/bin/Debug/net11.0"
    return base / f"{name}.exe"


SUITE = "PtcPersistentProcessTests"
T2850 = f"{SUITE}.T2850KeepsInjectedProcessLocalToReplWhileRunningAndAfterClose"
T2852 = f"{SUITE}.T2852DoesNotLetOldAsynchronousExceptionFinishLaterEvaluation"
T2853 = f"{SUITE}.T2853TreatsLeadingBracesAsStatementBlockWithReusableLocals"
T2857 = f"{SUITE}.T2857IgnoresOutputAndRejectsToolCallsFromCompletedEvaluation"
T2858 = f"{SUITE}.T2858RejectsUnfinishedBindingWaitsWhenProgramReturns"
T2862 = "PtcLaunchTests.T2862MapsPersistentProcessBootstrapWhenBootstrapPathOmitted"

PROD = REPO / "src/Dsh.Tools/PtcPersistentProcess.cs"
PROD_LAUNCH = REPO / "src/Dsh.Tools/PtcLaunch.cs"

PERSISTENT_ASSET = 'var hostBootstrap = persistent ? "ptc-runtime-node/persistent-process.js" : "ptc-runtime-node/process.js";'
PERSISTENT_ASSET_NOOP = 'var hostBootstrap = "ptc-runtime-node/process.js";'

# A：结束后迟到的绑定调用不再因求值已结束而拒绝。
POST_ACTIVE = """            if (_ambient.Value is not { Active: true } evaluation)"""
POST_ACTIVE_NOOP = """            if (_ambient.Value is not { } evaluation)"""

# B：求值收口时不再拒绝仍在等待的绑定调用（直接清空 pending）。
REJECT_PENDING = """            if (!evaluation.TryFinish()) return;

            foreach (var call in _pending.Values.ToArray()) call.Reject(BindingCallEndedMessage);
            _pending.Clear();"""
REJECT_PENDING_NOOP = """            if (!evaluation.TryFinish()) return;

            _pending.Clear();"""

# C：前导花括号不补分号。
LEADING_BRACE = """                var source = (code.TrimStart().StartsWith('{') ? ";" + code : code) + "\\n";"""
LEADING_BRACE_NOOP = """                var source = code + "\\n";"""

# D：服务清理时不恢复被捕获的原生流写槽。
RESTORE_STREAMS = """            foreach (var patch in _patches) patch.Dispose();"""
RESTORE_STREAMS_NOOP = """            foreach (var patch in _patches) _ = patch;"""

# E：去掉 Finish 的一次性占槽守卫，迟到终局会重复发 done。
FINISH_GUARD = """            if (!evaluation.TryFinish()) return;"""
FINISH_GUARD_NOOP = """            _ = evaluation.TryFinish();"""

# 账本记载的历史偶发抖动（非本脚本同因项）：按用户要求补登进 expected，
# 并作为可缺席项不参与“必中”判定，避免无抖动轮因 missed 误判。
FLAKY = {
    "BrowserTerminalTests.KeepsExitFactsAndScreenUntilExplicitCleanupAndNeverStartsAReplacementProcess",
}

MUTATIONS = [
    ("M1143-A", PROD, POST_ACTIVE, POST_ACTIVE_NOOP, {T2857}),
    ("M1143-B", PROD, REJECT_PENDING, REJECT_PENDING_NOOP, {T2858}),
    ("M1143-C", PROD, LEADING_BRACE, LEADING_BRACE_NOOP, {T2853}),
    ("M1143-D", PROD, RESTORE_STREAMS, RESTORE_STREAMS_NOOP, {T2850}),
    ("M1143-E", PROD, FINISH_GUARD, FINISH_GUARD_NOOP, {T2852} | FLAKY),
    ("M1143-F", PROD_LAUNCH, PERSISTENT_ASSET, PERSISTENT_ASSET_NOOP, {T2862}),
]

FAIL_RE = re.compile(r"^\s+([Dsh][A-Za-z0-9_.]+)(?:\([^)]*\))? \[FAIL\]", re.M)


def build(target: str) -> tuple[int, str]:
    project, _, _ = TARGETS[target]
    cmd = ["dotnet", "build", str(project), "--nologo", "--no-restore"]
    if not os.environ.get("DSH_MUT_INCREMENTAL"):
        cmd.append("--no-incremental")
    if ARTIFACTS:
        cmd += ["--artifacts-path", ARTIFACTS]
    proc = subprocess.run(
        cmd, cwd=str(REPO), capture_output=True, text=True,
        encoding="utf-8", errors="replace",
    )
    return proc.returncode, proc.stdout + proc.stderr


def run(target: str) -> tuple[int, str]:
    try:
        proc = subprocess.run(
            [str(exe_of(target))], cwd=str(REPO), capture_output=True, text=True,
            encoding="utf-8", errors="replace", timeout=300,
        )
    except subprocess.TimeoutExpired:
        return -1, "TIMEOUT"
    return 0, proc.stdout + proc.stderr


def reds(target: str, output: str) -> set[str]:
    _, name, _ = TARGETS[target]
    prefix = f"{name}."
    result = set()
    for full in FAIL_RE.findall(output):
        found = full[len(prefix):] if full.startswith(prefix) else full
        result.add(found)
    return result


def total_of(output: str) -> int | None:
    m = re.search(r"Total:\s*(\d+),", output)
    return int(m.group(1)) if m else None


def read(path: Path) -> tuple[str, str]:
    with path.open("r", encoding="utf-8", newline="") as handle:
        raw = handle.read()
    newline = "\r\n" if "\r\n" in raw else "\n"
    return raw.replace("\r\n", "\n"), newline


def write(path: Path, text: str, newline: str) -> None:
    with path.open("w", encoding="utf-8", newline="") as handle:
        handle.write(text.replace("\r\n", "\n").replace("\n", newline))


def main() -> int:
    originals = {p: read(p) for p in {entry[1] for entry in MUTATIONS}}
    for label, src, anchor, replacement, _ in MUTATIONS:
        if originals[src][0].count(anchor) != 1 or anchor == replacement:
            print(f"ANCHOR {label}: hits={originals[src][0].count(anchor)} noop={anchor == replacement}")
            return 2

    only = {arg for arg in sys.argv[1:] if arg.startswith("M")}
    rows = []
    try:
        for label, path, anchor, replacement, expected in MUTATIONS:
            if only and label not in only:
                continue
            original, newline = originals[path]
            write(path, original.replace(anchor, replacement, 1), newline)
            try:
                code, out = build("tools")
                if code != 0:
                    rows.append((label, expected, set(), "BUILD-FAIL"))
                    print(f"{label} BUILD-FAIL\n{out[-1200:]}")
                    continue
                run_code, output = run("tools")
                (LOGDIR / f"mut1143_{label}.log").write_text(output, encoding="utf-8")
                actual = reds("tools", output)
                rows.append((label, expected, actual, "TIMEOUT" if run_code == -1 else "RED" if actual else "GREEN"))
                print(f"{label} actual={sorted(actual)} expected={sorted(expected)}")
            finally:
                write(path, original, newline)
    finally:
        for path, (original, newline) in originals.items():
            write(path, original, newline)

    restore_code, restore_out = build("tools")
    run_code, output = run("tools") if restore_code == 0 else (1, "")
    baseline_total = total_of(output)
    baseline_ok = restore_code == 0 and run_code == 0 and not reds("tools", output)
    print(f"RESTORE tools build={restore_code} run={run_code} baseline_ok={baseline_ok} total={baseline_total}")
    if not baseline_ok:
        print(restore_out[-800:])
        print(output[-800:])
    restore_ok = baseline_ok

    ok = restore_ok
    for label, expected, actual, verdict in rows:
        required = expected - FLAKY
        missed = required - actual
        extra = actual - expected
        good = verdict == "RED" and not missed and not extra
        ok &= good
        print(
            f"{label}: {verdict} missed={sorted(missed)} "
            f"extra={sorted(extra)} {'OK' if good else 'NOT-DISCRIMINATING'}"
        )
    print(f"{'ALL DISCRIMINATING' if ok else 'NEEDS WORK'} restore_ok={restore_ok}")
    return 0 if ok else 1


if __name__ == "__main__":
    sys.exit(main())
