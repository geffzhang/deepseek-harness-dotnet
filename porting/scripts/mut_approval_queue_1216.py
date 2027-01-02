r"""§1216 N037 多张待决排队与工具 detail slot（§1214 留边界）加速版定向变异。

按 §1188 固化纪律：增量编译 + 受影响判据类过滤
（Dsh.Desktop.Tests.MainWindowApprovalTakeoverTests 与
Dsh.Desktop.Host.Tests.DesktopApprovalAnswererTests），
仅 RESTORE 跑两个目标测试 exe 全量作为无隐藏 collateral 兜底。

变异设计（8 路，每路唯一锚点）：
- M1216-A：视图胜者由登记序最后一支改成第一支（上游 slot 选择器同优先级后到者胜被拆），
  T3340/T3341/T3342 应红。
- M1216-B：非胜者结算的早退守卫被拆，非胜者结算也会重亮胜者并复位应答态（T3341 应红）。
- M1216-C：在册票据校验被拆（只看接缝在不在场），历史待决也会摆出答不了的卡（T3332 应红）。
- M1216-D：detail slot 取明细时忽略关联键（拿空串去查），工具自有明细渲染不出来（T3342 应红）。
- M1216-E：明细区无条件可见（不看 detail 是否为 null），无关联/无接缝也显示（T3328/T3342 应红）。
- M1216-F：胜者结算后不走「亮下一张」而直接收卡，多张待决队列提前清空（T3340 应红）。
- M1216-G：应答者登记待决票据时丢掉关联调用捕获（CallId 恒 null）（T3344 应红）。
- M1216-H：待决卡片事件丢掉票据身份（Id 退化为空串，等同桥接行），(T3344 应红）。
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
WINDOW = REPO / "src/Dsh.Desktop/MainWindow.axaml.cs"
ANSWERER = REPO / "src/Dsh.Desktop.Host/DesktopApprovalAnswerer.cs"

SUITES = {
    "view": (
        REPO / "test/Dsh.Desktop.Tests/Dsh.Desktop.Tests.csproj",
        REPO / "test/Dsh.Desktop.Tests/bin/Debug/net11.0/Dsh.Desktop.Tests.exe",
        ["Dsh.Desktop.Tests.MainWindowApprovalTakeoverTests"],
    ),
    "host": (
        REPO / "test/Dsh.Desktop.Host.Tests/Dsh.Desktop.Host.Tests.csproj",
        REPO / "test/Dsh.Desktop.Host.Tests/bin/Debug/net11.0/Dsh.Desktop.Host.Tests.exe",
        ["Dsh.Desktop.Host.Tests.DesktopApprovalAnswererTests"],
    ),
}

MUTATIONS = [
    (
        "M1216-A", "view", WINDOW,
        "        var (id, toolName, reason, callId) = _liveTickets[^1];",
        "        var (id, toolName, reason, callId) = _liveTickets[0];",
        {
            "T3340TwoPendingTicketsShowTheLatestAndAdvanceWhenTheWinnerResolves",
            "T3341ResolvingANonWinnerLeavesTheWinnerAndItsAnsweredStateUntouched",
            "T3342ToolOwnedDetailRendersFromTheSeamAndHidesWithoutCorrelation",
        },
    ),
    (
        "M1216-B", "view", WINDOW,
        """        var wasWinner = resolved.Id == _pendingApprovalTicket;
        _ = _liveTickets.RemoveAll(item => item.Id == resolved.Id);
        if (!wasWinner) return;""",
        """        _ = _liveTickets.RemoveAll(item => item.Id == resolved.Id);""",
        {"T3341ResolvingANonWinnerLeavesTheWinnerAndItsAnsweredStateUntouched"},
    ),
    (
        "M1216-C", "view", WINDOW,
        "        if (_answers?.Pending.Any(item => item.Id == pending.Id) is not true) return;",
        "        if (_answers is null) return;",
        {"T3332ApprovalEventsLeaveTheComposerAloneWithoutALiveTicket"},
    ),
    (
        "M1216-D", "view", WINDOW,
        "        var detail = callId is not null ? _details?.DetailFor(callId) : null;",
        "        var detail = callId is not null ? _details?.DetailFor(string.Empty) : null;",
        {"T3342ToolOwnedDetailRendersFromTheSeamAndHidesWithoutCorrelation"},
    ),
    (
        "M1216-E", "view", WINDOW,
        "        ApprovalDetail.IsVisible = detail is not null;",
        "        ApprovalDetail.IsVisible = true;",
        {
            "T3328ThePendingApprovalTakesOverTheComposerWithReasonAndBothActions",
            "T3342ToolOwnedDetailRendersFromTheSeamAndHidesWithoutCorrelation",
        },
    ),
    (
        "M1216-F", "view", WINDOW,
        """        if (_liveTickets.Count > 0)
        {
            ShowApprovalTakeover();
        }
        else
        {
            HideApprovalTakeover();
        }""",
        """        HideApprovalTakeover();""",
        {"T3340TwoPendingTicketsShowTheLatestAndAdvanceWhenTheWinnerResolves"},
    ),
    (
        "M1216-G", "host", ANSWERER,
        "                _pending[id] = (request.ToolName, request.Reason, CallIdText(request.CallId), settled);",
        "                _pending[id] = (request.ToolName, request.Reason, null, settled);",
        {"T3344TwoLiveTicketsKeepTheirOrderAndCarryCorrelationIntoTheCards"},
    ),
    (
        "M1216-H", "host", ANSWERER,
        """            _feed.Emit(new DesktopTurnEvent.ApprovalPending(
                id, request.ToolName, request.Reason ?? "", CallIdText(request.CallId)));""",
        """            _feed.Emit(new DesktopTurnEvent.ApprovalPending(
                "", request.ToolName, request.Reason ?? "", CallIdText(request.CallId)));""",
        {"T3344TwoLiveTicketsKeepTheirOrderAndCarryCorrelationIntoTheCards"},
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
                run_code, output, run_s, total = run_one(suite, fast=True, log_name=f"mut1216_{label}_scope")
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
    for suite in ("view", "host"):
        restore_code, restore_out, restore_build_s = build(suite)
        restore_run_code, output, restore_run_s, baseline_total = run_one(
            suite, fast=False, log_name=f"mut1216_RESTORE_{suite}_full")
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
