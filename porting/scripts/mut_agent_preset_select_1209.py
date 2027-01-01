r"""§1209 N037 agentPresets select/recompose 加速版定向变异。

按 §1188 固化纪律：增量编译 + 受影响判据类过滤
（Dsh.AgentLoop.Tests.AgentPresetSelectTests），
仅 RESTORE 跑目标测试 exe 全量（1055）作为无隐藏 collateral 兜底。

变异设计（8 路，每路唯一锚点）：
- M1209-A：turnBoundary 已开始判定恒假，锁检查失效（T3306 应红）。
- M1209-B：no-op 判据里的引用相等换成永假条件，重复选择不再空操作（T3308 应红）。
- M1209-C：guard 不再吞掉前驱失败，后继选择被失败前驱顶掉（T3307 应红）。
- M1209-D：recompose 不再广播 tools/change（T3310 应红）。
- M1209-E：tools 观察者失败改为原样外抛，耐久选择被通知失败顶掉（T3311 应红）。
- M1209-F：agent-preset/selected 载荷键名写错，投影折叠抛错（T3306–T3311 应红）。
- M1209-G：锁检查读错投影键，turnBoundary 永远读不到（T3306 应红）。
- M1209-H：unregister 不再撤销活组合，被替换的重复选择被误判为空操作（T3310 应红）。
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
COMPOSITION = REPO / "src/Dsh.AgentLoop/AgentPresetComposition.cs"

CLASSES = [
    "Dsh.AgentLoop.Tests.AgentPresetSelectTests",
]

HAS_STARTED_ANCHOR = (
    "    private static bool HasStarted(JsonObject state)\n"
    "    {\n"
    "        if (state.TryGetPropertyValue(TurnBoundaryProjectionUnit.OpenTurnStartSeq, out var open) && open is not null)\n"
    "        {\n"
    "            return true;\n"
    "        }\n"
    "\n"
    "        return ReadSeq(state, TurnBoundaryProjectionUnit.LastTurn) is { } lastTurn && lastTurn > 0;\n"
    "    }"
)
HAS_STARTED_REPLACEMENT = (
    "    private static bool HasStarted(JsonObject state)\n"
    "    {\n"
    "        _ = state;\n"
    "        return false;\n"
    "    }"
)

MUTATIONS = [
    (
        "M1209-A", COMPOSITION,
        HAS_STARTED_ANCHOR,
        HAS_STARTED_REPLACEMENT,
        {"T3306LogsSelectionAndRejectsPresetChangesAfterTheFirstTurn"},
    ),
    (
        "M1209-B", COMPOSITION,
        "                && ReferenceEquals(bound, current)",
        "                && bound is null",
        {"T3308KeepsASessionAlreadyRunningTheCurrentRevisionWithoutLogging"},
    ),
    (
        "M1209-C", COMPOSITION,
        "            // 串行栅栏：前驱的失败已经交还给它的调用方。\n"
        "        }\n"
        "    }",
        "            throw;\n"
        "        }\n"
        "    }",
        {"T3307SerializesCompetingSelectionsAndRecoversAfterAFailedSelection"},
    ),
    (
        "M1209-D", COMPOSITION,
        "            _host.Emit(ToolEvents.Change);",
        "            _ = _host;",
        {"T3310RecomposesAndLogsARepeatedSelectionOnceTheDefinitionWasReplaced"},
    ),
    (
        "M1209-E", COMPOSITION,
        "        catch (Exception failure)\n"
        "        {\n"
        "            // 上游 recompose 的 tools 观察者失败只记警告：耐久选择不能因为一次通知失败而丢。\n"
        "            _host.Logger.Log(LogLevel.Warning, $\"Preset tools observer: {failure.Message}\");\n"
        "        }",
        "        catch\n"
        "        {\n"
        "            throw;\n"
        "        }",
        {"T3311DoesNotLoseTheDurableSelectionWhenAToolsObserverRejectsNotification"},
    ),
    (
        "M1209-F", COMPOSITION,
        "                [AgentPresetProjectionUnit.ProjectionKey] = agentPreset,",
        "                [\"preset\"] = agentPreset,",
        {"T3306LogsSelectionAndRejectsPresetChangesAfterTheFirstTurn",
         "T3307SerializesCompetingSelectionsAndRecoversAfterAFailedSelection",
         "T3308KeepsASessionAlreadyRunningTheCurrentRevisionWithoutLogging",
         "T3309LogsTheDefaultPresetAComposingSessionRunsWithoutARecordedPreset",
         "T3310RecomposesAndLogsARepeatedSelectionOnceTheDefinitionWasReplaced",
         "T3311DoesNotLoseTheDurableSelectionWhenAToolsObserverRejectsNotification"},
    ),
    (
        "M1209-G", COMPOSITION,
        "        if (projections.TryGetState(agent.Session, TurnBoundaryProjectionUnit.ProjectionKey, out var boundary)",
        "        if (projections.TryGetState(agent.Session, AgentPresetProjectionUnit.ProjectionKey, out var boundary)",
        {"T3306LogsSelectionAndRejectsPresetChangesAfterTheFirstTurn"},
    ),
    (
        "M1209-H", COMPOSITION,
        "                    collectable = _generations.Remove(name, out var generation)\n"
        "                        ? generation.RetireAndCollectIfIdle()\n"
        "                        : null;",
        "                    collectable = null;",
        {"T3310RecomposesAndLogsARepeatedSelectionOnceTheDefinitionWasReplaced"},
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
                run_code, output, run_s, total = run_one(fast=True, log_name=f"mut1209_{label}_scope")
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
    restore_run_code, output, restore_run_s, baseline_total = run_one(fast=False, log_name="mut1209_RESTORE_full")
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
