r"""§1110 变异：quiescence 第三格 drain 后的 idleAt 复检不可删。

判据：Dsh.Acp.Tests 703 条中本刀新增的 1 条（ASettleRejoinsWhenAgentLeavesIdleDuringOutputDrain）。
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
        703,
    ),
}


def exe_of(target: str) -> Path:
    _, name, _ = TARGETS[target]
    base = Path(ARTIFACTS) / f"bin/{name}/debug" if ARTIFACTS else REPO / f"test/{name}/bin/Debug/net11.0"
    return base / f"{name}.exe"


def t(name: str, method: str) -> str:
    return f"{name}.{method}"


SUITE = "AcpProcessHostTests"
RECHECK = t(SUITE, "ASettleRejoinsWhenAgentLeavesIdleDuringOutputDrain")

RUNTIME = SRC_ACP / "AcpBridgeRuntime.cs"

# 生产：SettleDrainAsync 第三格——drain 后 idleAt 复检失败要回到循环顶。
THIRD_CELL = """            if (!joined && agent.Status == AgentStatus.Idle && agent.Session.Seq.Equals(idleSeq))
            {
                await _outputTail.DrainAsync().ConfigureAwait(false);
                // 上游第三处：drain 后 `isCancelled() || idleAt(idleSeq)` 才 break。
                if (_isCancelled(sessionId)
                    || (agent.Status == AgentStatus.Idle && agent.Session.Seq.Equals(idleSeq)))
                {
                    break;
                }
            }
"""
# A：drain 后无条件 break（删掉 idleAt 复检）——drain 期间离开 idle 被漏掉。
BREAK_AFTER_DRAIN = """            if (!joined && agent.Status == AgentStatus.Idle && agent.Session.Seq.Equals(idleSeq))
            {
                await _outputTail.DrainAsync().ConfigureAwait(false);
                break;
            }
"""
# B：第三格 idleAt 复检去掉 status 那一半（只留 seq）——drain 期间 status 变化被漏掉。
RECHECK_SEQ_ONLY = """            if (!joined && agent.Status == AgentStatus.Idle && agent.Session.Seq.Equals(idleSeq))
            {
                await _outputTail.DrainAsync().ConfigureAwait(false);
                if (_isCancelled(sessionId)
                    || agent.Session.Seq.Equals(idleSeq))
                {
                    break;
                }
            }
"""
# C：去掉第三格 drain 本身（保留复检）——in-flight 投递不再排空，投影失败漏归。
NO_DRAIN_KEEP_RECHECK = """            if (!joined && agent.Status == AgentStatus.Idle && agent.Session.Seq.Equals(idleSeq))
            {
                // 第三格 drain 被删；复检保留。
                if (_isCancelled(sessionId)
                    || (agent.Status == AgentStatus.Idle && agent.Session.Seq.Equals(idleSeq)))
                {
                    break;
                }
            }
"""

MUTATIONS = [
    ("M1110-A", RUNTIME, THIRD_CELL, BREAK_AFTER_DRAIN, {RECHECK}),
    ("M1110-B", RUNTIME, THIRD_CELL, RECHECK_SEQ_ONLY, {RECHECK}),
    # C 删第三格 drain 后，in-flight 投影失败漏归——AnInFlightProjectionFailureIsCaughtBySettleDrain
    # 正是钉这条的同因 collateral，一并列入 expected。
    ("M1110-C", RUNTIME, THIRD_CELL, NO_DRAIN_KEEP_RECHECK,
     {RECHECK, t(SUITE, "AnInFlightProjectionFailureIsCaughtBySettleDrain")}),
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
                (LOGDIR / f"mut1110_{label}.log").write_text(output, encoding="utf-8")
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
