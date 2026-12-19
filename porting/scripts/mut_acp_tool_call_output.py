r"""§1089 定向变异：tool/call 输出投影接线（会话模块／薄桥分派／输出尾串行与 wire 投影）。

判据：Dsh.Acp.Tests 607 条中的 5 条 §1089 判据：

  T_ORDER    AcpProductionBridgeTests.OutputTailSerializesToolCallBetweenAssistantAndToolResult
  T_RAW      AcpProductionBridgeTests.OutputTailToolCallKeepsMalformedRawInputAndContainsFailure
  T_QUEUE    AcpProductionBridgeTests.OutputTailQueuesToolCallBehindPendingAssistantDelivery
  T_RUNTIME  AcpProductionBridgeTests.RuntimeProjectsToolCallFromOwnedSessionAfterAssistant
  T_SESSION  AcpSessionTests.SessionEventToolCallRoutesThroughBoundOutputTail

  M1089-A  AcpSession.OnSessionEvent 的 tool/call 分支移除 → 会话模块路径不投影。
  M1089-B  AcpBridgeRuntime.DispatchProjected 的 tool/call 分支移除 → 薄桥路径保持静默。
  M1089-C  ProjectToolCall 不再通知 → 所有路径都收不到 tool_call。
  M1089-D  DeliverToolCallAsync 不走串行尾而立刻同步投影 → 越过在途助手投递乱序。
  M1089-E  ToolCallWire 丢弃已解析 JSON 只留原始字符串 → rawInput 解析对象丢失。
  M1089-F  ToolCallWire 丢弃原始字符串 → 畸形模型输入 rawInput 变成 null。
  M1089-G  ToolCallWire 的 kind 不再取投影值 → wire 类别漂移。
  M1089-H  ProjectToolCall 的 catch 重新抛出 → 通知失败打断投递链而非按 warn 吞掉。

用法：python porting/scripts/mut_acp_tool_call_output.py [M1089-A ...]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path("E:/GitHub/deepseek-harness-dotnet")
TAIL = REPO / "src/Dsh.Acp/AcpOutputTail.cs"
SESSION = REPO / "src/Dsh.Acp/AcpSession.cs"
RUNTIME = REPO / "src/Dsh.Acp/AcpBridgeRuntime.cs"
PROJECT = REPO / "test/Dsh.Acp.Tests/Dsh.Acp.Tests.csproj"
LOGDIR = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

# 可选：E 盘紧张时把构建产物放 C 盘（先不带 --no-restore 跑一次建好 artifacts obj）。
ARTIFACTS = os.environ.get("DSH_MUT_ARTIFACTS")
EXE = (
    Path(ARTIFACTS) / "bin/Dsh.Acp.Tests/debug/Dsh.Acp.Tests.exe"
    if ARTIFACTS
    else REPO / "test/Dsh.Acp.Tests/bin/Debug/net11.0/Dsh.Acp.Tests.exe"
)

T_ORDER = "AcpProductionBridgeTests.OutputTailSerializesToolCallBetweenAssistantAndToolResult"
T_RAW = "AcpProductionBridgeTests.OutputTailToolCallKeepsMalformedRawInputAndContainsFailure"
T_QUEUE = "AcpProductionBridgeTests.OutputTailQueuesToolCallBehindPendingAssistantDelivery"
T_RUNTIME = "AcpProductionBridgeTests.RuntimeProjectsToolCallFromOwnedSessionAfterAssistant"
T_SESSION = "AcpSessionTests.SessionEventToolCallRoutesThroughBoundOutputTail"
ALL_FIVE = {T_ORDER, T_RAW, T_QUEUE, T_RUNTIME, T_SESSION}

SESSION_BRANCH = """            else if (@event is ToolCallEvent toolCall)
            {
                var tail = _outputTail ?? lifecycle.OutputTail;
                if (tail is not null) _ = tail.DeliverToolCallAsync(SessionId, toolCall);
            }
"""
RUNTIME_BRANCH = """            case ToolCallEvent toolCall:
                _ = _outputTail.DeliverToolCallAsync(sessionId, toolCall);
                break;
"""
QUEUE_BLOCK = """            var previous = _tail;
            var delivery = previous.ContinueWith(
                _ => ProjectToolCall(sessionId, @event),
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
            _tail = delivery;
            return delivery;
"""
QUEUE_INLINE = """            var delivery = _tail;
            ProjectToolCall(sessionId, @event);  // 变异 M1089-D：不排在在途投递之后
            return delivery;
"""
CATCH_BLOCK = """        catch (Exception error)
        {
            // 上游 tool/call 投递失败只记 warn、不归给 inflight prompt；本仓以 FirstError 留痕。
            RecordFailure(error);
        }
"""
CATCH_RETHROW = """        catch (Exception error)
        {
            // 变异 M1089-H：失败不再吞掉
            RecordFailure(error);
            throw;
        }
"""

MUTATIONS = [
    ("M1089-A", SESSION, SESSION_BRANCH, "            // 变异 M1089-A：tool/call 分支移除\n", {T_SESSION}),
    ("M1089-B", RUNTIME, RUNTIME_BRANCH, "            // 变异 M1089-B：tool/call 分支移除\n", {T_RUNTIME}),
    (
        "M1089-C",
        TAIL,
        "            _notify(sessionId, ToolCallWire(update));\n",
        "            // 变异 M1089-C：不通知\n",
        ALL_FIVE,
    ),
    ("M1089-D", TAIL, QUEUE_BLOCK, QUEUE_INLINE, {T_QUEUE}),
    (
        "M1089-E",
        TAIL,
        "            JsonNode node => node,\n",
        "            JsonNode => null,  // 变异 M1089-E\n",
        {T_ORDER, T_QUEUE, T_RUNTIME, T_SESSION},
    ),
    (
        "M1089-F",
        TAIL,
        "            string text => JsonValue.Create(text),\n",
        "            string => null,  // 变异 M1089-F\n",
        {T_RAW},
    ),
    (
        "M1089-G",
        TAIL,
        '            ["kind"] = update.Kind,\n',
        '            ["kind"] = "edit",  // 变异 M1089-G\n',
        {T_ORDER, T_RUNTIME, T_SESSION},
    ),
    ("M1089-H", TAIL, CATCH_BLOCK, CATCH_RETHROW, {T_RAW}),
]

FAIL_RE = re.compile(r"^\s+([Dsh][A-Za-z0-9_.]+)(?:\([^)]*\))? \[FAIL\]", re.M)


def build() -> tuple[int, str]:
    cmd = ["dotnet", "build", str(PROJECT), "--nologo", "--no-restore"]
    if not os.environ.get("DSH_MUT_INCREMENTAL"):
        cmd.append("--no-incremental")
    if ARTIFACTS:
        cmd += ["--artifacts-path", ARTIFACTS]
    proc = subprocess.run(
        cmd,
        cwd=str(REPO), capture_output=True, text=True,
        encoding="utf-8", errors="replace",
    )
    return proc.returncode, proc.stdout + proc.stderr


def run() -> tuple[int, str]:
    try:
        proc = subprocess.run(
            [str(EXE)], cwd=str(REPO), capture_output=True, text=True,
            encoding="utf-8", errors="replace", timeout=120,
        )
    except subprocess.TimeoutExpired:
        return -1, "TIMEOUT"
    return 0, proc.stdout + proc.stderr


def reds(output: str) -> set[str]:
    result = set()
    for full in FAIL_RE.findall(output):
        prefix = "Dsh.Acp.Tests."
        name = full[len(prefix):] if full.startswith(prefix) else full
        result.add(name)
    return result


def read(path: Path) -> tuple[str, str]:
    with path.open("r", encoding="utf-8", newline="") as handle:
        text = handle.read()
    return text, "\r\n" if "\r\n" in text else "\n"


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
                code, out = build()
                if code != 0:
                    rows.append((label, expected, set(), "BUILD-FAIL"))
                    print(f"{label} BUILD-FAIL\n{out[-1000:]}")
                    continue
                run_code, output = run()
                (LOGDIR / f"mut1089_{label}.log").write_text(output, encoding="utf-8")
                actual = reds(output)
                rows.append((label, expected, actual, "TIMEOUT" if run_code == -1 else "RED" if actual else "GREEN"))
                print(f"{label} actual={sorted(actual)} expected={sorted(expected)}")
            finally:
                write(path, original, newline)
    finally:
        for path, (original, newline) in originals.items():
            write(path, original, newline)

    restore_code, restore_out = build()
    restore_run, restore_output = run() if restore_code == 0 else (1, "")
    baseline_ok = (
        restore_code == 0
        and restore_run == 0
        and not reds(restore_output)
        and re.search(r"Total:\s*607\b", restore_output) is not None
    )
    print(f"RESTORE build={restore_code} run={restore_run} baseline_ok={baseline_ok}")
    if not baseline_ok:
        print(restore_out[-800:])
        print(restore_output[-800:])

    ok = baseline_ok
    for label, expected, actual, verdict in rows:
        good = verdict == "RED" and expected == actual
        ok &= good
        print(f"{label}: {verdict} missed={sorted(expected-actual)} extra={sorted(actual-expected)} {'OK' if good else 'NOT-DISCRIMINATING'}")
    print(f"{'ALL DISCRIMINATING' if ok else 'NEEDS WORK'} restore_ok={baseline_ok}")
    return 0 if ok else 1


if __name__ == "__main__":
    sys.exit(main())
