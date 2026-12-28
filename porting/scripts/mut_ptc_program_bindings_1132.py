r"""§1132 变异：C313 子进程侧绑定命名空间与回复路由 PtcProgramBindings。

判据：Dsh.Tools.Tests 本刀新增的 11 条（PtcProgramBindingsTests）。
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


SUITE = "PtcProgramBindingsTests"
T2711 = f"{SUITE}.T2711RejectsMalformedSuccessReplyInsteadOfResolvingLossyBindingValue"
T2712 = f"{SUITE}.T2712ExposesPrototypeCollidingNamesAsOrdinaryOwnMembers"
T2713 = f"{SUITE}.T2713RejectsPostMessageCloneFailureWithoutLeakingPendingEntry"
T2714 = f"{SUITE}.T2714RejectsLossyArgumentsBeforePostingOrAllocatingCallId"
T2715 = f"{SUITE}.T2715UsesPlainErrorForNamespacesWithoutErrorClass"
T2716 = f"{SUITE}.T2716IgnoresRepliesForUnknownAndDuplicateIds"
T2717 = f"{SUITE}.T2717WireRepliesSettlesOutOfOrderRepliesWithNestedLosslessValues"
T2718 = f"{SUITE}.T2718MakeBindingErrorClassesUsesDeclaredDescriptorPerNamespace"
T2719 = f"{SUITE}.T2719CallFramesCarryWireEncodedArgumentsAndMonotonicIds"
T2720 = f"{SUITE}.T2720HostFailureReplyWrapsWithMemberNameAndDoesNotAffectSiblings"
T2721 = f"{SUITE}.T2721ReplyWithoutLosslessValueOrValidOkNeverResolvesItsCall"

PROD = REPO / "src/Dsh.Tools/PtcProgramBindings.cs"

# A：有损参数不拦截，直接发帧（上游 snapshotPtcJsonValue 失败要提前拒绝）。
LOSSY_ARGS = """        if (args is null || !PtcProgramOutput.IsLosslessOutput(args))"""
LOSSY_ARGS_NOOP = """        if (args is null || !PtcProgramOutput.IsLosslessOutput(args) && double.IsNaN(0))"""

# B：宿主回复结算后不从 pending 摘除（重复/未知回复无法收敛）。
REPLY_REMOVE = """            if (!pending.TryGetValue(id, out var entry)) return;
            pending.Remove(id);"""
REPLY_REMOVE_NOOP = """            if (!pending.TryGetValue(id, out var entry)) return;"""

# C：发帧失败后不摘除 pending 条目。
POST_REMOVE = """            pending.Remove(id);
            completion.TrySetException("""
POST_REMOVE_NOOP = """            completion.TrySetException("""

# D：成功回复的 wire 非无损时不报固定诊断文本。
LOSSY_REPLY = """                if (value is null) entry.Reject("binding resolution must be lossless JSON");"""
LOSSY_REPLY_OTHER = """                if (value is null) entry.Reject("binding resolution failed");"""

# E：成功发帧后不推进调用 id 计数器。
ID_ADVANCE = """            counter.Value += 1;"""
ID_ADVANCE_NOOP = """            counter.Value += 0;"""

# 按用户要求补登的历史偶发全名（非本变异同因项）：并入 expected 后作为可缺席项，
# 不参与“必中”判定，避免无抖动轮因 missed 误判、有抖动轮因 extra 误判。
FLAKY_B = {
    "DetachedRunsTests.DrainWaitsForARunTrackedWhileAPriorWaveWasSettling",
}
FLAKY = FLAKY_B

MUTATIONS = [
    ("M1132-A", PROD, LOSSY_ARGS, LOSSY_ARGS_NOOP, {T2714, T2715}),
    ("M1132-B", PROD, REPLY_REMOVE, REPLY_REMOVE_NOOP,
     {T2711, T2712, T2715, T2716, T2717, T2719, T2720, T2721} | FLAKY_B),
    ("M1132-C", PROD, POST_REMOVE, POST_REMOVE_NOOP, {T2713}),
    ("M1132-D", PROD, LOSSY_REPLY, LOSSY_REPLY_OTHER, {T2711, T2721}),
    ("M1132-E", PROD, ID_ADVANCE, ID_ADVANCE_NOOP, {T2717, T2719, T2721}),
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
                (LOGDIR / f"mut1132_{label}.log").write_text(output, encoding="utf-8")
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
