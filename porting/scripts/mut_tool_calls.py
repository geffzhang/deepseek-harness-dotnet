r"""§232（`tool-calls.ts` 第一批：分组／屏障／重分类／模型序）的变异：5 条。

用法：python porting/scripts/mut_tool_calls.py [--check] [--restore] [--only M1]

上游这 290 行里，**第一批**落的是"怎么分组、怎么按模型序提交"这半边（另外半边——取消与
失败收干——留给 §233 与它的判据）。变异就打在那几个落点上：

  M1  永远一条调用成一组（并行组消失）        ⇒ 并行兄弟不再一起开始
  M2  重分类判断反了（"还能并行就停"）        ⇒ 被换成互斥的工具挡不住兄弟进池
  M3  池子上限无效                            ⇒ 上限 2 时三条一起进池
  M4  提交时用错调用块（最后一个已启动的）    ⇒ 结果引用错调用 id
  M5  结果不引用它的调用事件序号              ⇒ 重放时结果对不回调用

⚠️ M2／M3 打在**同一条判据**上（`StopsReplenishingWhenAResultObserverMakesTheNextCallExclusive`）：
   一个"该停时不停"、一个"上限没生效"，两者都会让第三条抢跑。记覆盖时按去重名数记。
⚠️ 跑的是 `-method`：每条变异跑目标 ＋ 对照两个方法（对照必须绿）。
"""

import subprocess
import sys
import tempfile
import time
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]

FILES = {
    "scheduler": REPO / "src" / "Dsh.AgentLoop" / "ToolCallScheduler.cs",
}
PROJECT = REPO / "test" / "Dsh.AgentLoop.Tests" / "Dsh.AgentLoop.Tests.csproj"
EXE = REPO / "test" / "Dsh.AgentLoop.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.AgentLoop.Tests.exe"

PREFIX = "Dsh.AgentLoop.Tests.ToolCallSchedulerTests."
NAMES = {
    "siblings": PREFIX + "RunsParallelSafeSiblingsConcurrently",
    "barrier": PREFIX + "AnExclusiveCallBetweenTwoParallelSafeCallsFormsABarrier",
    "reclassify": PREFIX + "ReclassifiesPendingCallsAfterAnExclusiveBarrierReplacesTheirTool",
    "replenish": PREFIX + "StopsReplenishingWhenAResultObserverMakesTheNextCallExclusive",
    "ordered": PREFIX + "CommitsToolResultInModelOrderEvenWhenALaterCallSettlesFirst",
    "derived": PREFIX + "DerivedHistoryPairsCallsInModelOrderRegardlessOfToolCallLogInterleaving",
}

PRISTINE_DIR = REPO / "porting" / "scripts" / ".mut_tool_calls_pristine"

ONLY = {arg for arg in sys.argv[1:] if arg.startswith("M") and arg[1:].isdigit()}
TIMEOUT = 240

GROUPING = r"""            IReadOnlyList<PlannedCall> group = mode == ToolExecutionMode.Parallel
                ? planned[next..]
                : [first];
"""

RECLASSIFY = r"""                if (nextToStart > 0
                    && mode == ToolExecutionMode.Parallel
                    && _seam.ExecutionMode(nextCall.Exec) != ToolExecutionMode.Parallel)
                {
                    break;
                }
"""

CAP = r"""            while (!aborted && nextToStart < group.Count && inFlight.Count < cap)"""

COMMIT_CALL = r"""                var call = group[committed];"""

CITATION = r"""            SurfaceOp = SurfaceOp.Append,
            SourceEventSeqs = [callSeq],"""

MUTATIONS = [
    (
        "M1",
        "永远一条调用成一组（并行组消失）",
        [("scheduler", GROUPING, r"""            IReadOnlyList<PlannedCall> group = [first];
""")],
        NAMES["siblings"],
        NAMES["barrier"],
    ),
    (
        "M2",
        "重分类判断反了（还能并行才停）",
        [("scheduler", RECLASSIFY, r"""                if (nextToStart > 0
                    && mode == ToolExecutionMode.Parallel
                    && _seam.ExecutionMode(nextCall.Exec) == ToolExecutionMode.Parallel)
                {
                    break;
                }
""")],
        NAMES["replenish"],
        NAMES["reclassify"],
    ),
    (
        "M3",
        "池子上限无效",
        [("scheduler", CAP, r"""            while (!aborted && nextToStart < group.Count && inFlight.Count < group.Count)""")],
        NAMES["replenish"],
        NAMES["ordered"],
    ),
    (
        "M4",
        "提交时用错调用块（最后一个已启动的）",
        [("scheduler", COMMIT_CALL, r"""                var call = group[started - 1];""")],
        NAMES["ordered"],
        NAMES["barrier"],
    ),
    (
        "M5",
        "结果不引用它的调用事件序号",
        [("scheduler", CITATION, r"""            SurfaceOp = SurfaceOp.Append,""")],
        NAMES["reclassify"],
        NAMES["siblings"],
    ),
]


def log(message):
    print(message, flush=True)


def build():
    started = time.time()
    result = subprocess.run(
        ["dotnet", "build", str(PROJECT), "-v", "q", "--nologo"],
        cwd=str(REPO), capture_output=True, text=True)
    ok = result.returncode == 0
    log(f"    构建{'通过' if ok else '失败'}（{time.time() - started:.1f} 秒）")
    if not ok:
        log(result.stdout[-3000:])
    return ok


def run_method(method):
    out_path = Path(tempfile.gettempdir()) / f"mut232_{method.split('.')[-1][:28]}.log"
    with out_path.open("wb") as sink:
        process = subprocess.Popen(
            [str(EXE), "-method", method, "-noColor"],
            cwd=str(REPO), stdout=sink, stderr=subprocess.STDOUT)
        try:
            process.wait(timeout=TIMEOUT)
        except subprocess.TimeoutExpired:
            subprocess.run(["taskkill", "/F", "/T", "/PID", str(process.pid)],
                           capture_output=True, check=False)
            try:
                process.wait(timeout=20)
            except subprocess.TimeoutExpired:
                pass
            return 0, 0, [f"<TIMEOUT {method.split('.')[-1][:24]}>"], True

    out = out_path.read_text(encoding="utf-8", errors="replace")
    total = failed = 0
    for line in out.splitlines():
        if "Total: " in line and "Failed: " in line:
            parts = line.split(",")
            total = int(parts[0].split("Total:")[1].strip())
            failed = int(parts[2].split("Failed:")[1].strip())
    return total, failed, [line.strip() for line in out.splitlines() if "[FAIL]" in line], False


def shape(method):
    total, failed, reds, hung = run_method(method)
    if hung:
        return "TIMEOUT", reds
    if total == 0:
        return "NO-TESTS", reds
    return ("RED" if failed else "GREEN"), reds


def main():
    originals = {key: path.read_text(encoding="utf-8") for key, path in FILES.items()}

    if "--check" in sys.argv:
        bad = 0
        for number, _, sites, _, _ in MUTATIONS:
            for key, old, _ in sites:
                hits = originals[key].count(old)
                head = old.strip().splitlines()[0][:48] if old.strip() else "<整块>"
                log(f"  {number}（{key}）[{head}]: 命中 {hits} 次")
                bad += 0 if hits == 1 else 1
        return 0 if bad == 0 else 3

    if "--restore" in sys.argv:
        if not PRISTINE_DIR.exists():
            log("没有 pristine 副本，无法还原")
            return 7
        for key, path in FILES.items():
            path.write_text((PRISTINE_DIR / f"{key}.cs").read_text(encoding="utf-8"),
                            encoding="utf-8")
            log(f"已从 pristine 副本还原 {path.relative_to(REPO)}")
        return 0

    offenders = [number for number, _, sites, _, _ in MUTATIONS
                 for key, old, _ in sites if originals[key].count(old) != 1]
    if offenders:
        log(f"源码不是原始状态（{offenders}）：先跑 `--restore`，别在这一份上算变异")
        return 6

    PRISTINE_DIR.mkdir(exist_ok=True)
    for key, path in FILES.items():
        (PRISTINE_DIR / f"{key}.cs").write_text(originals[key], encoding="utf-8")

    # ⚠️ 基线必须先重建：上一轮被中断时 `finally` 只还原**源码**，DLL 还留着变异（§231 踩过）。
    log("\n===== 起始重建 =====")
    if not build():
        log("‼️ 起始重建失败")
        return 5

    log("\n===== 起始基线（目标与对照都该是 GREEN）=====")
    for method in sorted(set(NAMES.values())):
        verdict, _ = shape(method)
        log(f"    {method.split('.')[-1][:60]}: {verdict}")
        if verdict != "GREEN":
            log("‼️ 基线不是全绿，先修判据再谈变异")
            return 8

    verdicts = []
    log(f"\n===== 第 {time.strftime('%H:%M:%S')} 轮 =====")
    try:
        for number, what, sites, target, control in MUTATIONS:
            if ONLY and number not in ONLY:
                continue
            if any(originals[key].count(old) != 1 for key, old, _ in sites):
                verdicts.append((number, "BAD-PATTERN", target))
                continue

            mutated = dict(originals)
            for key, old, new in sites:
                mutated[key] = mutated[key].replace(old, new)
            for key in {key for key, _, _ in sites}:
                FILES[key].write_text(mutated[key], encoding="utf-8")

            log(f"{number}: {what}")
            if not build():
                verdicts.append((number, "BUILD-FAIL", target))
                for key in {key for key, _, _ in sites}:
                    FILES[key].write_text(originals[key], encoding="utf-8")
                continue

            target_verdict, reds = shape(target)
            control_verdict, _ = shape(control)

            if target_verdict != "RED":
                verdict = f"NOT-RED({target_verdict})"
            elif control_verdict != "GREEN":
                verdict = f"RED-BUT-COLLATERAL({control.split('.')[-1][:24]}={control_verdict})"
            else:
                verdict = f"RED（对照 {control_verdict}）"

            log(f"    目标 {target.split('.')[-1][:52]} ⇒ {target_verdict}；"
                f"对照 {control.split('.')[-1][:52]} ⇒ {control_verdict}")
            if reds:
                log("      · " + " / ".join(line.split("  ")[0].strip() for line in reds))
            verdicts.append((number, verdict, target))
            for key in {key for key, _, _ in sites}:
                FILES[key].write_text(originals[key], encoding="utf-8")
    finally:
        for key, path in FILES.items():
            path.write_text(originals[key], encoding="utf-8")
        if not build():
            log("‼️ 还原后的重建失败")
            return 5

    log("\n===== 变异表 =====")
    for number, verdict, _ in verdicts:
        log(f"{number}: {verdict}")
    good = sum(1 for _, verdict, _ in verdicts if verdict.startswith("RED"))
    log(f"\n红 {good} / 共 {len(verdicts)}")
    return 0 if good == len(verdicts) else 4


if __name__ == "__main__":
    sys.exit(main())
