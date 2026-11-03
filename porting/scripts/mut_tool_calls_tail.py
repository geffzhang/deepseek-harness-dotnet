r"""§233（`tool-calls.ts` 后半边：取消与失败收干）的变异：6 条。

用法：python porting/scripts/mut_tool_calls_tail.py [--check] [--restore] [--only M6]

上游那四组（`tool-calls.spec.ts:459／490／522／590` 与 `:808`）落的是"停不停、补不补、
抛哪一个"这半边。变异打在这几个落点上：

  M6  不看"进来时信号已经中止"               ⇒ 已经中止时还会去 prepare
  M7  池子里每次启动之后不复查取消           ⇒ prepare 里被取消，兄弟继续启动
  M8  某次提交之后不复查取消                 ⇒ 取消之后还补位
  M9  不等已派发的收干就抛                    ⇒ 带着一个在跑的派发把异常递上去
  M10 收干时记最后一个失败（而不是第一个）    ⇒ 抛出去的是兄弟那个（**两处都写了一遍，得一起改**）
  M11 收尾段失败被折成一条取消结果            ⇒ 失败不再往上走

⚠️ M9／M10 打在同一条判据上（`StopsNewDispatchesAndDrains…`）：一个"不等收干"、一个"抛错了那个"，
   两者都只在"兄弟还在飞"的现场分岔。记覆盖按去重名数记。
⚠️ **"记第一个失败"是双闸门**（§233 实测）：只改外层那处 `??=` 是空操作——内层的 `??=` 先落子，
   于是 M10 第一轮报 `NOT-RED(GREEN)`。**修法是一个因、两处一起改**，不是换判据。

⚠️ M8 同一个因会打红两条判据（`StopsReplenishing…` 与 `DoesNotRunAnExclusiveBarrier…`）：
   "取消了，紧接着这一次提交之后没复查" 这两条判据都要经过。记覆盖按去重名数记。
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
    "preabort": PREFIX + "StartsNoCallsWhenTheSignalIsAlreadyAbortedBeforeAParallelGroup",
    "prepare": PREFIX + "StopsStartingSiblingsWhenAbortFiresDuringOrderedPrepare",
    "replenish": PREFIX + "StopsReplenishingAfterAbortAndCommitsStartedResultsWithTheirContexts",
    "barrier": PREFIX + "DoesNotRunAnExclusiveBarrierAfterAParallelGroupAborts",
    "drain": PREFIX + "StopsNewDispatchesAndDrainsStartedBodiesBeforeSurfacingTheFirstFailure",
    "committed": PREFIX + "KeepsCommittedResultsWhenFinalizeFails",
}

PRISTINE_DIR = REPO / "porting" / "scripts" / ".mut_tool_calls_tail_pristine"

ONLY = {arg for arg in sys.argv[1:] if arg.startswith("M") and arg[1:].isdigit()}
TIMEOUT = 240

INITIAL_ABORT = r"""        var aborted = signal.IsAborted;
"""

AFTER_START_ABORT = r"""                // 取消可能在这两步里到达（pre-execute 也可以 await）。
                if (signal.IsAborted)
                {
                    aborted = true;
                }
"""

AFTER_COMMIT_ABORT = r"""                // 取消可能在某次提交或工具体里到达。
                if (signal.IsAborted)
                {
                    aborted = true;
                }
"""

DRAIN = r"""            await Task.WhenAll(inFlight.Values).ConfigureAwait(false);
"""

FIRST_FAILURE = r"""
            schedulerFailure ??= error;

            // 已经派发的一律收干再抛"""

# “记第一个失败”在源码里写了**两遍**（派发段的 catch 与收干那一段的 catch）⇒ 只改一处是空操作。
INNER_FAILURE = r"""
            catch (Exception error)
            {
                schedulerFailure ??= error;"""

FINALIZE = r"""                var result = slot.NeedsPost
                    ? await _seam.FinalizeAsync(slot.Exec, slot.Result).ConfigureAwait(false)
                    : _seam.Finish(slot.Exec, slot.Result);
"""

MUTATIONS = [
    (
        "M6",
        "不看「进来时信号已经中止」",
        [("scheduler", INITIAL_ABORT, r"""        var aborted = false;
""")],
        NAMES["preabort"],
        NAMES["prepare"],
    ),
    (
        "M7",
        "池子里每次启动之后不复查取消",
        [("scheduler", AFTER_START_ABORT, "")],
        NAMES["prepare"],
        NAMES["preabort"],
    ),
    (
        "M8",
        "某次提交之后不复查取消",
        [("scheduler", AFTER_COMMIT_ABORT, "")],
        NAMES["replenish"],
        NAMES["prepare"],
    ),
    (
        "M9",
        "不等已派发的收干就抛",
        [("scheduler", DRAIN, "")],
        NAMES["drain"],
        NAMES["committed"],
    ),
    (
        "M10",
        "收干时记最后一个失败（两处一起改）",
        [
            ("scheduler", FIRST_FAILURE, r"""
            schedulerFailure = error;

            // 已经派发的一律收干再抛"""),
            ("scheduler", INNER_FAILURE, r"""
            catch (Exception error)
            {
                schedulerFailure = error;"""),
        ],
        NAMES["drain"],
        NAMES["committed"],
    ),
    (
        "M11",
        "收尾段失败被折成一条取消结果",
        [("scheduler", FINALIZE, r"""                ToolExecutionResult result;
                try
                {
                    result = slot.NeedsPost
                        ? await _seam.FinalizeAsync(slot.Exec, slot.Result).ConfigureAwait(false)
                        : _seam.Finish(slot.Exec, slot.Result);
                }
                catch (Exception)
                {
                    result = ToolOutcomes.AbortedBeforeDispatch();
                }
""")],
        NAMES["committed"],
        NAMES["preabort"],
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
    out_path = Path(tempfile.gettempdir()) / f"mut233_{method.split('.')[-1][:28]}.log"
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
