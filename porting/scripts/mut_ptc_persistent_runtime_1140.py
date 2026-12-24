r"""§1140 变异：C313 持久内存 REPL 的归属者生命周期与状态门（InMemoryExecution 外层）。

判据：Dsh.Tools.Tests 本刀新增的 12 条（PtcPersistentRuntimeTests T2812–T2823）。
按用户口径只实跑本脚本必要子集，其余既有 PTC/Tools 脚本未跑单列。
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


SUITE = "PtcPersistentRuntimeTests"
T2812 = f"{SUITE}.T2812MetadataMatchesUpstreamReplProvider"
T2813 = f"{SUITE}.T2813ResolveAppliesPolicyCwdAndTimeoutAndRefusesAfterDisposal"
T2814 = f"{SUITE}.T2814RetainsOneKernelPerOwnerAcrossEvaluations"
T2815 = f"{SUITE}.T2815IsolatesOwnersAndDropsOwnerlessKernels"
T2816 = f"{SUITE}.T2816ReleaseDisposesOwnerAndNextRunCreatesFreshKernel"
T2817 = f"{SUITE}.T2817RejectsOverlappingRunsForOneOwnerAndPermitsOtherOwners"
T2818 = f"{SUITE}.T2818RejectsRunWhileCleanupPending"
T2819 = f"{SUITE}.T2819RejectsPolicyChangeForRetainedOwner"
T2820 = f"{SUITE}.T2820ReplacesClosedKernelOnNextRun"
T2821 = f"{SUITE}.T2821DisposalDisposesAllKernelsAndClosesService"
T2822 = f"{SUITE}.T2822ValidatesBindingsAndStripProgramBeforeKernelCreation"
T2823 = f"{SUITE}.T2823RunRequiresResolvedInputsAndRejectsInvalidTimeout"

PROD = REPO / "src/Dsh.Tools/PtcPersistentRuntime.cs"

# A：无归属者临时内核完成后不再从跟踪集合摘除。
OWNERLESS_DROP = """            if (spec.Request.StateOwner is null)
            {
                lock (_gate)
                {
                    _kernels.Remove(entry);
                }
            }"""
OWNERLESS_DROP_NOOP = """            _ = entry; _ = spec;"""

# B：保留内核的策略变更门失效。
POLICY_GATE = """                !SamePolicy(entry.Kernel.Policy, spec.Request.SandboxPolicy))"""
POLICY_GATE_NOOP = """                double.IsNaN(0))"""

# C：不检查同一归属者的并发与清理未收口状态。
IDLE_GATE = """            entry?.Kernel.AssertIdle();"""
IDLE_GATE_NOOP = """            _ = entry;"""

# D：release 后不从弱键表移除归属者映射。
RELEASE_REMOVE = """                _owners.Remove(owner);"""
RELEASE_REMOVE_NOOP = """                _ = owner;"""

# E：已关闭内核不再替换成新内核。
CLOSED_REPLACE = """        if (entry is null || entry.Kernel.Closed)"""
CLOSED_REPLACE_NOOP = """        if (entry is null)"""

MUTATIONS = [
    ("M1140-A", PROD, OWNERLESS_DROP, OWNERLESS_DROP_NOOP, {T2821}),
    ("M1140-B", PROD, POLICY_GATE, POLICY_GATE_NOOP, {T2819}),
    ("M1140-C", PROD, IDLE_GATE, IDLE_GATE_NOOP, {T2817, T2818}),
    ("M1140-D", PROD, RELEASE_REMOVE, RELEASE_REMOVE_NOOP, {T2816}),
    ("M1140-E", PROD, CLOSED_REPLACE, CLOSED_REPLACE_NOOP, {T2820}),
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
                (LOGDIR / f"mut1140_{label}.log").write_text(output, encoding="utf-8")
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
