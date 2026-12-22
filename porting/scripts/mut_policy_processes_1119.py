r"""§1119 变异：C313 PTC 策略失效门 PolicyProcesses。

判据：Dsh.Sandbox.Policy.Tests 本刀新增的 5 条（T2600–T2604）。
按用户口径只实跑本脚本必要子集，其余既有 Sandbox 脚本未跑单列。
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
    "policy": (
        REPO / "test/Dsh.Sandbox.Policy.Tests/Dsh.Sandbox.Policy.Tests.csproj",
        "Dsh.Sandbox.Policy.Tests",
        None,
    ),
}


def exe_of(target: str) -> Path:
    _, name, _ = TARGETS[target]
    base = Path(ARTIFACTS) / f"bin/{name}/debug" if ARTIFACTS else REPO / f"test/{name}/bin/Debug/net11.0"
    return base / f"{name}.exe"


SUITE = "PolicyProcessesTests"
T2600 = f"{SUITE}.T2600CleanupStartsOnPolicyChangeAndIsRetainedForSubsequentAdmission"
T2601 = f"{SUITE}.T2601TemporaryEscalationUsesTheStandingPolicyAndDetachedResourcesAreIgnored"
T2602 = f"{SUITE}.T2602FailedCleanupIsRetriedBeforeAdmissionWithoutRevertingTheCommittedPolicy"
T2603 = f"{SUITE}.T2603OwnerUnloadWaitsForAllProcessesAndRemovesThePolicyObserver"
T2604 = f"{SUITE}.T2604ExplicitPolicyResourceIsCleanedWithoutAMountedSessionStore"

PROD = REPO / "src/Dsh.Sandbox.Policy/PolicyProcesses.cs"

# A：彻底去掉会话事件监听（策略提交后不再发起清理）。
GLOBAL_ON = """        _ = ctx.On(SessionStore.EventEvent, OnSessionEvent, global: true);
"""
SCOPED_ON = ""

# B：用本次请求的模式比较，而不是会话常设策略。
STANDING_MODE = """        var mode = sessions?.Get(sessionId) is { } session && resolver is not null
            ? resolver.Resolve(new SandboxPolicyRequest(session)).Mode
            : policy.Mode;
"""
REQUEST_MODE = """        var mode = policy.Mode;
"""

# C：去掉同模式守卫，任何 sandbox/mode 提交都作废本进程。
MODE_GUARD = """                if (process.SessionId != session.Id
                    || process.Mode == modeEvent.Mode
                    || process.Invalidated)
"""
NO_MODE_GUARD = """                if (process.SessionId != session.Id
                    || process.Invalidated)
"""

# D：失败清理不清空 cleanup 槽，后续 WaitAsync 不能重试。
CLEAR_SLOT = """            lock (_gate)
            {
                process.Cleanup = null;
            }

            cleanup.TrySetException(error);
"""
KEEP_SLOT = """            cleanup.TrySetException(error);
"""

# E：去掉 owner unload 收口 effect。
UNLOAD_EFFECT = """        _ = ctx.Effect(
            () => new Effect.Disposer(() => new ValueTask(SettleAsync(Snapshot()))),
            "PTC policy cleanup");
"""
NO_UNLOAD_EFFECT = ""

MUTATIONS = [
    ("M1119-A", PROD, GLOBAL_ON, SCOPED_ON, {T2600, T2602}),
    ("M1119-B", PROD, STANDING_MODE, REQUEST_MODE, {T2601}),
    # C 去掉同模式守卫后，T2601 的「切回常设 workspace-write」也触发 release，属同因 collateral。
    ("M1119-C", PROD, MODE_GUARD, NO_MODE_GUARD, {T2600, T2601}),
    ("M1119-D", PROD, CLEAR_SLOT, KEEP_SLOT, {T2602}),
    ("M1119-E", PROD, UNLOAD_EFFECT, NO_UNLOAD_EFFECT, {T2603, T2604}),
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
                code, out = build("policy")
                if code != 0:
                    rows.append((label, expected, set(), "BUILD-FAIL"))
                    print(f"{label} BUILD-FAIL\n{out[-1200:]}")
                    continue
                run_code, output = run("policy")
                (LOGDIR / f"mut1119_{label}.log").write_text(output, encoding="utf-8")
                actual = reds("policy", output)
                rows.append((label, expected, actual, "TIMEOUT" if run_code == -1 else "RED" if actual else "GREEN"))
                print(f"{label} actual={sorted(actual)} expected={sorted(expected)}")
            finally:
                write(path, original, newline)
    finally:
        for path, (original, newline) in originals.items():
            write(path, original, newline)

    restore_code, restore_out = build("policy")
    run_code, output = run("policy") if restore_code == 0 else (1, "")
    baseline_total = total_of(output)
    baseline_ok = restore_code == 0 and run_code == 0 and not reds("policy", output)
    print(f"RESTORE policy build={restore_code} run={run_code} baseline_ok={baseline_ok} total={baseline_total}")
    if not baseline_ok:
        print(restore_out[-800:])
        print(output[-800:])
    restore_ok = baseline_ok

    ok = restore_ok
    for label, expected, actual, verdict in rows:
        good = verdict == "RED" and expected == actual
        ok &= good
        print(
            f"{label}: {verdict} missed={sorted(expected-actual)} "
            f"extra={sorted(actual-expected)} {'OK' if good else 'NOT-DISCRIMINATING'}"
        )
    print(f"{'ALL DISCRIMINATING' if ok else 'NEEDS WORK'} restore_ok={restore_ok}")
    return 0 if ok else 1


if __name__ == "__main__":
    sys.exit(main())
