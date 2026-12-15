"""§1063 定向变异：agent/inbox/claimed → 回合归属 → 同回合 turn/end 结算。

只改 Dsh.Acp 的 runtime / handlers / registry 与 Dsh.Acp.Tests 的判据，只跑 Dsh.Acp.Tests。
M1 打订阅事件名、M2 打所有权门、M3 打 turn/end 观察、M4 打回合号门、
M5 打换回合清终局、M6 打 Take 摘表、M7 打卸载摘订阅、M8 打结算传参、M9 打 End 摘表。

⚠️ 与所有 Dsh.Acp 变异脚本共用工程，必须串行运行。
用法：python porting/scripts/mut_acp_claimed_turn_wire.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {
    "runtime": REPO / "src/Dsh.Acp/AcpBridgeRuntime.cs",
    "handlers": REPO / "src/Dsh.Acp/AcpBridgeHandlers.cs",
    "registry": REPO / "src/Dsh.Acp/AcpClaimedTurnRegistry.cs",
    "tests": REPO / "test/Dsh.Acp.Tests/AcpProcessHostTests.cs",
    "regtests": REPO / "test/Dsh.Acp.Tests/AcpClaimedTurnRegistryTests.cs",
}
PROJECT = REPO / "test/Dsh.Acp.Tests/Dsh.Acp.Tests.csproj"
RAWS = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

T1 = "AcpProcessHostTests.AClaimedTurnEndSetsTheWireStopReasonThroughRealEvents"
T2 = "AcpProcessHostTests.AnEndFromAnotherTurnNeverSettlesThePrompt"
T3 = "AcpProcessHostTests.AClaimFromAnUnownedImpostorNeverBindsThePromptTurn"
T4 = "AcpProcessHostTests.ALateClaimAndEndAfterSettlementNeverStrikeTheNextPrompt"
T5 = "AcpProcessHostTests.AClaimAfterBridgeDisposeIsIgnored"
# §1064：输出失败归属依赖 claim 写入的回合号，claim 订阅被变异时同因红。
CLAIMED_OUTPUT_FAIL = "AcpProcessHostTests.AFailedAssistantProjectionRejectsTheClaimedTurn"
CLAIMED_OUTPUT_LATE = "AcpProcessHostTests.ALateFailureAfterSettlementNeverStrikesTheNextPrompt"
# §1066：结算前 await outputTail 的两条判据也依赖 claim 写入的回合号，订阅被打掉时同因红。
SETTLE_DRAIN_1 = "AcpProcessHostTests.AFailureArrivingOnlyAtSettleDrainRejectsThePrompt"
SETTLE_DRAIN_2 = "AcpProcessHostTests.AnInFlightProjectionFailureIsCaughtBySettleDrain"
R1 = "AcpClaimedTurnRegistryTests.AnEndBeforeAnyClaimIsNeverRecorded"
R2 = "AcpClaimedTurnRegistryTests.TheMatchingTurnEndIsRecorded"
R3 = "AcpClaimedTurnRegistryTests.AnEndFromAnotherTurnIsNeverRecorded"
R4 = "AcpClaimedTurnRegistryTests.ANewClaimDropsThePreviousTurnsEndReason"
R5 = "AcpClaimedTurnRegistryTests.UnknownSessionsAreNeverClaimedOrSettled"
R6 = "AcpClaimedTurnRegistryTests.TakeRemovesTheEntrySoALateEndCannotStrikeTheNextPrompt"
R7 = "AcpClaimedTurnRegistryTests.EndDropsTheEntrySoALateEndCannotBeRecorded"
BY_FULL = {"Dsh.Acp.Tests." + name: name for name in (
    T1, T2, T3, T4, T5, R1, R2, R3, R4, R5, R6, R7,
    CLAIMED_OUTPUT_FAIL, CLAIMED_OUTPUT_LATE, SETTLE_DRAIN_1, SETTLE_DRAIN_2)}
FAIL_RE = re.compile(
    r"\[xUnit\.net[^\]]*\]\s+"
    r"(Dsh\.Acp\.Tests\.[A-Za-z0-9_.]+)"
    r"(?:\([^\n]*\))?\s+\[FAIL\]"
)

# M1：订阅错事件名，真 claim 永远到不了桥 → T1 拿不到 turn/end 的 max_tokens。
SUB = (
    "        _claimSubscription = context.On(\n"
    "            AgentInboxEvents.Claimed,\n"
    "            args => OnInboxClaimed(args, agentOf));\n"
)
SUB_OFF = (
    "        _claimSubscription = context.On(\n"
    "            \"agent/inbox/claimed-mutant\",\n"
    "            args => OnInboxClaimed(args, agentOf));\n"
)

# M2：去所有权门，同 id 冒充者的 claim 串进在途 prompt。
OWN = (
    "        if (!AcpOwnershipGate.Owns(agentOf(payload.Agent.Id), payload.Agent))\n"
    "        {\n"
    "            return null;\n"
    "        }\n"
    "\n"
    "        _claimedTurns.Claim(payload.Agent.Id.ToString(), payload.Turn);\n"
)
OWN_OFF = (
    "        // ownership gate removed by mutation\n"
    "\n"
    "        _claimedTurns.Claim(payload.Agent.Id.ToString(), payload.Turn);\n"
)

# M3：session/event 的 turn/end 不再喂给归属表 → 同回合的终局丢失。
TURN_END = (
    "            case TurnEndEvent turnEnd:\n"
    "                // 上游 onSessionEvent 的 inflight.turn 门：同回合的 end 才归这条 prompt。\n"
    "                _claimedTurns.ObserveTurnEnd(sessionId, turnEnd.Turn, turnEnd.Reason);\n"
    "                break;\n"
)
TURN_END_OFF = ""

# M4：Observe 忽略回合号门 → 别的回合的 end 也结算。
TURN_MATCH = (
    "            if (!entry.Claimed || entry.Turn != turn)\n"
    "            {\n"
    "                return false;\n"
    "            }\n"
)
TURN_MATCH_OFF = (
    "            if (!entry.Claimed)\n"
    "            {\n"
    "                return false;\n"
    "            }\n"
)

# M5：新 claim 不清旧终局 → 换回合后旧 end 仍挂在这条 prompt 上。
CLEAR_END = (
    "            entry.Claimed = true;\n"
    "            entry.Turn = turn;\n"
    "            entry.EndReason = null;\n"
)
CLEAR_END_OFF = (
    "            entry.Claimed = true;\n"
    "            entry.Turn = turn;\n"
)

# M6：Take 只 peek 不摘表 → 下一条 prompt 继承旧终局。
TAKE = "        if (!_entries.TryRemove(sessionId, out var entry))\n"
TAKE_OFF = "        if (!_entries.TryGetValue(sessionId, out var entry))\n"

# M7：卸载不摘 claimSubscription，且去掉 _disposed 门 → 卸载后 claim 仍能写入。
DISPOSED_GUARD = (
    "        if (_disposed\n"
    "            || args.Length < 1\n"
    "            || args[0] is not AgentInboxClaimedPayload payload)\n"
)
DISPOSED_GUARD_OFF = (
    "        if (args.Length < 1\n"
    "            || args[0] is not AgentInboxClaimedPayload payload)\n"
)
DISPOSE = (
    "        _claimSubscription.Dispose();\n"
    "        _statusSubscription.Dispose();\n"
)
DISPOSE_OFF = "        _statusSubscription.Dispose();\n"

# M8：结算时把 turnEnd 丢掉，回到"handler 不传终局"的旧行为。
# §1064：Decide 第 2 参数从 null 变成 outputError，锚点保留它、只打第 4 参数 turnEnd。
PASS_END = (
    "                        promptToken.IsCancellationRequested, outputError, agentError, turnEnd);\n"
)
PASS_END_OFF = (
    "                        promptToken.IsCancellationRequested, outputError, agentError, null);\n"
)

# M9：End 只 peek 不摘表 → 迟到的 end 写进旧 entry。
END = "        _entries.TryRemove(sessionId, out _);\n"
END_OFF = "        _entries.TryGetValue(sessionId, out _);\n"

MUTATIONS: list[tuple[str, list[tuple[str, str, str]], set[str]]] = [
    # M1 打掉订阅：T1 + §1064 两条输出失败 + §1066 两条排空判据都拿不到 claim 回合，同因红。
    ("M1", [("runtime", SUB, SUB_OFF)], {T1, CLAIMED_OUTPUT_FAIL, CLAIMED_OUTPUT_LATE, SETTLE_DRAIN_1, SETTLE_DRAIN_2}),
    ("M2", [("runtime", OWN, OWN_OFF)], {T3}),
    ("M3", [("runtime", TURN_END, TURN_END_OFF)], {T1}),
    # R4 第 54 行断言换新回合后旧回合 (turn 7) 的迟到 end 必须被回合号门挡掉，同因 collateral。
    ("M4", [("registry", TURN_MATCH, TURN_MATCH_OFF)], {T2, R3, R4}),
    ("M5", [("registry", CLEAR_END, CLEAR_END_OFF)], {R4}),
    ("M6", [("registry", TAKE, TAKE_OFF)], {R6}),
    (
        "M7",
        [
            ("runtime", DISPOSED_GUARD, DISPOSED_GUARD_OFF),
            ("runtime", DISPOSE, DISPOSE_OFF),
            ("runtime", DISPOSE, DISPOSE_OFF),
        ],
        {T5},
    ),
    ("M8", [("handlers", PASS_END, PASS_END_OFF)], {T1}),
    ("M9", [("registry", END, END_OFF)], {R7}),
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
        for key, anchor, replacement in edits:
            count = originals[key].count(anchor)
            # M7 的卸载锚点要在两条路径各命中一次，其余锚点必须唯一。
            expected_count = 2 if anchor == DISPOSE else 1
            if count != expected_count:
                print(f"ANCHOR {label}: expected {expected_count} hit(s) in {key}, got {count}")
                problems += 1
            if anchor == replacement:
                print(f"NO-OP {label}")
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
                (RAWS / f"mut1063_{label}.log").write_text(output, encoding="utf-8")
                actual = reds(output)
                verdict = (
                    "TIMEOUT" if run_code == -1
                    else "RED" if actual else "GREEN"
                )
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
        restore_code == 0
        and restore_run == 0
        and not reds(restore_output)
        and re.search(r"通过:\s*\d+", restore_output) is not None
    )
    if not baseline_ok:
        print(f"RESTORE build={restore_code} run={restore_run}\n{build_out[-800:]}\n{restore_output[-2000:]}")
    print(f"RESTORE build={restore_code} run={restore_run} baseline_ok={baseline_ok}")

    print("\n=== VERDICT TABLE ===")
    all_discriminating = True
    red = green = other = 0
    for label, expected, actual, verdict in rows:
        missed = sorted(expected - actual)
        extra = sorted(actual - expected)
        ok = verdict == "RED" and not missed and not extra
        all_discriminating &= ok
        if ok:
            red += 1
        elif verdict == "GREEN":
            green += 1
        else:
            other += 1
        print(
            f"{label}: {verdict} expected={sorted(expected)} actual={sorted(actual)} "
            f"missed={missed} extra={extra} {'OK' if ok else 'NOT-DISCRIMINATING'}"
        )
    print(
        f"RED={red} GREEN={green} OTHER={other} "
        f"{'ALL DISCRIMINATING' if all_discriminating else 'NEEDS WORK'} "
        f"problems={problems} restore_ok={baseline_ok}"
    )
    return 0 if all_discriminating and baseline_ok and problems == 0 else 1


if __name__ == "__main__":
    sys.exit(main())
