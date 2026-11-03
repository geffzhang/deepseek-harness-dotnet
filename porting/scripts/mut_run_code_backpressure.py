"""§225（背压的正面 ＋ 并发追加）的变异：7 条，每条必须让**指定的那个方法**变红。

用法：python porting/scripts/mut_run_code_backpressure.py [--check] [--restore] [--only M3]

纪律（与前几片同）：变异必须能编译；还原后**强制重建**；起始必须**原始**
（`--check` 断言每个片段在原文命中恰好 1 次，命中数不为 1 一律作废）。

落点两个文件：
  * `src/Dsh.Tools/PtcRunBridge.cs` —— 背压循环（`_logWork.Count > _maxParallel`）与 `Settle` 的调用点；
  * `src/Dsh.Session/Session.cs` —— `AppendCore` 与 `SnapshotEvents` 上那把 `_gate`。

⚠️ **跑的是 `-method`，不是 `-class`。** 每条变异都有一个"对照"方法：目标必须红，
   对照必须保持 GREEN。用 `-class` 跑就分不清红的是哪一条
   （同一族坑：§216 记过 `-class` 只跑一个类造成的假绿），也看不见"顺手打红了别的判据"。
⚠️ 超时的形态是**程序永久等待**（背压卡在有序道里），靠判据里的 `RunCodeHarness.Within`
   （10 秒有界）变成一条 `[FAIL]`——所以 `Total == 0` 一律当**没测到**。
⚠️ M6／M7 打的是并发面：它们**不是**"每次必红"的那种变异，靠判据里的闸门
   （`ManualResetEventSlim` 集齐才放行、50 轮）把命中率做成一击必中；跑完要另做一次
   "去掉闸门后连跑 20 次全红"的复核（§225 正文记着这个数）。
"""

import subprocess
import sys
import tempfile
import time
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]

FILES = {
    "bridge": REPO / "src" / "Dsh.Tools" / "PtcRunBridge.cs",
    "session": REPO / "src" / "Dsh.Session" / "Session.cs",
}

PROJECTS = {
    "tools": (
        REPO / "test" / "Dsh.Tools.Tests" / "Dsh.Tools.Tests.csproj",
        REPO / "test" / "Dsh.Tools.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.Tools.Tests.exe",
    ),
    "session": (
        REPO / "test" / "Dsh.Session.Tests" / "Dsh.Session.Tests.csproj",
        REPO / "test" / "Dsh.Session.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.Session.Tests.exe",
    ),
}

PRISTINE_DIR = REPO / "porting" / "scripts" / ".mut_pristine"

ONLY = {arg for arg in sys.argv[1:] if arg.startswith("M") and arg[1:].isdigit()}
TIMEOUT = 180

BOUNDS = ("tools", "Dsh.Tools.Tests.RunCodeBackpressureTests."
                   "BoundsPendingLogWritesWithoutWithholdingSettledValuesFromTheProgram")
THIRD = ("tools", "Dsh.Tools.Tests.RunCodeBackpressureTests."
                  "DispatchesTheThirdCallWhenThePendingLogBoundAllowsIt")
APPEND = ("session", "Dsh.Session.Tests.SessionConcurrencyTests."
                     "TwoAppendsArrivingTogetherBothLandInTheLog")
SNAPSHOT = ("session", "Dsh.Session.Tests.SessionConcurrencyTests."
                       "ASnapshotTakenDuringAnAppendNeverDisagreesWithItself")

# (编号, 说明, [(文件, 旧, 新)], 目标方法, 对照方法)
MUTATIONS = [
    (
        "M1",
        "背压边界差一（`>` 换成 `>=`）：待写到上限即卡死提交道，第一批子调用就动不了",
        [("bridge",
          """            while (bridge._logWork.Count > bridge._maxParallel)""",
          """            while (bridge._logWork.Count >= bridge._maxParallel)""")],
        BOUNDS,
        THIRD,
    ),
    (
        "M2",
        "删掉背压循环：滞留在写的 I/O 无界增长，第三次派发照样开工",
        [("bridge",
          """            while (bridge._logWork.Count > bridge._maxParallel)
            {
                await Task.WhenAny(bridge._logWork).ConfigureAwait(false);
            }
""",
          "")],
        BOUNDS,
        THIRD,
    ),
    (
        "M3",
        "等全部而不是等一条（`WhenAny` 换成 `WhenAll`）：开一扇门不够，得所有门都开",
        [("bridge",
          """                await Task.WhenAny(bridge._logWork).ConfigureAwait(false);""",
          """                await Task.WhenAll(bridge._logWork).ConfigureAwait(false);""")],
        BOUNDS,
        THIRD,
    ),
    (
        "M4",
        "把等待挪到 `Settle` 之前：日志写不动就把程序卡住（背压的坏形态）",
        [("bridge",
          """            Settle(result, parts);""",
          """            while (bridge._logWork.Count >= bridge._maxParallel && bridge._logWork.Count > 0)
            {
                await Task.WhenAny(bridge._logWork).ConfigureAwait(false);
            }

            Settle(result, parts);""")],
        BOUNDS,
        THIRD,
    ),
    (
        "M5",
        "上限写死成 1（配置不再决定边界）：上限 10 时第三次派发仍然起不来",
        [("bridge",
          """            while (bridge._logWork.Count > bridge._maxParallel)""",
          """            while (bridge._logWork.Count > Math.Min(bridge._maxParallel, 1))""")],
        THIRD,
        BOUNDS,
    ),
    (
        "M6",
        "去掉追加侧的闸门：两条同时到达的 append 抢同一个序号，后到的那条被拒（静默少一条）",
        [("session",
          """        lock (_gate)
        {
            var evt = candidate with""",
          """        {
            var evt = candidate with""")],
        APPEND,
        SNAPSHOT,
    ),
    (
        "M7",
        "去掉快照侧的闸门：长度与缓存分开读，快照会比它自己声称的短",
        [("session",
          """        lock (_gate)
        {
            var toSeq = toSeqExclusive ?? Seq;""",
          """        {
            var toSeq = toSeqExclusive ?? Seq;""")],
        SNAPSHOT,
        APPEND,
    ),
]


def log(message):
    print(message, flush=True)


def build(project):
    started = time.time()
    result = subprocess.run(
        ["dotnet", "build", str(PROJECTS[project][0]), "-v", "q", "--nologo"],
        cwd=str(REPO), capture_output=True, text=True)
    ok = result.returncode == 0
    log(f"    构建 {project} {'通过' if ok else '失败'}（{time.time() - started:.1f} 秒）")
    if not ok:
        log(result.stdout[-3000:])
    return ok


def run_method(target):
    project, method = target
    out_path = Path(tempfile.gettempdir()) / f"mut225_{project}_{method.split('.')[-1][:20]}.log"
    with out_path.open("wb") as sink:
        process = subprocess.Popen(
            [str(PROJECTS[project][1]), "-method", method, "-noColor"],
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
            return 0, 0, [f"<TIMEOUT {method.split('.')[-1][:20]}>"], True

    out = out_path.read_text(encoding="utf-8", errors="replace")
    total = failed = 0
    for line in out.splitlines():
        if "Total: " in line and "Failed: " in line:
            parts = line.split(",")
            total = int(parts[0].split("Total:")[1].strip())
            failed = int(parts[2].split("Failed:")[1].strip())
    return total, failed, [line.strip() for line in out.splitlines() if "[FAIL]" in line], False


def shape(target):
    """跑一个方法，回一个形状标签：RED / GREEN / TIMEOUT / NO-TESTS。"""
    total, failed, reds, hung = run_method(target)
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
                label = old.strip().splitlines()[0][:52]
                log(f"  {number}（{key}）[{label}]: 命中 {hits} 次")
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

    log("\n===== 起始基线（四个方法都该是 GREEN）=====")
    for target in (BOUNDS, THIRD, APPEND, SNAPSHOT):
        verdict, _ = shape(target)
        log(f"    {target[1].split('.')[-1][:52]}: {verdict}")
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
            failed_builds = [project for project in {target[0], control[0]} if not build(project)]
            if failed_builds:
                verdicts.append((number, "BUILD-FAIL", target))
                for key in {key for key, _, _ in sites}:
                    FILES[key].write_text(originals[key], encoding="utf-8")
                continue

            target_verdict, reds = shape(target)
            control_verdict, _ = shape(control)

            if target_verdict != "RED":
                verdict = f"NOT-RED({target_verdict})"
            elif control_verdict != "GREEN":
                verdict = f"RED-BUT-COLLATERAL({control[1].split('.')[-1][:24]}={control_verdict})"
            else:
                verdict = "RED（对照 GREEN）"

            log(f"    目标 {target[1].split('.')[-1][:44]} ⇒ {target_verdict}；"
                f"对照 {control[1].split('.')[-1][:44]} ⇒ {control_verdict}")
            if reds:
                log("      · " + " / ".join(line.split("  ")[0].strip() for line in reds))
            verdicts.append((number, verdict, target))
            for key in {key for key, _, _ in sites}:
                FILES[key].write_text(originals[key], encoding="utf-8")
    finally:
        for key, path in FILES.items():
            path.write_text(originals[key], encoding="utf-8")
        if not all(build(project) for project in PROJECTS):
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
