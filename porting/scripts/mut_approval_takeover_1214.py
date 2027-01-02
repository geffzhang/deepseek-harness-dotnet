r"""§1214 N037 桌面 Avalonia UI 审批接管卡片（消费 Pending/Answer 接缝）加速版定向变异。

按 §1188 固化纪律：增量编译 + 受影响判据类过滤
（Dsh.Desktop.Tests.MainWindowApprovalTakeoverTests），
仅 RESTORE 跑目标测试 exe 全量（58）作为无隐藏 collateral 兜底。

变异设计（8 路，每路唯一锚点，锚在 src/Dsh.Desktop/MainWindow.axaml.cs）：
- M1214-A：票据查找被拆掉，接管永远不亮（T3328–T3332 应红：五条判据都断言卡片可见或答题）。
- M1214-G：Enter 键答题映射成拒绝（T3331 应红）。
- M1214-B：escalation 文案不再逐字（T3329 应红）。
- M1214-C：理由文案被换掉，正文不再逐字（T3328 应红）。
- M1214-D：允许按钮映射成拒绝，答案通道失效（T3330 应红）。
- M1214-E：已应答态失效，按钮答完仍可点（T3330 应红）。
- M1214-F：结论卡不再收卡片，输入区不复原（T3330 应红）。
- M1214-H：待决不藏输入区，未答审批与可乱发的输入框同屏（T3328 应红）。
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
PROJECT = REPO / "test/Dsh.Desktop.Tests/Dsh.Desktop.Tests.csproj"
EXE = REPO / "test/Dsh.Desktop.Tests/bin/Debug/net11.0/Dsh.Desktop.Tests.exe"
WINDOW = REPO / "src/Dsh.Desktop/MainWindow.axaml.cs"

CLASSES = [
    "Dsh.Desktop.Tests.MainWindowApprovalTakeoverTests",
]

MUTATIONS = [
    (
        "M1214-A", WINDOW,
        "        var ticket = _answers?.Pending.FirstOrDefault(item => item.ToolName == pending.ToolName);",
        "        DesktopApprovalAnswerer.PendingApproval? ticket = null;",
        {"T3328ThePendingApprovalTakesOverTheComposerWithReasonAndBothActions",
         "T3329TheEscalationHeadlineTakesOverWhenTheReasonIsMissing",
         "T3330AllowingOnceAnswersTheTicketAndTheResolvedCardReinstatesTheComposer",
         "T3331TheRejectButtonAndTheApprovalShortcutsAnswerThroughTheSeam",
         "T3332ApprovalEventsLeaveTheComposerAloneWithoutALiveTicket"},
    ),
    (
        "M1214-B", WINDOW,
        '            ? $"工具 {pending.ToolName} 请求越权执行"',
        '            ? $"工具 {pending.ToolName} 请求越权"',
        {"T3329TheEscalationHeadlineTakesOverWhenTheReasonIsMissing"},
    ),
    (
        "M1214-C", WINDOW,
        "            : pending.Reason;",
        '            : "waiting for approval";',
        {"T3328ThePendingApprovalTakesOverTheComposerWithReasonAndBothActions"},
    ),
    (
        "M1214-D", WINDOW,
        "    private void OnApprovalAllow(object? sender, RoutedEventArgs args) => AnswerApprovalTicket(true);",
        "    private void OnApprovalAllow(object? sender, RoutedEventArgs args) => AnswerApprovalTicket(false);",
        {"T3330AllowingOnceAnswersTheTicketAndTheResolvedCardReinstatesTheComposer"},
    ),
    (
        "M1214-E", WINDOW,
        "        ApprovalAllowButton.IsEnabled = false;",
        "        ApprovalAllowButton.IsEnabled = true;",
        {"T3330AllowingOnceAnswersTheTicketAndTheResolvedCardReinstatesTheComposer"},
    ),
    (
        "M1214-F", WINDOW,
        """            case DesktopTurnEvent.ApprovalResolved:
                HideApprovalTakeover();
                break;""",
        """            case DesktopTurnEvent.ApprovalResolved:
                break;""",
        {"T3330AllowingOnceAnswersTheTicketAndTheResolvedCardReinstatesTheComposer"},
    ),
    (
        "M1214-G", WINDOW,
        "        AnswerApprovalTicket(args.Key == Key.Enter);",
        "        AnswerApprovalTicket(false);",
        {"T3331TheRejectButtonAndTheApprovalShortcutsAnswerThroughTheSeam"},
    ),
    (
        "M1214-H", WINDOW,
        "        Input.IsVisible = false;",
        "        Input.IsVisible = true;",
        {"T3328ThePendingApprovalTakesOverTheComposerWithReasonAndBothActions"},
    ),
]

FAIL_RE = re.compile(r"^\s+(Dsh\.Desktop\.Tests\.[A-Za-z0-9_.]+)(?:\(.*\))? \[FAIL\]", re.M)


def build() -> tuple[int, str, float]:
    started = time.monotonic()
    cmd = ["dotnet", "build", str(PROJECT), "--nologo", "--no-restore",
           "-nodeReuse:false", "-p:UseSharedCompilation=false"]
    proc = subprocess.run(cmd, cwd=str(REPO), capture_output=True, text=True,
                          encoding="utf-8", errors="replace", timeout=600)
    return proc.returncode, proc.stdout + proc.stderr, time.monotonic() - started


def run_one(fast: bool, log_name: str) -> tuple[int, str, float, int | None]:
    cmd = [str(EXE)]
    if fast:
        for name in CLASSES:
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
    originals = {path: read(path) for _, path, _, _, _ in MUTATIONS}
    for label, path, anchor, replacement, _ in MUTATIONS:
        hits = originals[path][0].count(anchor)
        if hits != 1 or anchor == replacement:
            print(f"ANCHOR {label}: hits={hits} noop={anchor == replacement}")
            return 2

    only = {arg for arg in sys.argv[1:] if arg.startswith("M")}
    rows = []
    started = time.monotonic()
    try:
        for label, path, anchor, replacement, expected in MUTATIONS:
            if only and label not in only:
                continue
            original, newline = originals[path]
            write(path, original.replace(anchor, replacement, 1), newline)
            try:
                code, build_out, build_s = build()
                if code != 0:
                    rows.append((label, expected, None, "BUILD-FAIL", build_s, 0.0))
                    print(f"{label} BUILD-FAIL\n{build_out[-1000:]}")
                    continue
                run_code, output, run_s, total = run_one(fast=True, log_name=f"mut1214_{label}_scope")
                actual = reds(output)
                verdict = "RED" if actual else "GREEN"
                rows.append((label, expected, actual, verdict, build_s, run_s))
                print(f"{label} build={build_s:.1f}s run={run_s:.1f}s total={total} "
                      f"actual={sorted(actual)} expected={sorted(expected)}", flush=True)
            finally:
                write(path, original, newline)
    finally:
        for path, (original, newline) in originals.items():
            write(path, original, newline)

    restore_code, restore_out, restore_build_s = build()
    restore_run_code, output, restore_run_s, baseline_total = run_one(fast=False, log_name="mut1214_RESTORE_full")
    baseline_reds = reds(output)
    restore_ok = restore_code == 0 and restore_run_code == 0 and not baseline_reds
    print(f"RESTORE build={restore_code} run={restore_run_code} baseline_ok={restore_ok} "
          f"build_s={restore_build_s:.1f}s run_s={restore_run_s:.1f}s "
          f"total={baseline_total} reds={sorted(baseline_reds)}", flush=True)
    if not restore_ok:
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
