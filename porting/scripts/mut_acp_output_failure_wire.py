"""§1064 定向变异：assistant 输出投递失败 → 同回合 prompt reject。

只改 Dsh.Acp 的 runtime / handlers / outputTail / registry / claimedTurn 与 Dsh.Acp.Tests 的判据，
只跑 Dsh.Acp.Tests。M1 打失败回调接线、M2 打回合号门、M3 打首错 ??=、M4 打 Take 摘表、
M5 打结算传参、M6 打 End 摘表、M7 打 Observe 认领、M8 打 claimed turn 来源、M9 打会话归属。

⚠️ 与所有 Dsh.Acp 变异脚本共用工程，必须串行运行。
用法：python porting/scripts/mut_acp_output_failure_wire.py [--check|--only M1]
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
    "tail": REPO / "src/Dsh.Acp/AcpOutputTail.cs",
    "registry": REPO / "src/Dsh.Acp/AcpOutputFailureRegistry.cs",
    "claimed": REPO / "src/Dsh.Acp/AcpClaimedTurnRegistry.cs",
    "tests": REPO / "test/Dsh.Acp.Tests/AcpProcessHostTests.cs",
    "regtests": REPO / "test/Dsh.Acp.Tests/AcpOutputFailureRegistryTests.cs",
}
PROJECT = REPO / "test/Dsh.Acp.Tests/Dsh.Acp.Tests.csproj"
RAWS = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

T1 = "AcpProcessHostTests.AFailedAssistantProjectionRejectsTheClaimedTurn"
T2 = "AcpProcessHostTests.AFailedAssistantFromAnotherTurnNeverRejectsThePrompt"
T3 = "AcpProcessHostTests.AFailedAssistantWithoutAClaimNeverRejectsThePrompt"
T4 = "AcpProcessHostTests.ALateFailureAfterSettlementNeverStrikesTheNextPrompt"
T5 = "AcpProcessHostTests.AnOutputFailureAfterBridgeDisposeIsIgnored"
R1 = "AcpOutputFailureRegistryTests.AFailureWithNoActiveTurnIsNeverClaimed"
R2 = "AcpOutputFailureRegistryTests.TheMatchingTurnFailureIsClaimed"
R3 = "AcpOutputFailureRegistryTests.AFailureFromAnotherTurnIsNeverClaimed"
R4 = "AcpOutputFailureRegistryTests.TheFirstFailureWinsAndLaterOnesDoNotOverwrite"
R5 = "AcpOutputFailureRegistryTests.UnknownSessionsAreNeverClaimedOrSettled"
R6 = "AcpOutputFailureRegistryTests.TakeRemovesTheEntrySoALateFailureCannotStrikeTheNextPrompt"
R7 = "AcpOutputFailureRegistryTests.EndDropsTheEntrySoALateFailureCannotBeRecorded"
# §1066：结算前 await outputTail 的两条判据也依赖输出失败登记，打掉回调/接线时同因红。
SETTLE_DRAIN_1 = "AcpProcessHostTests.AFailureArrivingOnlyAtSettleDrainRejectsThePrompt"
SETTLE_DRAIN_2 = "AcpProcessHostTests.AnInFlightProjectionFailureIsCaughtBySettleDrain"
BY_FULL = {"Dsh.Acp.Tests." + name: name for name in (
    T1, T2, T3, T4, T5, R1, R2, R3, R4, R5, R6, R7, SETTLE_DRAIN_1, SETTLE_DRAIN_2)}
FAIL_RE = re.compile(
    r"\[xUnit\.net[^\]]*\]\s+"
    r"(Dsh\.Acp\.Tests\.[A-Za-z0-9_.]+)"
    r"(?:\([^\n]*\))?\s+\[FAIL\]"
)

# M1：runtime 构造 outputTail 时不接 onFailure 回调 → 真投影失败不登记 → T1 拿不到 reject。
TAIL_CB = (
    "            usageFacts,\n"
    "            (sessionId, eventTurn, failure) =>\n"
    "                _outputFailures.Observe(sessionId, eventTurn, _claimedTurns.Turn(sessionId), failure));\n"
)
TAIL_CB_OFF = (
    "            usageFacts);\n"
)

# M2：Observe 去掉回合号门 → 别回合失败也认领 → T2 / R3。
TURN_GATE = (
    "        if (activeTurn is null || activeTurn != eventTurn)\n"
    "        {\n"
    "            return false;\n"
    "        }\n"
)
TURN_GATE_OFF = ""

# M3：首错 ??= 改成后错覆盖 → R4（首错判据）。
FIRST_WINS = (
    "            if (entry.Error is not null)\n"
    "            {\n"
    "                return true;\n"
    "            }\n"
    "\n"
    "            entry.Error = failure;\n"
)
FIRST_WINS_OFF = "            entry.Error = failure;\n"

# M4：Take 只 peek 不摘表 → 迟到失败串下一条 → R6 / T4。
TAKE = "        if (!_entries.TryRemove(sessionId, out var entry))\n"
TAKE_OFF = "        if (!_entries.TryGetValue(sessionId, out var entry))\n"

# M5：结算时把 outputError 丢掉（回到 handler 一直传 null 的旧行为）→ T1。
PASS_OUTPUT = (
    "                        promptToken.IsCancellationRequested, outputError, agentError, turnEnd);\n"
)
PASS_OUTPUT_OFF = (
    "                        promptToken.IsCancellationRequested, null, agentError, turnEnd);\n"
)

# M6：End 只 peek 不摘表 → 迟到的失败写回旧 entry → R7。
END = "        _entries.TryRemove(sessionId, out _);\n"
END_OFF = "        _entries.TryGetValue(sessionId, out _);\n"

# M7：Observe 恒不认领 → T1 / R2。
OBSERVE_TRUE = (
    "            entry.Error = failure;\n"
    "            return true;\n"
)
OBSERVE_TRUE_OFF = (
    "            entry.Error = failure;\n"
    "            return false;\n"
)

# M8：失败回调里 claimed turn 来源改成永 null → 所有失败都没有在途回合 → T1。
CLAIMED_TURN = "_outputFailures.Observe(sessionId, eventTurn, _claimedTurns.Turn(sessionId), failure));\n"
CLAIMED_TURN_OFF = "_outputFailures.Observe(sessionId, eventTurn, null, failure));\n"

# M9：outputTail 的失败回调传错 sessionId → 失败落到不存在的会话，T1 的 prompt 拿不到。
WRONG_SESSION = (
    "            (sessionId, eventTurn, failure) =>\n"
    "                _outputFailures.Observe(sessionId, eventTurn, _claimedTurns.Turn(sessionId), failure));\n"
)
WRONG_SESSION_OFF = (
    "            (sessionId, eventTurn, failure) =>\n"
    "                _outputFailures.Observe(sessionId + \"-wrong\", eventTurn, _claimedTurns.Turn(sessionId), failure));\n"
)

MUTATIONS: list[tuple[str, list[tuple[str, str, str]], set[str]]] = [
    # M1 不接回调：T4 第一条 + §1066 两条排空判据都靠失败登记才 reject，同因红。
    ("M1", [("runtime", TAIL_CB, TAIL_CB_OFF)], {T1, T4, SETTLE_DRAIN_1, SETTLE_DRAIN_2}),
    # M2 去回合号门：无在途回合的失败也被认领，R1/T3/T5 同因红。
    ("M2", [("registry", TURN_GATE, TURN_GATE_OFF)], {T2, R3, R1, T3, T5}),
    # M3 首错覆盖：R4 断言第二次 Observe 后仍是 "first"，同因红。
    ("M3", [("registry", FIRST_WINS, FIRST_WINS_OFF)], {R4}),
    # M4 Take 不摘表：T4 第二条没有 emit 失败，摘不摘表不影响它，按实测去掉。
    ("M4", [("registry", TAKE, TAKE_OFF)], {R6}),
    # M5 结算丢 outputError：T4 第一条 + §1066 两条排空判据的 reject 都依赖它，同因红。
    ("M5", [("handlers", PASS_OUTPUT, PASS_OUTPUT_OFF)], {T1, T4, SETTLE_DRAIN_1, SETTLE_DRAIN_2}),
    ("M6", [("registry", END, END_OFF)], {R7}),
    # M7 Observe 返回值改 false：Error 仍写入，wire 不受影响；只认领返回值判据红。
    ("M7", [("registry", OBSERVE_TRUE, OBSERVE_TRUE_OFF)], {R2, R4, R6}),
    # M8 claimed turn 来源永 null：T4 第一条 + §1066 两条排空判据的 reject 也依赖它，同因红。
    ("M8", [("runtime", CLAIMED_TURN, CLAIMED_TURN_OFF)], {T1, T4, SETTLE_DRAIN_1, SETTLE_DRAIN_2}),
    # M9 归错会话：T4 第一条 + §1066 两条排空判据同样拿不到失败，同因红。
    ("M9", [("runtime", WRONG_SESSION, WRONG_SESSION_OFF)], {T1, T4, SETTLE_DRAIN_1, SETTLE_DRAIN_2}),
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
            if count != 1:
                print(f"ANCHOR {label}: expected 1 hit in {key}, got {count}")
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
                (RAWS / f"mut1064_{label}.log").write_text(output, encoding="utf-8")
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
