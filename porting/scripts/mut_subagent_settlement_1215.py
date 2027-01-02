r"""§1215 N037 跨进程子代理共享结算面收敛（settleRunResult＋subprocessRunHandle 对应物）加速版定向变异。

按 §1188 固化纪律：增量编译 + 受影响判据类过滤
（Dsh.AgentLoop.Tests.SubagentRunSettlementTests），
仅 RESTORE 跑目标测试 exe 全量作为无隐藏 collateral 兜底。

变异设计（8 路，每路唯一锚点，锚在 src/Dsh.AgentLoop/SubagentRunSettlement.cs）：
- M1215-A：成功后的「取消已本地结算 ⇒ aborted」分支被拆掉，provider 终局压过取消（T3334 应红）。
- M1215-B：失败路径的「取消仍赢」守卫被改成重新抛出，结算面可以 reject（T3337 应红）。
- M1215-C：宿主诊断槽的容纳被拆掉，槽内抛出走漏成 run 拒绝（T3336 应红）。
- M1215-D：失败诊断的字节上限被拆掉，超长诊断直排（T3335 应红）。
- M1215-E：结算 finally 的 abort 监听移除被拆掉（T3338 应红）。
- M1215-F：dispose 顺序被换（先 requestCancel 再移除监听），顺序契约破（T3339 应红）。
- M1215-G：dispose 不再结算本地取消，仍在飞结算不再折叠为 aborted（T3339 应红；
  真链路 collateral：Acp T3058／Codex T3085／ClaudeCode T3106 会红，属全量面）。
- M1215-H：成功路径的同一诊断字节上限被拆掉（T3333 应红）。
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
PROJECT = REPO / "test/Dsh.AgentLoop.Tests/Dsh.AgentLoop.Tests.csproj"
EXE = REPO / "test/Dsh.AgentLoop.Tests/bin/Debug/net11.0/Dsh.AgentLoop.Tests.exe"
WINDOW = REPO / "src/Dsh.AgentLoop/SubagentRunSettlement.cs"

CLASSES = [
    "Dsh.AgentLoop.Tests.SubagentRunSettlementTests",
]

MUTATIONS = [
    (
        "M1215-A", WINDOW,
        """            return cancelled()
                ? new SubagentResult(collectOutput(), SubagentStopReason.Aborted)
                : SubagentDiagnostics.Normalize(result);""",
        """            return SubagentDiagnostics.Normalize(result);""",
        {"T3334CancelledAfterAttemptSettlesAbortedWithCollectedOutput"},
    ),
    (
        "M1215-B", WINDOW,
        """            // 覆盖取消到达时已排队的拒绝：本地取消拥有结算权。
            if (cancelled())
            {""",
        """            // 覆盖取消到达时已排队的拒绝：本地取消拥有结算权。
            if (error is OperationCanceledException)
            {""",
        {"T3337FailureAfterCancellationSettlesAbortedWithoutTouchingTheSink"},
    ),
    (
        "M1215-C", WINDOW,
        """            try
            {
                onError?.Invoke(error, SubagentStopReason.Error);
            }
            catch
            {
                // 宿主诊断槽不能替代子代理失败。
            }""",
        """            onError?.Invoke(error, SubagentStopReason.Error);""",
        {"T3336SinkThrowCannotRejectTheRunResult"},
    ),
    (
        "M1215-D", WINDOW,
        "                collected is null ? null : SubagentDiagnostics.Limit(collected));",
        "                collected);",
        {"T3335FailureFlattensToErrorThroughContainedSinkWithLimitedDiagnostic"},
    ),
    (
        "M1215-E", WINDOW,
        """        finally
        {
            removeAbortListener();
        }""",
        """        finally
        {
            _ = removeAbortListener;
        }""",
        {"T3338SettlementRemovesTheAbortListenerOnEveryPath"},
    ),
    (
        "M1215-F", WINDOW,
        """            removeAbortListener();
            requestCancel();""",
        """            requestCancel();
            removeAbortListener();""",
        {"T3339RunHandleDisposeRemovesListenerThenCancelsThenTearsDownExactlyOnce"},
    ),
    (
        "M1215-G", WINDOW,
        """            removeAbortListener();
            requestCancel();""",
        """            removeAbortListener();""",
        {"T3339RunHandleDisposeRemovesListenerThenCancelsThenTearsDownExactlyOnce"},
    ),
    (
        "M1215-H", WINDOW,
        "                : SubagentDiagnostics.Normalize(result);",
        "                : result;",
        {"T3333SuccessfulAttemptAppliesTheSameDiagnosticLimitWhenCancellationHasNotSettled"},
    ),
]

FAIL_RE = re.compile(r"^\s+(Dsh\.AgentLoop\.Tests\.[A-Za-z0-9_.]+)(?:\(.*\))? \[FAIL\]", re.M)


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
                run_code, output, run_s, total = run_one(fast=True, log_name=f"mut1215_{label}_scope")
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
    restore_run_code, output, restore_run_s, baseline_total = run_one(fast=False, log_name="mut1215_RESTORE_full")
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
