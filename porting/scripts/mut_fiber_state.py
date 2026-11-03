"""§228（`C337`：终态被外层盖回中途态）的变异：3 条。

用法：python porting/scripts/mut_fiber_state.py [--check] [--restore] [--only M1]

这一片的修法只有一个动作：**起迁移的顺序改成"起体（停在闸门上）→ 写指针 → 写中途态 → 放行"**
（`BeginMigration`）。所以变异都打在闸门的三步上：

  * 去掉闸门 —— 直接把一个已完成的任务交给迁移体，它当场整段跑完，外层的 `State = midState`
    随后落地：这就是旧形状（`C337` 的因），顺序判据**确定性地**红；
  * 放行早于写中途态 —— 真正的竞争形状（体在别的线程上抢跑），顺序判据**可能**红，如实记；
  * 不写中途态 —— 中途态整段消失，既有那条 `Loading → Active` 的状态迁移判据**确定性地**红。

⚠️ 跑的是 `-method`：每条变异跑目标 ＋ 对照两个方法。
⚠️ M2 是**唯一一条不保证确定性**的：它复现的是竞争本身，不是"竞争之后的状态"。测量它的红率
   本身就是这一条的结论（`C337` 的基线就是 20 次红 1）。
"""

import subprocess
import sys
import tempfile
import time
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]

FILES = {"fiber": REPO / "src" / "Dsh.Cordis" / "Fiber.cs"}
PROJECT = REPO / "test" / "Dsh.Cordis.Tests" / "Dsh.Cordis.Tests.csproj"
EXE = REPO / "test" / "Dsh.Cordis.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.Cordis.Tests.exe"

ORDER = "Dsh.Cordis.Tests.FiberStateOrderTests.TheMidStateIsWrittenBeforeThePluginBodyRuns"
STATUS = "Dsh.Cordis.Tests.FiberEffectTests.Fiber_WhenStateChanges_ShouldEmitInternalStatusWithThePreviousState"

PRISTINE_DIR = REPO / "porting" / "scripts" / ".mut_state_pristine"

ONLY = {arg for arg in sys.argv[1:] if arg.startswith("M") and arg[1:].isdigit()}
TIMEOUT = 180

GATE = """        Inertia = body(gate.Task);
        SetState(midState);
        gate.SetResult();"""

MUTATIONS = [
    (
        "M1",
        "去掉闸门：迁移体拿到一个已完成的任务，当场整段跑完 ⇒ 中途态随后把它盖回去（旧形状）",
        [("fiber",
          GATE,
          """        Inertia = body(Task.CompletedTask);
        SetState(midState);""")],
        ORDER,
        STATUS,
    ),
    (
        "M2",
        "放行早于写中途态：体在别的线程上抢跑（真正的竞争形状，红率见本片记录）",
        [("fiber",
          GATE,
          """        Inertia = body(gate.Task);
        gate.SetResult();
        SetState(midState);""")],
        ORDER,
        STATUS,
    ),
    (
        "M3",
        "不写中途态：Loading／Unloading 整段消失",
        [("fiber",
          GATE,
          """        Inertia = body(gate.Task);
        gate.SetResult();""")],
        STATUS,
        ORDER,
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
    out_path = Path(tempfile.gettempdir()) / f"mut228_{method.split('.')[-1][:28]}.log"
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
                log(f"  {number}（{key}）[{old.strip().splitlines()[0][:48]}]: 命中 {hits} 次")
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

    log("\n===== 起始基线（两条都该是 GREEN）=====")
    for method in (ORDER, STATUS):
        verdict, _ = shape(method)
        log(f"    {method.split('.')[-1][:56]}: {verdict}")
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

            log(f"    目标 {target.split('.')[-1][:46]} ⇒ {target_verdict}；"
                f"对照 {control.split('.')[-1][:46]} ⇒ {control_verdict}")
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
