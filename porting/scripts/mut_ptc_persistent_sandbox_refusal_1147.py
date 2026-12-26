r"""§1147 变异：C313 持久内核宿主沙箱 runner 失败归因与证据透传。

判据：Dsh.Tools.Tests 本刀新增 4 个 test case（PtcPersistentKernelHostTests
T2880 两例 Theory、T2881、T2882）。按用户口径只实跑本脚本必要子集，
其余既有 ACP/SDK/RPC/Fs/Sandbox/Tools 脚本未跑单列。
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


HOST = "PtcPersistentKernelHostTests"
T2836 = f"{HOST}.T2836CreateHostedRetainsStateAcrossEvaluationsInOneProcess"
T2873 = f"{HOST}.T2873IdleCrashWarnsBoundedStderrTailAndReleasesOwner"
T2880 = f"{HOST}.T2880ClassifiesConfinedSpawnFailureWithRunnerEvidence"
T2881 = f"{HOST}.T2881ReportsSandboxRunnerRefusalBeforeReplReady"
T2882 = f"{HOST}.T2882MarksDeniedWhenDenialSignatureMatchesNonSandboxUnavailableFailure"

PROD = REPO / "src/Dsh.Tools/PtcPersistentKernelHost.cs"

# A：spawn 桥接异常不解包 RunnerSpawnError 证据（PtcHostExecution.FailFromProcessError 同口径）。
UNWRAP = """            object spawnError = error is PtcRunnerSpawnException bridge ? bridge.Evidence : error;"""
UNWRAP_NOOP = """            object spawnError = error;"""

# B：ready 前 runner 拒绝不按 runnerFailureRules 分类，一律报 worker-exit。
REFUSAL = """            SandboxDiagnostics.ClassifyRunnerFailure(process.ExitCode, control.Stderr, _runnerRules) is not null)
        {
            control.WorkerFailure(PtcFailureKind.SandboxUnavailable, message);
        }
        else
        {
            control.Exit(process.ExitCode);
        }"""
REFUSAL_NOOP = """            !double.IsNaN(0))
        {
            control.Exit(process.ExitCode);
        }
        else
        {
            control.Exit(process.ExitCode);
        }"""

# C：不把 confinement 的 enforcement 透传到失败结果的 sandbox 证据。
ENFORCEMENT = """                sandbox = sandbox with { Enforcement = _enforcement };"""
ENFORCEMENT_NOOP = """                _ = _enforcement;"""

# D：denial signature 命中时不标记 Denied。
DENIED = """                    sandbox = sandbox with { Denied = true };"""
DENIED_NOOP = """                    sandbox = sandbox with { Denied = false };"""

# E：原生 stderr 不进有界尾窗，runner 拒绝签名与诊断丢失。
STDERR = """                AdmitStderr: text => control.Admit(text, trackStderr: true)));"""
STDERR_NOOP = """                AdmitStderr: null));"""

# 账本记载的历史偶发抖动（非本脚本同因项）：按用户要求补登进 expected，
# 并作为可缺席项不参与“必中”判定，避免无抖动轮因 missed 误判。
FLAKY = {
    "PtcPersistentKernelHostTests.T2840AttributesNativeOutputOnlyWhileEvaluationIsActive",
}

MUTATIONS = [
    ("M1147-A", PROD, UNWRAP, UNWRAP_NOOP, {T2880}),
    ("M1147-B", PROD, REFUSAL, REFUSAL_NOOP, {T2881}),
    ("M1147-C", PROD, ENFORCEMENT, ENFORCEMENT_NOOP, {T2836, T2880, T2881, T2882}),
    ("M1147-D", PROD, DENIED, DENIED_NOOP, {T2882} | FLAKY),
    ("M1147-E", PROD, STDERR, STDERR_NOOP, {T2873, T2881, T2882}),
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
            encoding="utf-8", errors="replace", timeout=180,
        )
    except subprocess.TimeoutExpired as error:
        tail = error.stdout or b""
        if isinstance(tail, bytes):
            tail = tail.decode("utf-8", errors="replace")
        return -1, tail + "\nTIMEOUT"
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
    # 原子替换：磁盘瞬时写满时不会把源文件截断成 0 字节。
    payload = text.replace("\r\n", "\n").replace("\n", newline).encode("utf-8")
    tmp = path.with_name(path.name + ".mut-tmp")
    try:
        with tmp.open("wb") as handle:
            handle.write(payload)
        os.replace(tmp, path)
    finally:
        if tmp.exists():
            tmp.unlink()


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
                (LOGDIR / f"mut1147_{label}.log").write_text(output, encoding="utf-8")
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
