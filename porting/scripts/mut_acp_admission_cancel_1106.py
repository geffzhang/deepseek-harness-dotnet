r"""§1106 变异：prompt 请求已取消与准入→执行器交接缝的取消门。

判据：Dsh.Acp.Tests 691 条中本刀新增的 7 条（AcpPromptAdmissionCancellationTests）。
按用户口径只实跑本脚本必要子集，其余既有 ACP 脚本未跑单列。
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path("E:/GitHub/deepseek-harness-dotnet")
SRC_ACP = REPO / "src/Dsh.Acp"
LOGDIR = Path(os.environ.get("TEMP", "C:/Windows/Temp"))
ARTIFACTS = os.environ.get("DSH_MUT_ARTIFACTS")

TARGETS = {
    "acp": (
        REPO / "test/Dsh.Acp.Tests/Dsh.Acp.Tests.csproj",
        "Dsh.Acp.Tests",
        691,
    ),
}


def exe_of(target: str) -> Path:
    _, name, _ = TARGETS[target]
    base = Path(ARTIFACTS) / f"bin/{name}/debug" if ARTIFACTS else REPO / f"test/{name}/bin/Debug/net11.0"
    return base / f"{name}.exe"


def t(name: str, method: str) -> str:
    return f"{name}.{method}"


SUITE = "AcpPromptAdmissionCancellationTests"
PRE = t(SUITE, "TPreCancelledRequestSkipsAdmissionAndExecutor")
BEFORE = t(SUITE, "TCancelBeforeImageWriteSkipsExecutor")
AFTER = t(SUITE, "TCancelAfterImageWriteKeepsTheWriteButSkipsExecutor")
NO_REPIN = t(SUITE, "TCancelAfterHandoffDoesNotRepinThePendingSelection")
EXEC = t(SUITE, "TExecutorCancellationSettlesAsCancelledWithoutWrapping")
PRE_IMAGE = t(SUITE, "TPreCancelledImagePromptSkipsImageServices")
OVERRIDE = t(SUITE, "TCancelOverridesANormalExecutorStopReason")

SESSION = SRC_ACP / "AcpSession.cs"

EARLY_GATE = """            // §1106：上游 prompt 在挂上 abort 监听后立刻复查 `requestSignal?.aborted === true`，
            // 准入完成又走 `if (inflight.admissionController.signal.aborted) { settle; return cancelled }`。
            // 请求令牌在准入前已取消时不再准入内容、不调执行器（上游 adapter 零请求），
            // 单飞槽与回合钉住仍由本方法 finally 释放。
            if (cancellationToken.IsCancellationRequested || promptToken.IsCancellationRequested)
            {
                lifecycle.PendingSelections.Clear(sessionId);
                return AcpCodec.Wire(AcpStopReason.Cancelled);
            }

"""

EARLY_NO_CLEAR = """            if (cancellationToken.IsCancellationRequested || promptToken.IsCancellationRequested)
            {
                lifecycle.PendingSelections.Clear(sessionId);
                return AcpCodec.Wire(AcpStopReason.Cancelled);
            }
"""
EARLY_NO_CLEAR_REPLACED = """            if (cancellationToken.IsCancellationRequested || promptToken.IsCancellationRequested)
            {
                return AcpCodec.Wire(AcpStopReason.Cancelled);
            }
"""

HANDOFF_GATE = """                // §1106：上游 `admissionController.signal.throwIfAborted()` 在内容准入之后、
                // 写 messageId／入队之前；取消落在这个交接缝时不准入快照、不晚到执行器。
                if (promptToken.IsCancellationRequested)
                {
                    lifecycle.PendingSelections.Clear(sessionId);
                    return AcpCodec.Wire(AcpStopReason.Cancelled);
                }
"""
HANDOFF_NO_CLEAR = """                if (promptToken.IsCancellationRequested)
                {
                    lifecycle.PendingSelections.Clear(sessionId);
                    return AcpCodec.Wire(AcpStopReason.Cancelled);
                }
"""
HANDOFF_NO_CLEAR_REPLACED = """                if (promptToken.IsCancellationRequested)
                {
                    return AcpCodec.Wire(AcpStopReason.Cancelled);
                }
"""

OCE_CATCH = """            catch (OperationCanceledException) when (promptToken.IsCancellationRequested)
            {
                // §1106：上游取消走 `aborted` 分支，把 abort reason 吞掉后 resolve cancelled；
                // 不能让准入写前/写后检查或执行器抛出的 OCE 掉进 §1105 的通用兜底。
                lifecycle.PendingSelections.Clear(sessionId);
                if (lifecycle.AgentIdle is not null)
                {
                    await lifecycle.CancelCompletions.WaitAsync(sessionId).ConfigureAwait(false);
                }
                return AcpCodec.Wire(AcpStopReason.Cancelled);
            }
"""

SETTLEMENT_CANCEL = """            if (promptToken.IsCancellationRequested
                || outputError is not null || agentError is not null || turnEnd is not null)
"""
SETTLEMENT_NO_CANCEL = """            if (outputError is not null || agentError is not null || turnEnd is not null)
"""

OCE_NO_CLEAR = """                lifecycle.PendingSelections.Clear(sessionId);
                if (lifecycle.AgentIdle is not null)
"""
OCE_NO_CLEAR_REPLACED = """                if (lifecycle.AgentIdle is not null)
"""

OVERWRITE = """                // §1106：结算给出的 stopReason 就是最终答案——取消时没有 turnEnd 也要
                // 覆盖执行器的正常值（上游 `inflight.resolve('cancelled')` 不看 result）。
                if (outcome.StopReason is AcpStopReason mapped)
                {
                    stopReason = AcpCodec.Wire(mapped);
                }
"""
OVERWRITE_GATED = """                if (turnEnd is not null && outcome.StopReason is AcpStopReason mapped)
                {
                    stopReason = AcpCodec.Wire(mapped);
                }
"""

MUTATIONS = [
    (
        "M1106-A",
        SESSION,
        EARLY_GATE,
        "",
        {PRE_IMAGE},
    ),
    (
        "M1106-D",
        SESSION,
        OCE_CATCH,
        "",
        {BEFORE, AFTER, EXEC},
    ),
    (
        "M1106-E",
        SESSION,
        OCE_CATCH,
        """            catch (OperationCanceledException) when (promptToken.IsCancellationRequested)
            {
                lifecycle.PendingSelections.Clear(sessionId);
                return AcpCodec.Wire(AcpStopReason.EndTurn);
            }
""",
        {BEFORE, AFTER, EXEC},
    ),
    (
        "M1106-F",
        SESSION,
        OCE_NO_CLEAR,
        OCE_NO_CLEAR_REPLACED,
        {BEFORE},
    ),
    (
        "M1106-G",
        SESSION,
        SETTLEMENT_CANCEL,
        SETTLEMENT_NO_CANCEL,
        {OVERRIDE},
    ),
    (
        "M1106-H",
        SESSION,
        OVERWRITE,
        OVERWRITE_GATED,
        {OVERRIDE},
    ),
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
                code, out = build("acp")
                if code != 0:
                    rows.append((label, expected, set(), "BUILD-FAIL"))
                    print(f"{label} BUILD-FAIL\n{out[-1200:]}")
                    continue
                run_code, output = run("acp")
                (LOGDIR / f"mut1106_{label}.log").write_text(output, encoding="utf-8")
                actual = reds("acp", output)
                rows.append((label, expected, actual, "TIMEOUT" if run_code == -1 else "RED" if actual else "GREEN"))
                print(f"{label} actual={sorted(actual)} expected={sorted(expected)}")
            finally:
                write(path, original, newline)
    finally:
        for path, (original, newline) in originals.items():
            write(path, original, newline)

    restore_code, restore_out = build("acp")
    run_code, output = run("acp") if restore_code == 0 else (1, "")
    _, name, total = TARGETS["acp"]
    baseline_ok = (
        restore_code == 0
        and run_code == 0
        and not reds("acp", output)
        and f"Total: {total}," in output
    )
    print(f"RESTORE acp build={restore_code} run={run_code} baseline_ok={baseline_ok}")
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
