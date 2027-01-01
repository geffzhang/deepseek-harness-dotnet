r"""§1213 N037 桌面 UI 审批应答链（DesktopApprovalAnswerer）加速版定向变异。

按 §1188 固化纪律：增量编译 + 受影响判据类过滤
（Dsh.Desktop.Host.Tests.DesktopApprovalAnswererTests），
仅 RESTORE 跑目标测试 exe 全量（223）作为无隐藏 collateral 兜底。

变异设计（8 路，每路唯一锚点，锚在 src/Dsh.Desktop.Host/DesktopApprovalAnswerer.cs）：
- M1213-A：提问不再登记票据，Pending 永远空（T3325–T3327 应红：三条判据都断言票据在册）。
- M1213-B：待决卡片的工具名换成写死的错值（T3325 应红）。
- M1213-C：批准应答映射成 Rejected，答案通道失效（T3325 应红）。
- M1213-D：结论卡片一律发 Unavailable，三支出口的卡片都失真（T3325–T3327 应红）。
- M1213-E：取消信号不再撤票据，晚到的答案仍可结算（T3327 应红）。
- M1213-F：Pending 快照永远返回空表，视图对不回卡片（T3325–T3327 应红）。
- M1213-G：拒绝应答映射成 Cancelled，拒绝通道失效（T3326 应红）。
- M1213-H：已结算/未知票据的重复应答返回 true，"答案只能给一次"失效（T3326/T3327 应红）。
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
PROJECT = REPO / "test/Dsh.Desktop.Host.Tests/Dsh.Desktop.Host.Tests.csproj"
EXE = REPO / "test/Dsh.Desktop.Host.Tests/bin/Debug/net11.0/Dsh.Desktop.Host.Tests.exe"
ANSWERER = REPO / "src/Dsh.Desktop.Host/DesktopApprovalAnswerer.cs"

CLASSES = [
    "Dsh.Desktop.Host.Tests.DesktopApprovalAnswererTests",
]

ALL_THREE = {"T3325AnswerTurnsAPendingApprovalIntoAllowedOnce",
             "T3326RejectedAnswerSettlesOnceAndUnknownTicketsFallThrough",
             "T3327CancellingTheRequestRetiresTheTicketAsCancelled"}

MUTATIONS = [
    (
        "M1213-A", ANSWERER,
        "                _pending[id] = (request.ToolName, settled);",
        "                _ = request.ToolName;",
        ALL_THREE,
    ),
    (
        "M1213-B", ANSWERER,
        "            _feed.Emit(new DesktopTurnEvent.ApprovalPending(request.ToolName, request.Reason ?? \"\"));",
        "            _feed.Emit(new DesktopTurnEvent.ApprovalPending(\"mismatched-tool\", request.Reason ?? \"\"));",
        {"T3325AnswerTurnsAPendingApprovalIntoAllowedOnce"},
    ),
    (
        "M1213-C", ANSWERER,
        "        return Retire(id, approved ? ApprovalOutcome.AllowedOnce : ApprovalOutcome.Rejected);",
        "        return Retire(id, ApprovalOutcome.Rejected);",
        {"T3325AnswerTurnsAPendingApprovalIntoAllowedOnce"},
    ),
    (
        "M1213-D", ANSWERER,
        "        _feed.Emit(new DesktopTurnEvent.ApprovalResolved(toolName, outcome));",
        "        _feed.Emit(new DesktopTurnEvent.ApprovalResolved(toolName, ApprovalOutcome.Unavailable));",
        ALL_THREE,
    ),
    (
        "M1213-E", ANSWERER,
        "                _ = signal.Token.Register(() => Retire(id, ApprovalOutcome.Cancelled));",
        "                _ = signal.Token.Register(() => { });",
        {"T3327CancellingTheRequestRetiresTheTicketAsCancelled"},
    ),
    (
        "M1213-F", ANSWERER,
        "                return [.. _pending.Select(pair => new PendingApproval(pair.Key, pair.Value.ToolName, null))];",
        "                return [];",
        ALL_THREE,
    ),
    (
        "M1213-G", ANSWERER,
        "        return Retire(id, approved ? ApprovalOutcome.AllowedOnce : ApprovalOutcome.Rejected);",
        "        return Retire(id, approved ? ApprovalOutcome.AllowedOnce : ApprovalOutcome.Cancelled);",
        {"T3326RejectedAnswerSettlesOnceAndUnknownTicketsFallThrough"},
    ),
    (
        "M1213-H", ANSWERER,
        "                return false;",
        "                return true;",
        {"T3326RejectedAnswerSettlesOnceAndUnknownTicketsFallThrough",
         "T3327CancellingTheRequestRetiresTheTicketAsCancelled"},
    ),
]

FAIL_RE = re.compile(r"^\s+(Dsh\.Desktop\.Host\.Tests\.[A-Za-z0-9_.]+)(?:\(.*\))? \[FAIL\]", re.M)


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
                run_code, output, run_s, total = run_one(fast=True, log_name=f"mut1213_{label}_scope")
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
    restore_run_code, output, restore_run_s, baseline_total = run_one(fast=False, log_name="mut1213_RESTORE_full")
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
