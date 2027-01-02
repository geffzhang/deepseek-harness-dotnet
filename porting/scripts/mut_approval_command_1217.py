r"""§1217 N037 聊天侧审批明细（ApprovalCommand 对应物）加速版定向变异。

按 §1188 固化纪律：增量编译 + 受影响判据类过滤
（host＝DesktopApprovalCommandTests／DesktopProjectsTests／DesktopTurnRunnerTests，
view＝MainWindowApprovalTakeoverTests），
仅 RESTORE 跑两个目标测试 exe 全量作为无隐藏 collateral 兜底。

变异设计（8 路，每路唯一锚点）：
- M1217-A：CommandOf 不再要求 command 是字符串（任意 JSON 值 ToString），非字符串也被当命令（T3345 应红）。
- M1217-B：ToolResult 不再撤下运行中调用（已结算仍给明细）（T3347/T3349/T3350 应红）。
- M1217-C：ToolCall 关联匹配的 when 被拆，任意调用都能覆盖当前明细（T3346 应红）。
- M1217-D：工具调用事件的 CallId 被丢（live 分支），chat 快照对不回调用（T3349/T3350 应红）。
- M1217-E：DesktopSession.DetailFor 不扫会话聊天快照恒 null（T3350 应红）。
- M1217-F：DesktopProjects.Details 不给当前会话（T3348 应红）。
- M1217-G：MainWindow 忽略显式注入的明细接缝（BindSession 覆盖成当前会话），T3342 明细不显示。
- M1217-H：DetailFor 缺席身份守卫取反，一切非空 callId 都返回 null（T3346/T3347/T3349/T3350 应红）。
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
import time
from pathlib import Path

REPO = Path("E:/GitHub/deepseek-harness-dotnet")
LOGDIR = Path(os.environ.get("TEMP", "C:/Windows/Temp"))
COMMAND = REPO / "src/Dsh.Desktop.Host/DesktopApprovalCommand.cs"
RUNNER = REPO / "src/Dsh.Desktop.Host/DesktopTurnRunner.cs"
SESSION = REPO / "src/Dsh.Desktop.Host/DesktopSession.cs"
PROJECTS = REPO / "src/Dsh.Desktop.Host/DesktopProjects.cs"
WINDOW = REPO / "src/Dsh.Desktop/MainWindow.axaml.cs"

SUITES = {
    "host": (
        REPO / "test/Dsh.Desktop.Host.Tests/Dsh.Desktop.Host.Tests.csproj",
        REPO / "test/Dsh.Desktop.Host.Tests/bin/Debug/net11.0/Dsh.Desktop.Host.Tests.exe",
        [
            "Dsh.Desktop.Host.Tests.DesktopApprovalCommandTests",
            "Dsh.Desktop.Host.Tests.DesktopProjectsTests",
            "Dsh.Desktop.Host.Tests.DesktopTurnRunnerTests",
        ],
    ),
    "view": (
        REPO / "test/Dsh.Desktop.Tests/Dsh.Desktop.Tests.csproj",
        REPO / "test/Dsh.Desktop.Tests/bin/Debug/net11.0/Dsh.Desktop.Tests.exe",
        ["Dsh.Desktop.Tests.MainWindowApprovalTakeoverTests"],
    ),
}

MUTATIONS = [
    (
        "M1217-A", "host", COMMAND,
        """            return parsed is JsonObject args
                && args.TryGetPropertyValue("command", out var node)
                && node is JsonValue value
                && value.TryGetValue<string>(out var command)
                    ? command
                    : null;""",
        """            return parsed is JsonObject args
                && args.TryGetPropertyValue("command", out var node)
                && node is not null
                    ? node.ToString()
                    : null;""",
        {"T3345CommandOfAcceptsOnlyAStringCommandFromValidJson"},
    ),
    (
        "M1217-B", "host", COMMAND,
        """                case DesktopTurnEvent.ToolResult result
                    when string.Equals(result.CallId, callId, StringComparison.Ordinal):
                    running = false;
                    argsRaw = null;
                    break;""",
        """                case DesktopTurnEvent.ToolResult:
                    break;""",
        {
            "T3347SettledOrUncorrelatedCallsYieldNoDetail",
            "T3349RealTurnCarriesToolCallIdsAndSettlesTheRunningCommandDetail",
            "T3350DesktopSessionDetailFollowsTheLiveChatSnapshot",
        },
    ),
    (
        "M1217-C", "host", COMMAND,
        """                case DesktopTurnEvent.ToolCall call
                    when string.Equals(call.CallId, callId, StringComparison.Ordinal):
                    running = true;""",
        """                case DesktopTurnEvent.ToolCall call:
                    running = true;""",
        {"T3346DetailForResolvesTheCommandOfTheRunningCorrelatedCall"},
    ),
    (
        "M1217-D", "host", RUNNER,
        """                case ToolCallEvent call:
                    _callsById[call.CallId.Value] = (call.Name, call.Arguments);
                    Append(new DesktopTurnEvent.ToolCall(call.Name, call.Arguments, CallIdText(call.CallId)));
                    break;
                case ToolResultEvent result:
                    var callRecord = CallOf(result);
                    Append(new DesktopTurnEvent.ToolResult(
                        callRecord.Name, CardOf(result, callRecord, agent), CallIdText(result.Message.ToolCallId)));""",
        """                case ToolCallEvent call:
                    _callsById[call.CallId.Value] = (call.Name, call.Arguments);
                    Append(new DesktopTurnEvent.ToolCall(call.Name, call.Arguments));
                    break;
                case ToolResultEvent result:
                    var callRecord = CallOf(result);
                    Append(new DesktopTurnEvent.ToolResult(
                        callRecord.Name, CardOf(result, callRecord, agent), CallIdText(result.Message.ToolCallId)));""",
        {
            "T3349RealTurnCarriesToolCallIdsAndSettlesTheRunningCommandDetail",
            "T3350DesktopSessionDetailFollowsTheLiveChatSnapshot",
        },
    ),
    (
        "M1217-E", "host", SESSION,
        """    public string? DetailFor(string callId) =>
        DesktopApprovalCommand.DetailFor(Events(), callId);""",
        """    public string? DetailFor(string callId) => null;""",
        {"T3350DesktopSessionDetailFollowsTheLiveChatSnapshot"},
    ),
    (
        "M1217-F", "host", PROJECTS,
        "                return _projects[_currentId].Workspace.Current;",
        "                return null;",
        {"T3348ApprovalDetailsFollowTheCurrentProjectAndSession"},
    ),
    (
        "M1217-G", "view", WINDOW,
        "        _detailsOverride = details;",
        "        _detailsOverride = null;",
        {"T3342ToolOwnedDetailRendersFromTheSeamAndHidesWithoutCorrelation"},
    ),
    (
        "M1217-H", "host", COMMAND,
        "        if (string.IsNullOrEmpty(callId))",
        "        if (!string.IsNullOrEmpty(callId))",
        {
            "T3346DetailForResolvesTheCommandOfTheRunningCorrelatedCall",
            "T3347SettledOrUncorrelatedCallsYieldNoDetail",
            "T3349RealTurnCarriesToolCallIdsAndSettlesTheRunningCommandDetail",
            "T3350DesktopSessionDetailFollowsTheLiveChatSnapshot",
        },
    ),
]

FAIL_RE = re.compile(r"^\s+([A-Za-z0-9_.]+) \[FAIL\]", re.M)


def build(suite: str) -> tuple[int, str, float]:
    project = SUITES[suite][0]
    started = time.monotonic()
    cmd = ["dotnet", "build", str(project), "--nologo", "--no-restore",
           "-nodeReuse:false", "-p:UseSharedCompilation=false"]
    proc = subprocess.run(cmd, cwd=str(REPO), capture_output=True, text=True,
                          encoding="utf-8", errors="replace", timeout=600)
    return proc.returncode, proc.stdout + proc.stderr, time.monotonic() - started


def run_one(suite: str, fast: bool, log_name: str) -> tuple[int, str, float, int | None]:
    exe, classes = SUITES[suite][1], SUITES[suite][2]
    cmd = [str(exe)]
    if fast:
        for name in classes:
            cmd += ["-class", name]
    started = time.monotonic()
    output = ""
    proc_code = -1
    for attempt in range(2):
        try:
            proc = subprocess.run(cmd, cwd=str(REPO), capture_output=True, text=True,
                                  encoding="utf-8", errors="replace", timeout=420)
            output = proc.stdout + proc.stderr
            proc_code = proc.returncode
            break
        except subprocess.TimeoutExpired:
            if attempt == 1:
                raise
            output = "TIMEOUT-RETRY"
    (LOGDIR / f"{log_name}.log").write_text(output, encoding="utf-8")
    match = re.search(r"Total:\s*(\d+),", output)
    return proc_code, output, time.monotonic() - started, (int(match.group(1)) if match else None)


def reds(output: str) -> set[str]:
    return {full.rsplit(".", 1)[-1] for full in FAIL_RE.findall(output)}


def read(path: Path) -> tuple[str, str]:
    with path.open("r", encoding="utf-8", newline="") as handle:
        raw = handle.read()
    newline = "\r\n" if "\r\n" in raw else "\n"
    return raw.replace("\r\n", "\n"), newline


def write(path: Path, text: str, newline: str) -> None:
    with path.open("w", encoding="utf-8", newline="") as handle:
        handle.write(text.replace("\r\n", "\n").replace("\n", newline))


def main() -> int:
    originals = {path: read(path) for _, _, path, _, _, _ in MUTATIONS}
    for label, _, path, anchor, replacement, _ in MUTATIONS:
        hits = originals[path][0].count(anchor)
        if hits != 1 or anchor == replacement:
            print(f"ANCHOR {label}: hits={hits} noop={anchor == replacement}")
            return 2

    only = {arg for arg in sys.argv[1:] if arg.startswith("M")}
    rows = []
    started = time.monotonic()
    try:
        for label, suite, path, anchor, replacement, expected in MUTATIONS:
            if only and label not in only:
                continue
            original, newline = originals[path]
            write(path, original.replace(anchor, replacement, 1), newline)
            try:
                code, build_out, build_s = build(suite)
                if code != 0:
                    rows.append((label, expected, None, "BUILD-FAIL", build_s, 0.0))
                    print(f"{label} BUILD-FAIL\n{build_out[-1000:]}")
                    continue
                run_code, output, run_s, total = run_one(suite, fast=True, log_name=f"mut1217_{label}_scope")
                actual = reds(output)
                verdict = "RED" if actual else "GREEN"
                rows.append((label, expected, actual, verdict, build_s, run_s))
                print(f"{label} suite={suite} build={build_s:.1f}s run={run_s:.1f}s total={total} "
                      f"actual={sorted(actual)} expected={sorted(expected)}", flush=True)
            finally:
                write(path, original, newline)
    finally:
        for path, (original, newline) in originals.items():
            write(path, original, newline)

    restore_ok = True
    for suite in ("host", "view"):
        restore_code, restore_out, restore_build_s = build(suite)
        restore_run_code, output, restore_run_s, baseline_total = run_one(
            suite, fast=False, log_name=f"mut1217_RESTORE_{suite}_full")
        baseline_reds = reds(output)
        suite_ok = restore_code == 0 and restore_run_code == 0 and not baseline_reds
        restore_ok &= suite_ok
        print(f"RESTORE {suite} build={restore_code} run={restore_run_code} baseline_ok={suite_ok} "
              f"build_s={restore_build_s:.1f}s run_s={restore_run_s:.1f}s "
              f"total={baseline_total} reds={sorted(baseline_reds)}", flush=True)
        if not suite_ok:
            print(restore_out[-800:])
            print(output[-800:])

    ok = restore_ok
    for label, expected, actual, verdict, build_s, run_s in rows:
        if verdict == "BUILD-FAIL":
            ok = False
            print(f"{label}: BUILD-FAIL")
            continue
        missed = expected - actual
        extra = actual - expected
        good = verdict == "RED" and not missed and not extra
        ok &= good
        print(f"{label} {verdict} missed={sorted(missed)} extra={sorted(extra)} "
              f"elapsed={build_s + run_s:.1f}s {'OK' if good else 'NOT-DISCRIMINATING'}")
    print(f"TOTAL elapsed={time.monotonic() - started:.1f}s")
    print(f"{'ALL DISCRIMINATING' if ok else 'NEEDS WORK'} restore_ok={restore_ok}")
    return 0 if ok else 1


if __name__ == "__main__":
    raise SystemExit(main())
