r"""§1126 变异：C313 PTC 宿主侧控制帧协议状态机 PtcHostControl。

判据：Dsh.Tools.Tests 本刀新增的 12 条（PtcHostControlTests）。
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


SUITE = "PtcHostControlTests"
T2653 = f"{SUITE}.T2653SendsBootAfterReadyAndSettlesOnDone"
T2654 = f"{SUITE}.T2654RejectsTrafficBeforeReadinessWithoutInvokingBindings"
T2655 = f"{SUITE}.T2655RejectsMalformedProgramFramesAsProtocolFailures"
T2656 = f"{SUITE}.T2656RefusesRepeatedCallIdInsteadOfDispatchingTwice"
T2657 = f"{SUITE}.T2657BoundsUnresolvedHostCallsByCount"
T2658 = f"{SUITE}.T2658BoundsUnresolvedHostCallsByFrameBytes"
T2659 = f"{SUITE}.T2659RejectsUntransferableCompletionWithoutSubstitutingValue"
T2660 = f"{SUITE}.T2660ReturnsNonLosslessBindingResolutionAsProgramVisibleFailure"
T2661 = f"{SUITE}.T2661DoesNotPublishLateBindingReplyAfterProgramSettles"
T2662 = f"{SUITE}.T2662TurnsOversizedBindingReplyIntoProtocolFailure"
T2663 = f"{SUITE}.T2663RetainsAdmittedLogsWhenProgramReportsOutputLimit"
T2664 = f"{SUITE}.T2664ReplyToBindingMapsMissingThrownAndLosslessResolutions"

PROD = REPO / "src/Dsh.Tools/PtcHostControl.cs"

# A：readiness 之前也放行程序帧。
PRE_READY = """            ProtocolFailure("program frame arrived before bootstrap readiness");
            return;"""
PRE_READY_BYPASS = """            Ready = true;"""

# B：不推进 nextId，重复调用 id 被当成新调用。
NEXT_ID = """        _nextId += 1;"""
NEXT_ID_NOOP = ""

# C：不按在途调用数设限。
PENDING_LIMIT = """        if (++_pending > _options.MaxPendingCalls || (_pendingBytes += bytes) > _options.MaxMessageBytes)"""
PENDING_BYTES_ONLY = """        if (++_pending > int.MaxValue || (_pendingBytes += bytes) > _options.MaxMessageBytes)"""

# D：完成值不再做无损 JSON 校验。
COMPLETION_LOSSLESS = """        if (!IsLossless(value))
        {
            Finish(new PtcRunFailure(PtcFailureKind.InvalidOutput, "program completion must be lossless JSON"), null, false);"""
COMPLETION_NULL_ONLY = """        if (value is null)
        {
            Finish(new PtcRunFailure(PtcFailureKind.InvalidOutput, "program completion must be lossless JSON"), null, false);"""

# E：程序定稿后仍发布迟到的绑定回复。
LATE_REPLY = """        if (!Settled) await SendAsync(reply).ConfigureAwait(false);"""
LATE_REPLY_ALWAYS = """        await SendAsync(reply).ConfigureAwait(false);"""

MUTATIONS = [
    ("M1126-A", PROD, PRE_READY, PRE_READY_BYPASS, {T2654}),
    ("M1126-B", PROD, NEXT_ID, NEXT_ID_NOOP, {T2656, T2657, T2658}),
    ("M1126-C", PROD, PENDING_LIMIT, PENDING_BYTES_ONLY, {T2657}),
    ("M1126-D", PROD, COMPLETION_LOSSLESS, COMPLETION_NULL_ONLY, {T2659}),
    ("M1126-E", PROD, LATE_REPLY, LATE_REPLY_ALWAYS, {T2661}),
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
                (LOGDIR / f"mut1126_{label}.log").write_text(output, encoding="utf-8")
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
