"""§1061 定向变异：agent/error → 在途 ACP prompt 的错误认领与拒绝结算。

只改 Dsh.Acp 的 runtime / handlers / registry 与 Dsh.Acp.Tests 的判据，只跑 Dsh.Acp.Tests。
M1 打订阅事件名、M2 打所有权门、M3 打结算 Take、M4 打 messageQueued 门、
M5 打 Take 摘表、M6 打卸载摘订阅、M7 打错误链文本压过 stopReason。

⚠️ 与所有 Dsh.Acp 变异脚本共用工程，必须串行运行。
用法：python porting/scripts/mut_acp_agent_error_wire.py [--check|--only M1]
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
    "registry": REPO / "src/Dsh.Acp/AcpPromptErrorRegistry.cs",
    "tests": REPO / "test/Dsh.Acp.Tests/AcpProcessHostTests.cs",
    "regtests": REPO / "test/Dsh.Acp.Tests/AcpPromptErrorRegistryTests.cs",
}
PROJECT = REPO / "test/Dsh.Acp.Tests/Dsh.Acp.Tests.csproj"
RAWS = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

T1 = "AcpProcessHostTests.QueuedAgentErrorRejectsTheTurnThroughTheRealEvent"
T2 = "AcpProcessHostTests.AgentErrorBeforeTheMessageIsQueuedNeverStrikesTheTurn"
T3 = "AcpProcessHostTests.AgentErrorFromAnUnownedImpostorNeverStrikesTheTurn"
T4 = "AcpProcessHostTests.LateAgentErrorAfterSettlementNeverStrikesTheNextPrompt"
T5 = "AcpProcessHostTests.AgentErrorAfterBridgeDisposeIsIgnored"
R1 = "AcpPromptErrorRegistryTests.AnErrorBeforeMarkQueuedIsNeverClaimed"
R2 = "AcpPromptErrorRegistryTests.AnErrorForAnUnknownSessionIsNeverClaimed"
R3 = "AcpPromptErrorRegistryTests.AQueuedErrorIsClaimedAndTakenExactlyOnce"
R4 = "AcpPromptErrorRegistryTests.EndDropsTheEntrySoLateErrorsCannotStrikeTheNextPrompt"
R5 = "AcpPromptErrorRegistryTests.DescribeFlattensAnErrorChainToComparableText"
BY_FULL = {"Dsh.Acp.Tests." + name: name for name in (T1, T2, T3, T4, T5, R1, R2, R3, R4, R5)}
FAIL_RE = re.compile(
    r"\[xUnit\.net[^\]]*\]\s+"
    r"(Dsh\.Acp\.Tests\.[A-Za-z0-9_.]+)"
    r"(?:\([^\n]*\))?\s+\[FAIL\]"
)

# M1：订阅错误事件名，真 agent/error 永远到不了桥 → T1 拿到 end_turn 而非 reject。
SUB = (
    "        _errorSubscription = context.On(\n"
    "            AgentEventNames.Error,\n"
    "            args => OnAgentError(args, agentOf));\n"
)
SUB_OFF = (
    "        _errorSubscription = context.On(\n"
    "            \"agent/error-mutant\",\n"
    "            args => OnAgentError(args, agentOf));\n"
)

# M2：去掉所有权门，impostor 的错误串进同 id 的在途 prompt → T3 从 end_turn 变 reject。
# §1062：OnAgentStatus 里新增了同形的门，锚点要带上后续调用才能只打 error 这一处。
OWN = (
    "        if (!AcpOwnershipGate.Owns(agentOf(payload.Agent.Id), payload.Agent))\n"
    "        {\n"
    "            return null;\n"
    "        }\n"
    "\n"
    "        _promptErrors.Observe(\n"
)
OWN_OFF = (
    "        // ownership gate removed by mutation\n"
    "\n"
    "        _promptErrors.Observe(\n"
)

# M3：结算时忽略 Take 的错误 → T1/T4 拿到正常 stopReason 而非 turn failed。
SETTLE = (
    "                var agentError = promptErrorRegistry.Take(sessionId);\n"
    "                if (agentError is not null)\n"
)
SETTLE_OFF = (
    "                var agentError = (string?)null;\n"
    "                if (agentError is not null)\n"
)

# M4：Observe 忽略 messageQueued 门 → 未入队错误被认领。
QUEUED = "            return entry.Errors.ObserveAgentError(true, entry.MessageQueued, errorChain);\n"
QUEUED_OFF = "            return entry.Errors.ObserveAgentError(true, true, errorChain);\n"

# M5：Take 只 peek 不摘表 → "taken exactly once" 判据红。
TAKE = "        if (!_entries.TryRemove(sessionId, out var entry))\n"
TAKE_OFF = "        if (!_entries.TryGetValue(sessionId, out var entry))\n"

# M6：两条卸载路径都不摘 errorSubscription，且去掉 _disposed 门 → T5 仍能观察到错误写入。
DISPOSED_GUARD = (
    "        if (_disposed\n"
    "            || args.Length < 1\n"
    "            || args[0] is not AgentErrorPayload payload)\n"
)
DISPOSED_GUARD_OFF = (
    "        if (args.Length < 1\n"
    "            || args[0] is not AgentErrorPayload payload)\n"
)
DISPOSE_SYNC = (
    "        _errorSubscription.Dispose();\n"
    "        _topologySubscription.Dispose();\n"
    "        _approvalSubscription.Dispose();\n"
    "        _eventSubscription.Dispose();\n"
    "        _clientRequests.CancelAll();\n"
    "        _host.Dispose();\n"
)
DISPOSE_SYNC_OFF = (
    "        _topologySubscription.Dispose();\n"
    "        _approvalSubscription.Dispose();\n"
    "        _eventSubscription.Dispose();\n"
    "        _clientRequests.CancelAll();\n"
    "        _host.Dispose();\n"
)
DISPOSE_ASYNC = (
    "        _errorSubscription.Dispose();\n"
    "        _topologySubscription.Dispose();\n"
    "        _approvalSubscription.Dispose();\n"
    "        _eventSubscription.Dispose();\n"
    "        _clientRequests.CancelAll();\n"
    "        await _host.DisposeAsync().ConfigureAwait(false);\n"
)
DISPOSE_ASYNC_OFF = (
    "        _topologySubscription.Dispose();\n"
    "        _approvalSubscription.Dispose();\n"
    "        _eventSubscription.Dispose();\n"
    "        _clientRequests.CancelAll();\n"
    "        await _host.DisposeAsync().ConfigureAwait(false);\n"
)

# M7：Describe 把错误链摊平成固定文本 → T1/T4/R5 的 turn failed 文案不对。
DESCRIBE = "            _ => string.IsNullOrEmpty(error.Message) ? error.GetType().Name : error.Message,\n"
DESCRIBE_OFF = "            _ => \"mutated\",\n"

MUTATIONS: list[tuple[str, list[tuple[str, str, str]], set[str]]] = [
    # M1 错事件名同时咬 T4：T4 第一条 prompt 也依赖真 agent/error 被认领（同因 collateral）。
    ("M1", [("runtime", SUB, SUB_OFF)], {T1, T4}),
    ("M2", [("runtime", OWN, OWN_OFF)], {T3}),
    ("M3", [("handlers", SETTLE, SETTLE_OFF)], {T1, T4}),
    ("M4", [("registry", QUEUED, QUEUED_OFF)], {R1}),
    ("M5", [("registry", TAKE, TAKE_OFF)], {R3}),
    (
        "M6",
        [
            ("runtime", DISPOSED_GUARD, DISPOSED_GUARD_OFF),
            ("runtime", DISPOSE_SYNC, DISPOSE_SYNC_OFF),
            ("runtime", DISPOSE_ASYNC, DISPOSE_ASYNC_OFF),
        ],
        {T5},
    ),
    ("M7", [("registry", DESCRIBE, DESCRIBE_OFF)], {T1, T4, R5}),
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
                (RAWS / f"mut1061_{label}.log").write_text(output, encoding="utf-8")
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
