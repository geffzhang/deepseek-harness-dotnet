"""§1069 定向变异：session/prompt 结算前的 idle+seq 快照循环、join 子代理森林、
waitForChildren 的 children 布尔，以及排空在途输出尾（上游 settleAfterQuiescence）。

只改 Dsh.Acp 的 handlers / runtime 与 Dsh.Acp.Tests 的判据，只跑 Dsh.Acp.Tests。
M1 删结算前 drain、M2 drain 移到 Take 之后（顺序错）、M3 runtime 默认不接真 drain、
M4 删默认 drainer 的 join 块、M6 runtime 默认 drainer 退回只排空不 join、
M7 handler 传错 sessionId 导致 join 找不到代理、M8 删 idle 等待、M9 两道 status/seq 复检都改成恒真
（只改一道会被另一道救回）、M10 保留 waiter 调用却忽略 children 布尔、M11 直接不调 waiter、
M12 runtime 默认不从 context 取 subagents 服务（只影响默认装配判据 T7）。
注：把 join 挪到 outputTail.DrainAsync 之后在本仓同步投递模型下语义等价（emit 完成时投递也完成），
不是有效变异，已移除。

⚠️ 与所有 Dsh.Acp 变异脚本共用工程，必须串行运行。
用法：python porting/scripts/mut_settle_drain.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {
    "handlers": REPO / "src/Dsh.Acp/AcpBridgeHandlers.cs",
    "runtime": REPO / "src/Dsh.Acp/AcpBridgeRuntime.cs",
}
PROJECT = REPO / "test/Dsh.Acp.Tests/Dsh.Acp.Tests.csproj"
RAWS = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

T1 = "AcpProcessHostTests.AFailureArrivingOnlyAtSettleDrainRejectsThePrompt"
T2 = "AcpProcessHostTests.AnInFlightProjectionFailureIsCaughtBySettleDrain"
T3 = "AcpProcessHostTests.ASubagentFailureJoinedBeforeSettleRejectsThePrompt"
T4 = "AcpProcessHostTests.ASettleWaitsForIdleBeforeJoiningChildren"
T5 = "AcpProcessHostTests.ASettleRejoinsWhenAgentLeavesIdleDuringJoin"
T6 = "AcpProcessHostTests.ASettleRejoinsWhenChildrenWereJoined"
T7 = "AcpProcessHostTests.ASettleUsesContextSubagentWaiterByDefault"
BY_FULL = {"Dsh.Acp.Tests." + name: name for name in (T1, T2, T3, T4, T5, T6, T7)}
FAIL_RE = re.compile(
    r"\[xUnit\.net[^\]]*\]\s+"
    r"(Dsh\.Acp\.Tests\.[A-Za-z0-9_.]+)"
    r"(?:\([^\n]*\))?\s+\[FAIL\]"
)

# M1：删掉结算前 drain 块 → 失败在 Take 时还没到达归属表 → 两条判据都误报 end_turn。
DRAIN_BLOCK = (
    "                if (settleDrainer is not null)\n"
    "                {\n"
    "                    await settleDrainer(sessionId).ConfigureAwait(false);\n"
    "                }\n"
    "\n"
)
DRAIN_BLOCK_OFF = ""

DRAIN_CALL = "                    await settleDrainer(sessionId).ConfigureAwait(false);\n"
DRAIN_CALL_WRONG = "                    await settleDrainer(\"__wrong__\").ConfigureAwait(false);\n"

# M2：把 drain 块移到三个 Take 之后（`stopReason` 行之后），顺序倒置 → Take 时失败未到。
STOP_REASON = "                var stopReason = result.StopReason;\n"
STOP_REASON_MOVED = STOP_REASON + DRAIN_BLOCK

# M3：runtime 默认不接真 drain（保留判据注入的 drainer）→ 走默认的真在途判据 T2 与 join 判据 T3 都红。
DEFAULT_DRAIN = "            settleDrainer: settleDrainer ?? SettleDrainAsync);\n"
DEFAULT_DRAIN_OFF = "            settleDrainer: settleDrainer);\n"

# §1069 循环版默认 drainer：M4 删 join、M8 删 idle 等待、M9 两道 status/seq 复检都改恒真。
SETTLE_METHOD = (
    "    private async Task SettleDrainAsync(string sessionId)\n"
    "    {\n"
    "        var agent = _agentOf(new SessionId(sessionId));\n"
    "        if (agent is null || _drainDescendants is null)\n"
    "        {\n"
    "            await _outputTail.DrainAsync().ConfigureAwait(false);\n"
    "            return;\n"
    "        }\n"
    "\n"
    "        while (true)\n"
    "        {\n"
    "            await agent.WhenIdleAsync().ConfigureAwait(false);\n"
    "            var idleSeq = agent.Session.Seq;\n"
    "\n"
    "            await _drainDescendants([agent]).ConfigureAwait(false);\n"
    "\n"
    "            // §1069：上游 `children || !idleAt(idleSeq)` 的 children 格。waiter 返回 true 表示\n"
    "            // 这一轮真的 join 过后代工作，此时 status/seq 即便看着稳定也不能收口——重查一轮，\n"
    "            // 否则后代在 join 末尾产生的 assistant 事件会落在 drain 之后被漏掉。\n"
    "            var joined = await _waitForChildren(agent).ConfigureAwait(false);\n"
    "\n"
    "            if (!joined && agent.Status == AgentStatus.Idle && agent.Session.Seq.Equals(idleSeq))\n"
    "            {\n"
    "                await _outputTail.DrainAsync().ConfigureAwait(false);\n"
    "                if (agent.Status == AgentStatus.Idle && agent.Session.Seq.Equals(idleSeq))\n"
    "                {\n"
    "                    break;\n"
    "                }\n"
    "            }\n"
    "\n"
    "            await Task.Yield();\n"
    "        }\n"
    "    }\n"
)
JOIN_LINE = "            await _drainDescendants([agent]).ConfigureAwait(false);\n"
IDLE_LINE = "            await agent.WhenIdleAsync().ConfigureAwait(false);\n"
# 两道复检都要改恒真：只改第一道会被 drain 后的第二道复检救回（循环重来），语义等价假绿。
STABLE_GATE = (
    "            if (!joined && agent.Status == AgentStatus.Idle "
    "&& agent.Session.Seq.Equals(idleSeq))\n"
)
RECHECK_GATE = (
    "                if (agent.Status == AgentStatus.Idle "
    "&& agent.Session.Seq.Equals(idleSeq))\n"
)
# 用运行时恒真但编译器认为可为假的表达式，避免 if 恒真让末尾 Task.Yield 触发 CS0162。
ALWAYS_TRUE = "if (DateTime.UtcNow.Ticks > 0)\n"
SETTLE_METHOD_NO_JOIN = SETTLE_METHOD.replace(JOIN_LINE, "")
SETTLE_METHOD_NO_IDLE = SETTLE_METHOD.replace(IDLE_LINE, "")
SETTLE_METHOD_NO_RECHECK = (
    SETTLE_METHOD
    .replace(STABLE_GATE, "            " + ALWAYS_TRUE)
    .replace(RECHECK_GATE, "                " + ALWAYS_TRUE)
)
assert SETTLE_METHOD_NO_JOIN != SETTLE_METHOD
assert SETTLE_METHOD_NO_IDLE != SETTLE_METHOD
assert SETTLE_METHOD_NO_RECHECK.count("if (DateTime.UtcNow.Ticks > 0)") == 2

# M10/M11：children 布尔的两条独立打点。M10 保留 waiter 调用却把返回值丢掉（忽略布尔），
# M11 直接不调 waiter（把 joined 写死 false）。两者都应让 T6/T7 的"重来一轮"消失。
JOINED_LINE = "            var joined = await _waitForChildren(agent).ConfigureAwait(false);\n"
JOINED_IGNORED = (
    "            _ = await _waitForChildren(agent).ConfigureAwait(false);\n"
    "            var joined = false;\n"
)
JOINED_FALSE = "            var joined = false;\n"

# M12：runtime 默认装配不从 context 取 subagents 服务（只保留显式注入）。
CONTEXT_WAITER = (
    "        var subagents = context.Get<ISubagentWaiter>(SubagentWaiter.ServiceName, strict: false);\n"
    "        _waitForChildren = waitForChildren\n"
    "            ?? (subagents is not null ? subagents.WaitForChildrenAsync : static _ => Task.FromResult(false));\n"
)
# 括号不能省：`a ?? static _ => ...` 会被解析成 `(a ?? static _) => ...` → CS1002。
CONTEXT_WAITER_OFF = "        _waitForChildren = waitForChildren ?? (static _ => Task.FromResult(false));\n"

# M6：runtime 默认 drainer 退回只排空不 join（保留真 drain 以便 T2 仍绿）。
# 用带 sessionId 的 lambda 包一层，避免 Func<string, Task> 与 Func<Task> 方法组类型不符。
DEFAULT_DRAIN_NO_JOIN = (
    "            settleDrainer: settleDrainer ?? (sid => _outputTail.DrainAsync()));\n"
)

MUTATIONS: list[tuple[str, list[tuple[str, str, str]], set[str]]] = [
    ("M1", [("handlers", DRAIN_BLOCK, DRAIN_BLOCK_OFF)], {T1, T2, T3, T4, T5, T6, T7}),
    ("M2", [("handlers", DRAIN_BLOCK, ""), ("handlers", STOP_REASON, STOP_REASON_MOVED)], {T1, T2, T3, T5, T6, T7}),
    ("M3", [("runtime", DEFAULT_DRAIN, DEFAULT_DRAIN_OFF)], {T2, T3, T4, T5, T6, T7}),
    ("M4", [("runtime", SETTLE_METHOD, SETTLE_METHOD_NO_JOIN)], {T3, T4, T5}),
    ("M6", [("runtime", DEFAULT_DRAIN, DEFAULT_DRAIN_NO_JOIN)], {T3, T4, T5, T6, T7}),
    ("M7", [("handlers", DRAIN_CALL, DRAIN_CALL_WRONG)], {T3, T4, T5, T6, T7}),
    ("M8", [("runtime", SETTLE_METHOD, SETTLE_METHOD_NO_IDLE)], {T4}),
    # M9 打掉的是整道 idle/seq 复检循环，T6/T7 的 children 分支要靠这道循环重来才成立——同因 collateral。
    ("M9", [("runtime", SETTLE_METHOD, SETTLE_METHOD_NO_RECHECK)], {T5, T6, T7}),
    ("M10", [("runtime", JOINED_LINE, JOINED_IGNORED)], {T6, T7}),
    ("M11", [("runtime", JOINED_LINE, JOINED_FALSE)], {T6, T7}),
    ("M12", [("runtime", CONTEXT_WAITER, CONTEXT_WAITER_OFF)], {T7}),
]


def build() -> tuple[int, str]:
    proc = subprocess.run(
        ["dotnet", "build", str(PROJECT), "-c", "Debug", "--no-restore", "--nologo",
         "-m:1", "-nodeReuse:false"],
        cwd=str(REPO), capture_output=True, text=True,
        encoding="utf-8", errors="replace",
    )
    return proc.returncode, proc.stdout + proc.stderr


def run_all() -> tuple[int, str]:
    try:
        proc = subprocess.run(
            ["dotnet", "test", str(PROJECT), "-c", "Debug", "--no-build", "--no-restore",
             "--nologo", "-m:1", "-nodeReuse:false"],
            cwd=str(REPO), capture_output=True, text=True,
            encoding="utf-8", errors="replace", timeout=300,
        )
    except subprocess.TimeoutExpired:
        return -1, "TIMEOUT"
    return proc.returncode, proc.stdout + proc.stderr


def reds(output: str) -> set[str]:
    return {BY_FULL.get(full, full) for full in FAIL_RE.findall(output)}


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
    for label, edits, _ in MUTATIONS:
        for key, anchor, _ in edits:
            count = originals[key].count(anchor)
            if count != 1:
                print(f"ANCHOR {label}: expected 1 hit in {key}, got {count}")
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
        for label, edits, expected in mutations:
            current = dict(originals)
            for key, anchor, replacement in edits:
                current[key] = current[key].replace(anchor, replacement, 1)
            for key, path in SOURCES.items():
                write(path, current[key])
            try:
                build_code, build_out = build()
                if build_code != 0:
                    rows.append((label, expected, set(), "BUILD-FAIL"))
                    print(f"{label} BUILD-FAIL\n{build_out[-1200:]}")
                    continue
                run_code, output = run_all()
                (RAWS / f"mut_settle_{label}.log").write_text(output, encoding="utf-8")
                actual = reds(output)
                verdict = "TIMEOUT" if run_code == -1 else "RED" if actual else "GREEN"
                rows.append((label, expected, actual, verdict))
                print(f"{label} {verdict} n={len(actual)} actual={sorted(actual)}")
            finally:
                for key, path in SOURCES.items():
                    write(path, originals[key])
    finally:
        for key, path in SOURCES.items():
            write(path, originals[key])

    restore_code, build_out = build()
    restore_run, restore_output = run_all() if restore_code == 0 else (1, "")
    baseline_ok = (
        restore_code == 0 and restore_run == 0 and not reds(restore_output)
        and re.search(r"通过:\s*\d+", restore_output) is not None
    )
    if not baseline_ok:
        print(f"RESTORE build={restore_code} run={restore_run}\n{build_out[-800:]}\n{restore_output[-2000:]}")
    print(f"RESTORE build={restore_code} run={restore_run} baseline_ok={baseline_ok}")

    print("\n=== VERDICT TABLE ===")
    all_discriminating = True
    for label, expected, actual, verdict in rows:
        missed = sorted(expected - actual)
        extra = sorted(actual - expected)
        ok = verdict == "RED" and not missed and not extra
        all_discriminating &= ok
        print(
            f"{label}: {verdict} expected={sorted(expected)} actual={sorted(actual)} "
            f"missed={missed} extra={extra} {'OK' if ok else 'NOT-DISCRIMINATING'}"
        )
    print(f"{'ALL DISCRIMINATING' if all_discriminating else 'NEEDS WORK'} problems={problems} restore_ok={baseline_ok}")
    return 0 if all_discriminating and baseline_ok and problems == 0 else 1


if __name__ == "__main__":
    sys.exit(main())
