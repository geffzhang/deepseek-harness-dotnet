r"""§1109 变异：取消结算要等输出尾的调用时快照，且只等快照。

判据：Dsh.Acp.Tests 702 条中本刀新增的 4 条（AcpCancelledOutputDrainTests）。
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
        702,
    ),
}


def exe_of(target: str) -> Path:
    _, name, _ = TARGETS[target]
    base = Path(ARTIFACTS) / f"bin/{name}/debug" if ARTIFACTS else REPO / f"test/{name}/bin/Debug/net11.0"
    return base / f"{name}.exe"


def t(name: str, method: str) -> str:
    return f"{name}.{method}"


SUITE = "AcpCancelledOutputDrainTests"
WAIT = t(SUITE, "TCancelWaitsForQueuedOutputDrainBeforeResponding")
LATE = t(SUITE, "TLateOutputAfterCancelledSettlementDoesNotRewriteResult")
NOIDLE = t(SUITE, "TCancelWithoutAgentIdleStillDrainsOutputBeforeResponding")
UNCANCELLED = t(SUITE, "TUncancelledPromptDoesNotEnterCancellationOutputDrain")

SESSION = SRC_ACP / "AcpSession.cs"
TAIL = SRC_ACP / "AcpOutputTail.cs"

# A：整个输出尾 drain 被删掉——取消响应不再等已排队输出。
CANCEL_BLOCK = """            if (promptToken.IsCancellationRequested)
            {
                if (lifecycle.AgentIdle is not null)
                {
                    await lifecycle.CancelCompletions.WaitAsync(sessionId).ConfigureAwait(false);
                }

                // §1109：上游 cancelPrompt 的 `done.resolve(this.outputTail)` 把输出尾当作
                // cancellationDone 的兑现值——Promise resolve 一个 thenable 会 adoption，
                // 所以 `await cancelled` 还要等这条 tail 排空。本仓完成门只等 idle，§1107
                // 的取消竞速又把整个 SettleDrainer 跳过，这里补回这一步：只等调用那一刻的
                // 快照尾，取消后新排入的 summary 既不等待，也不能改写已经决定的 cancelled。
                if (lifecycle.OutputTail is not null)
                {
                    await lifecycle.OutputTail.DrainAsync().ConfigureAwait(false);
                }
            }
"""
CANCEL_NO_DRAIN = """            if (promptToken.IsCancellationRequested)
            {
                if (lifecycle.AgentIdle is not null)
                {
                    await lifecycle.CancelCompletions.WaitAsync(sessionId).ConfigureAwait(false);
                }
            }
"""

# B：把 drain 限制在 AgentIdle 门内——薄入口没有 idle 观察就不等输出。
CANCEL_GATE_INSIDE = """            if (promptToken.IsCancellationRequested)
            {
                if (lifecycle.AgentIdle is not null)
                {
                    await lifecycle.CancelCompletions.WaitAsync(sessionId).ConfigureAwait(false);

                    if (lifecycle.OutputTail is not null)
                    {
                        await lifecycle.OutputTail.DrainAsync().ConfigureAwait(false);
                    }
                }
            }
"""

# C：未取消也 drain——普通 prompt 被在途输出挂住。
CANCEL_COND_ALWAYS = """            if (promptToken.IsCancellationRequested || lifecycle.OutputTail is not null)
            {
                if (lifecycle.AgentIdle is not null && promptToken.IsCancellationRequested)
                {
                    await lifecycle.CancelCompletions.WaitAsync(sessionId).ConfigureAwait(false);
                }

                if (lifecycle.OutputTail is not null)
                {
                    await lifecycle.OutputTail.DrainAsync().ConfigureAwait(false);
                }
            }
"""

# D：drain 从"调用时快照"变成"追着新排入的尾不放"——取消后被排入的 summary 也等。
DRAIN_SNAPSHOT = """    public Task DrainAsync()
    {
        lock (_tailGate)
        {
            return _tail;
        }
    }
"""
DRAIN_CHASING = """    public async Task DrainAsync()
    {
        while (true)
        {
            Task tail;
            lock (_tailGate)
            {
                tail = _tail;
            }

            await tail.ConfigureAwait(false);
            lock (_tailGate)
            {
                if (tail == _tail)
                {
                    return;
                }
            }
        }
    }
"""

MUTATIONS = [
    ("M1109-A", SESSION, CANCEL_BLOCK, CANCEL_NO_DRAIN, {WAIT, LATE, NOIDLE}),
    ("M1109-B", SESSION, CANCEL_BLOCK, CANCEL_GATE_INSIDE, {NOIDLE}),
    ("M1109-C", SESSION, CANCEL_BLOCK, CANCEL_COND_ALWAYS, {UNCANCELLED}),
    ("M1109-D", TAIL, DRAIN_SNAPSHOT, DRAIN_CHASING, {LATE}),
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
                (LOGDIR / f"mut1109_{label}.log").write_text(output, encoding="utf-8")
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
