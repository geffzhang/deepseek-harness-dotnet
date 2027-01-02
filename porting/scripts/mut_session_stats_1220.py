r"""§1220 N037 sessionStats 投影单元（session-stats／projection 对应物）加速版定向变异。

按 §1188 固化纪律：增量编译 + 受影响判据类过滤
（Dsh.Session.Stats.Tests.SessionStatsProjectionTests），
仅 RESTORE 跑 Dsh.Session.Stats.Tests 全量作为无隐藏 collateral 兜底。

变异设计（16 路，每路唯一锚点）：
- M1220-A：attempt 覆盖已有首 token（去掉 open.FirstTokenTime 已设守卫）→ T3379 应红。
- M1220-B：attempt 的 turn/step 匹配守卫去掉（步外/错步尝试改首 token）→ T3380 应红。
- M1220-C：message 流首 token 回退去掉（只用 attempt 记下的）→ T3378/T3380/T3381/T3385 应红。
- M1220-D：解码墙钟起点错绑到 step 起点而非首 token → T3378 应红。
- M1220-E：解码 token 累计写死成 +1 → T3378 应红。
- M1220-F：首个 token 步数不递增 → T3378/T3379/T3380/T3381/T3385 应红。
- M1220-G：非法用量守卫漏掉负输出 token → T3385 应红。
- M1220-H：工具墙钟把 result - call 写成 call - result → T3383/T3384 应红。
- M1220-I：turn/end 不再清理未落结果的调用 → T3383 应红。
- M1220-J：步结束无条件计新回合（不按 lastTurn 去重）→ T3372/T3376 应红。
- M1220-K：LLM 墙钟负偏移不再夹 0 → T3386 应红。
- M1220-L：状态/视图 schema 的负整数守卫放宽到 -1 → T3389/T3390 应红。
- M1220-M：schema 的整数值检查去掉（小数被截断接收）→ T3389/T3390 应红。
- M1220-N：状态 schema 不再拒多余键（从精确键集退化成「数量够就放」）→ T3389 应红。
- M1220-O：init 的 lastTurn 从 null 变成 0 → T3387/T3388 应红。
- M1220-P：插件注册漏传 caller（卸载插件后键仍在）→ T3377 应红。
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
FOLD = REPO / "src/Dsh.Session.Stats/SessionStatsFold.cs"
SCHEMAS = REPO / "src/Dsh.Session.Stats/SessionStatsSchemas.cs"
UNIT = REPO / "src/Dsh.Session.Stats/SessionStatsProjectionUnit.cs"
PLUGIN = REPO / "src/Dsh.Session.Stats/SessionStatsPlugin.cs"
PROJECT = REPO / "test/Dsh.Session.Stats.Tests/Dsh.Session.Stats.Tests.csproj"
EXE = REPO / "test/Dsh.Session.Stats.Tests/bin/Debug/net11.0/Dsh.Session.Stats.Tests.exe"
CLASSES = [
    "Dsh.Session.Stats.Tests.SessionStatsProjectionTests",
]
BASELINE_TOTAL = 39

T3378 = "T3378AccruesModelFirstTokenAndDecodeTimeFromOneFullyRecordedStep"
T3379 = "T3379KeepsTheFirstAttemptTokenBoundaryAcrossAnInStepRetry"
T3380 = "T3380IgnoresEmptyDeltasNonTokenChunksAndChunksOutsideTheOpenStep"
T3381 = "T3381UsesNonEmptyToolCallNamesOrArgumentsAsTheFirstToken"
T3383 = "T3383PairsToolWallTimeByCallIdIgnoresOrphanResultsAndPrunesLeftoversAtTurnEnd"
T3384 = "T3384PairsOnlyOwnPendingCallsKeysSoPrototypeNameCallIdsStayUnmatched"
T3385 = "T3385SkipsDecodeForAnInvalidUsageReportAndIgnoresADuplicateAssembledMessage"
T3386 = "T3386AccruesNothingForUnrelatedEventsAndClampsNegativeClockSkewToZero"
T3387 = "T3387DeclaresItsSharedKeyVersionInitShapeAndEightFieldWireView"
T3388 = "T3388StateSchemaAcceptsCanonicalAndParsedStates"
T3389 = "T3389StateSchemaRejectsIncompleteExtraOrImpossibleRows"
T3390 = "T3390ViewSchemaRejectsMissingExtraOrImpossibleFields"
T3377 = "T3377HasNoSessionStatsKeyWithoutThePluginAndDropsItWhenThePluginUnloads"
T3372 = "T3372CountsDistinctTurnsAndClosedStepsAndNotifiesTheChangeFeedWithTheCausingSeq"
T3376 = "T3376FoldsStepsAlreadyInTheLogWhenThePluginMountsLate"

MUTATIONS = [
    (
        "M1220-A", FOLD,
        "                if (open.FirstTokenTime is not null || first is null)\n"
        "                {\n"
        "                    return state;\n"
        "                }",
        "                if (first is null)\n"
        "                {\n"
        "                    return state;\n"
        "                }",
        {T3379},
    ),
    (
        "M1220-B", FOLD,
        "                if (open is null || open.Turn != attempt.Turn || open.Step != attempt.Step)\n"
        "                {\n"
        "                    return state;\n"
        "                }",
        "                if (open is null)\n"
        "                {\n"
        "                    return state;\n"
        "                }",
        {T3380},
    ),
    (
        "M1220-C", FOLD,
        "                var firstToken = open.FirstTokenTime ?? AssistantStreams.FirstTokenTime(message.Stream);",
        "                var firstToken = open.FirstTokenTime;",
        {T3378, T3380, T3381, T3385},
    ),
    (
        "M1220-D", FOLD,
        "                            DecodeMs = totals.DecodeMs + Math.Max(0L, sessionEvent.Time - first),",
        "                            DecodeMs = totals.DecodeMs + Math.Max(0L, sessionEvent.Time - open.StartTime),",
        {T3378},
    ),
    (
        "M1220-E", FOLD,
        "                            DecodeTokens = totals.DecodeTokens + outputTokens,",
        "                            DecodeTokens = totals.DecodeTokens + 1,",
        {T3378},
    ),
    (
        "M1220-F", FOLD,
        "                        TtftSteps = totals.TtftSteps + 1,",
        "                        TtftSteps = totals.TtftSteps,",
        {T3378, T3379, T3380, T3381, T3385},
    ),
    (
        "M1220-G", FOLD,
        "        if (usage is null || usage.OutputTokens < 0)",
        "        if (usage is null)",
        {T3385},
    ),
    (
        "M1220-H", FOLD,
        "                        ToolMs = state.Totals.ToolMs + Math.Max(0L, sessionEvent.Time - dispatchedAt),",
        "                        ToolMs = state.Totals.ToolMs + Math.Max(0L, dispatchedAt - sessionEvent.Time),",
        {T3383, T3384},
    ),
    (
        "M1220-I", FOLD,
        "                return state.PendingCalls.Count == 0 ? state : state with { PendingCalls = [] };",
        "                return state;",
        {T3383},
    ),
    (
        "M1220-J", FOLD,
        "                        Turns = state.LastTurn == stepEnd.Turn ? state.Totals.Turns : state.Totals.Turns + 1,",
        "                        Turns = state.Totals.Turns + 1,",
        {T3372, T3376},
    ),
    (
        "M1220-K", FOLD,
        "                    LlmMs = state.Totals.LlmMs + Math.Max(0L, sessionEvent.Time - open.StartTime),",
        "                    LlmMs = state.Totals.LlmMs + (sessionEvent.Time - open.StartTime),",
        {T3386},
    ),
    (
        "M1220-L", SCHEMAS,
        "            if (integer < 0)\n"
        "            {\n"
        "                return false;\n"
        "            }",
        "            if (integer < -1)\n"
        "            {\n"
        "                return false;\n"
        "            }",
        {T3389, T3390},
    ),
    (
        "M1220-M", SCHEMAS,
        "            || Math.Floor(real) != real\n",
        "",
        {T3389, T3390},
    ),
    (
        "M1220-N", SCHEMAS,
        "        if (!HasExactKeys(state, SessionStatsJson.StateKeys))\n"
        "        {\n"
        '            return Invalid("sessionStats state must declare exactly the eleven declared keys");\n'
        "        }",
        "        if (state.Count < SessionStatsJson.StateKeys.Length)\n"
        "        {\n"
        '            return Invalid("sessionStats state must declare exactly the eleven declared keys");\n'
        "        }",
        {T3389},
    ),
    (
        "M1220-O", UNIT,
        "        SessionStatsStateCodec.ToJson(SessionStatsState.Empty);",
        "        SessionStatsStateCodec.ToJson(SessionStatsState.Empty with { LastTurn = 0 });",
        {T3387, T3388},
    ),
    (
        "M1220-P", PLUGIN,
        "            _ = projections.Register(SessionStatsProjectionUnit.Instance, ctx);",
        "            _ = projections.Register(SessionStatsProjectionUnit.Instance);",
        {T3377},
    ),
]

FAIL_RE = re.compile(r"^\s+([A-Za-z0-9_.]+?)(?:\(.*\))? \[FAIL\]", re.M)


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
                run_code, output, run_s, total = run_one(fast=True, log_name=f"mut1220_{label}_scope")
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
    restore_run_code, output, restore_run_s, baseline_total = run_one(
        fast=False, log_name="mut1220_RESTORE_full")
    baseline_reds = reds(output)
    restore_ok = (
        restore_code == 0
        and restore_run_code == 0
        and not baseline_reds
        and baseline_total == BASELINE_TOTAL
    )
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
