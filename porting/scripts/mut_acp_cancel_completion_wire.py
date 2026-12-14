"""§1062 定向变异：agent/status → 取消完成门 → 在途 prompt 等代理真 idle 才结算。

只改 Dsh.Acp 的 runtime / handlers / registry 与 Dsh.Acp.Tests 的判据，只跑 Dsh.Acp.Tests。
M1 打订阅事件名、M2 打所有权门、M3 打结算等待、M4 打 statusIdle 门、
M5 打 idle-start 立即完成、M6 打卸载摘订阅、M7 打 End 摘表、M8 打取消登记。

⚠️ 与所有 Dsh.Acp 变异脚本共用工程，必须串行运行。
用法：python porting/scripts/mut_acp_cancel_completion_wire.py [--check|--only M1]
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
    "registry": REPO / "src/Dsh.Acp/AcpCancelCompletionRegistry.cs",
    "tests": REPO / "test/Dsh.Acp.Tests/AcpProcessHostTests.cs",
    "regtests": REPO / "test/Dsh.Acp.Tests/AcpCancelCompletionRegistryTests.cs",
}
PROJECT = REPO / "test/Dsh.Acp.Tests/Dsh.Acp.Tests.csproj"
RAWS = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

T1 = "AcpProcessHostTests.RunningCancelWaitsForTheRealIdleEventBeforeResponding"
T2 = "AcpProcessHostTests.AnIdleStartedCancelNeedsNoStatusEventToSettle"
T3 = "AcpProcessHostTests.ARunningStatusDoesNotSettleTheCancelledPrompt"
T4 = "AcpProcessHostTests.AnUnownedIdleStatusDoesNotSettleTheCancelledPrompt"
T5 = "AcpProcessHostTests.AStatusAfterBridgeDisposeIsIgnored"
# M5/M8 的同因 collateral：既有判据的代理也是 Idle，idle-start 分支被删后会干等 5 秒。
T6 = "AcpProcessHostTests.ActivePromptCancelDoesNotAlsoCancelTheRegisteredAgent"
R1 = "AcpCancelCompletionRegistryTests.AnUnqueuedCancelCompletesImmediately"
R2 = "AcpCancelCompletionRegistryTests.AnIdleStartedCancelCompletesImmediately"
R3 = "AcpCancelCompletionRegistryTests.ARunningCancelWaitsForTheRealIdleStatus"
R4 = "AcpCancelCompletionRegistryTests.AnIdleStatusWithoutACancelIsIgnored"
R5 = "AcpCancelCompletionRegistryTests.EndDropsTheEntrySoALateIdleCannotStrikeTheNextPrompt"
R6 = "AcpCancelCompletionRegistryTests.CancelForAnUnknownSessionIsNeverCompleted"
R7 = "AcpCancelCompletionRegistryTests.WaitAsyncStaysPendingUntilTheIdleStatusArrives"
BY_FULL = {"Dsh.Acp.Tests." + name: name for name in (T1, T2, T3, T4, T5, T6, R1, R2, R3, R4, R5, R6, R7)}
FAIL_RE = re.compile(
    r"\[xUnit\.net[^\]]*\]\s+"
    r"(Dsh\.Acp\.Tests\.[A-Za-z0-9_.]+)"
    r"(?:\([^\n]*\))?\s+\[FAIL\]"
)

# M1：订阅错事件名，真 agent/status 永远到不了桥 → 三条等 idle 的判据撞 1.5 秒观察窗。
SUB = (
    "        _statusSubscription = context.On(\n"
    "            AgentEventNames.Status,\n"
    "            args => OnAgentStatus(args, agentOf));\n"
)
SUB_OFF = (
    "        _statusSubscription = context.On(\n"
    "            \"agent/status-mutant\",\n"
    "            args => OnAgentStatus(args, agentOf));\n"
)

# M2：去掉所有权门，同 id 冒充者的 idle 串进在途取消 → T4 提前结算。
OWN = (
    "        if (!AcpOwnershipGate.Owns(agentOf(payload.Agent.Id), payload.Agent))\n"
    "        {\n"
    "            return null;\n"
    "        }\n"
    "\n"
    "        _cancelCompletions.ObserveAgentStatus(\n"
)
OWN_OFF = (
    "        // ownership gate removed by mutation\n"
    "\n"
    "        _cancelCompletions.ObserveAgentStatus(\n"
)

# M3：结算前不等待完成门 → 取消响应当场发出，三条"不能提前结算"判据红。
WAIT = (
    "                if (promptToken.IsCancellationRequested && agentIdle is not null)\n"
    "                {\n"
    "                    await cancelCompletionRegistry.WaitAsync(sessionId).ConfigureAwait(false);\n"
    "                }\n"
)
WAIT_OFF = "                // cancellation completion wait removed by mutation\n"

# M4：Observe 忽略 statusIdle 门 → running 状态也结算取消。
STATUS_IDLE = (
    "                    entry.MessageQueued,\n"
    "                    entry.AdmissionAborted,\n"
    "                    statusIdle,\n"
    "                    entry.CancelStartedIdle))\n"
)
STATUS_IDLE_OFF = (
    "                    entry.MessageQueued,\n"
    "                    entry.AdmissionAborted,\n"
    "                    true,\n"
    "                    entry.CancelStartedIdle))\n"
)

# M5：Cancel 忽略 idle-start 立即完成分支 → 从 idle 发起的取消也要干等 idle。
IDLE_START = "            if (!entry.MessageQueued || agentWasIdle)\n"
IDLE_START_OFF = "            if (!entry.MessageQueued)\n"

# M6：卸载不摘 statusSubscription，且去掉 _disposed 门 → T5 观察到 idle 仍能结算。
DISPOSED_GUARD = (
    "        if (_disposed\n"
    "            || args.Length < 1\n"
    "            || args[0] is not AgentStatusPayload payload)\n"
)
DISPOSED_GUARD_OFF = (
    "        if (args.Length < 1\n"
    "            || args[0] is not AgentStatusPayload payload)\n"
)
DISPOSE_SYNC = (
    "        _statusSubscription.Dispose();\n"
    "        _errorSubscription.Dispose();\n"
    "        _topologySubscription.Dispose();\n"
    "        _approvalSubscription.Dispose();\n"
    "        _eventSubscription.Dispose();\n"
    "        _clientRequests.CancelAll();\n"
    "        _host.Dispose();\n"
)
DISPOSE_SYNC_OFF = (
    "        _errorSubscription.Dispose();\n"
    "        _topologySubscription.Dispose();\n"
    "        _approvalSubscription.Dispose();\n"
    "        _eventSubscription.Dispose();\n"
    "        _clientRequests.CancelAll();\n"
    "        _host.Dispose();\n"
)
DISPOSE_ASYNC = (
    "        _statusSubscription.Dispose();\n"
    "        _errorSubscription.Dispose();\n"
    "        _topologySubscription.Dispose();\n"
    "        _approvalSubscription.Dispose();\n"
    "        _eventSubscription.Dispose();\n"
    "        _clientRequests.CancelAll();\n"
    "        await _host.DisposeAsync().ConfigureAwait(false);\n"
)
DISPOSE_ASYNC_OFF = (
    "        _errorSubscription.Dispose();\n"
    "        _topologySubscription.Dispose();\n"
    "        _approvalSubscription.Dispose();\n"
    "        _eventSubscription.Dispose();\n"
    "        _clientRequests.CancelAll();\n"
    "        await _host.DisposeAsync().ConfigureAwait(false);\n"
)

# M7：End 只 peek 不摘表 → 迟到的 idle 串到下一条 prompt。
END = "        _entries.TryRemove(sessionId, out _);\n"
END_OFF = "        _entries.TryGetValue(sessionId, out _);\n"

# M8：取消令牌上不登记完成门 → 三条入口全都不写 entry，idle 无从结算；
#     idle-start 也失去立即完成（T2）。
REGISTER = (
    "            using var cancelRegistration = promptToken.Register(() =>\n"
    "                cancelCompletionRegistry.Cancel(sessionId, agentIdle?.Invoke(sessionId) ?? true));\n"
)
REGISTER_OFF = "            using var cancelRegistration = default(CancellationTokenRegistration);\n"

MUTATIONS: list[tuple[str, list[tuple[str, str, str]], set[str]]] = [
    ("M1", [("runtime", SUB, SUB_OFF)], {T1, T3, T4}),
    ("M2", [("runtime", OWN, OWN_OFF)], {T4}),
    ("M3", [("handlers", WAIT, WAIT_OFF)], {T1, T3, T4}),
    # M4 直接改的是 registry 内部对 statusIdle 的使用；wire 层 T3 的 running 观察点
    # 由 M1/M3/M8 覆盖，这里按"直接改变什么"只收 R3。
    ("M4", [("registry", STATUS_IDLE, STATUS_IDLE_OFF)], {R3}),
    ("M5", [("registry", IDLE_START, IDLE_START_OFF)], {T2, R2, T6}),
    (
        "M6",
        [
            ("runtime", DISPOSED_GUARD, DISPOSED_GUARD_OFF),
            ("runtime", DISPOSE_SYNC, DISPOSE_SYNC_OFF),
            ("runtime", DISPOSE_ASYNC, DISPOSE_ASYNC_OFF),
        ],
        {T5},
    ),
    ("M7", [("registry", END, END_OFF)], {R5}),
    ("M8", [("handlers", REGISTER, REGISTER_OFF)], {T1, T2, T3, T4, T6}),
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
                (RAWS / f"mut1062_{label}.log").write_text(output, encoding="utf-8")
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
