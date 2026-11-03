"""§227（`Fiber.Inertia` 指向一个已完成的迁移）的变异：6 条，每条必须让**指定的那个方法**变红。

用法：python porting/scripts/mut_fiber_migration.py [--check] [--restore] [--only M3]

纪律（与前几片同）：变异必须能编译；还原后**强制重建**；起始必须**原始**
（`--check` 断言每个片段在原文命中恰好 1 次，命中数不为 1 一律作废）。

这一片的修法是**纯防御**：不动任何赋值顺序，只做两件事 ——

  (a) 两个等待循环在"指针还指着刚等完的那一次"时把它清掉（`ClearSettledInertia`）；
  (b) 三处"有没有迁移在跑"的判断改读 `PendingMigration`（已完成的任务不算在飞）。

(a) 是"别空转"，(b) 是"别静默跳过"。少了 (b)，陈旧指针会让 `SetEpoch`／`TeardownAsync` 的早退
判错方向：该卸载的不卸、该重载的不载，且不抛异常。所以变异打在"这道防御的六块砖"上：

  * `AwaitAsync` 的循环 —— (a) 的调用点之一；
  * `TeardownAsync` 的循环 —— (a) 的调用点之二（只有子 fiber 走这条）；
  * `ClearSettledInertia(waiting)` —— 删掉它，指针就留在那儿（判据逐轮断言 null）；
  * `while` 本身 —— 改成 `if`（只等一次）就够不着"卸载 → 加载"的第二跳；
  * `SetEpoch` 的早退条件 —— 回到裸指针 ⇒ 重启静默变成空操作；
  * `TeardownAsync` 的显式卸载前置 —— 回到裸指针 ⇒ PENDING 的 effect 永远没人卸。

⚠️ **跑的是 `-method`**（§216 的坑）：每条变异跑目标 ＋ 对照两个方法，目标必须红、对照按预期。
⚠️ 空转是**同步**的：`DisposeAsync` 在调用线程上就转起来了，所以判据自己把动作扔到线程池上
   再包有界等待（见 `FiberDisposalTests` 的注释）。变异跑出来是 RED（`TimeoutException`），
   不是 TIMEOUT（"整份没有汇总行"）——判据就是为这件事写的。
⚠️ M5／M6 的目标是**伪造陈旧指针**的两条判据（`fiber.Inertia = Task.CompletedTask`）：
   真实窗口单次只有百分之一二，靠连跑撞它不是判据而是抽签。
"""

import subprocess
import sys
import tempfile
import time
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]

FILES = {
    "fiber": REPO / "src" / "Dsh.Cordis" / "Fiber.cs",
}

PROJECT = REPO / "test" / "Dsh.Cordis.Tests" / "Dsh.Cordis.Tests.csproj"
EXE = REPO / "test" / "Dsh.Cordis.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.Cordis.Tests.exe"
CLASS = "Dsh.Cordis.Tests.FiberDisposalTests"

PRISTINE_DIR = REPO / "porting" / "scripts" / ".mut_pristine"

ONLY = {arg for arg in sys.argv[1:] if arg.startswith("M") and arg[1:].isdigit()}
TIMEOUT = 180

ROOT = f"{CLASS}.DisposingARootFiberSettlesWithinABoundedTime"
CHILD = f"{CLASS}.DisposingAChildFiberSettlesWithinABoundedTime"
PENDING = f"{CLASS}.DisposingAPendingFiberThatAlreadyOwnsEffectsSettlesWithinABoundedTime"
RESTART = f"{CLASS}.RestartingAFiberWhosePointerIsStaleStillReloadsThePlugin"
STALE_PENDING = f"{CLASS}.DisposingAPendingFiberWhosePointerIsStaleStillUnloadsItsEffects"

AWAIT_LOOP = """            await waiting.ConfigureAwait(false);
            ClearSettledInertia(waiting);
        }

        if (_error is not null)"""

TEARDOWN_LOOP = """            await waiting.ConfigureAwait(false);
            ClearSettledInertia(waiting);
        }
    }"""


# (编号, 说明, [(文件, 旧, 新)], 目标方法, 对照方法)
MUTATIONS = [
    (
        "M1",
        "`AwaitAsync` 的循环不做这道防御：指针陈旧时每轮 await 立即返回 ⇒ 原地空转",
        [("fiber",
          AWAIT_LOOP,
          """            await waiting.ConfigureAwait(false);
        }

        if (_error is not null)""")],
        CHILD,
        PENDING,
    ),
    (
        "M2",
        "`TeardownAsync` 的循环不做这道防御：只有子 fiber 走这条 ⇒ 判别性变异",
        [("fiber",
          TEARDOWN_LOOP,
          """            await waiting.ConfigureAwait(false);
        }
    }""")],
        PENDING,
        ROOT,
    ),
    (
        "M3",
        "清掉指针之后不再等：`TeardownAsync` 当场返回，那条 effect 其实还没卸完",
        [("fiber",
          TEARDOWN_LOOP,
          """            ClearSettledInertia(waiting);
        }
    }""")],
        PENDING,
        ROOT,
    ),
    (
        "M4",
        "`while` 改成 `if`：只等一次，够不着\"卸载 → 加载\"的第二跳",
        [("fiber",
          """        while (Inertia is { } waiting)
        {
            await waiting.ConfigureAwait(false);
            ClearSettledInertia(waiting);
        }

        if (_error is not null)""",
          """        if (Inertia is { } waiting)
        {
            await waiting.ConfigureAwait(false);
            ClearSettledInertia(waiting);
        }

        if (_error is not null)""")],
        ROOT,
        CHILD,
    ),
    (
        "M5",
        "`SetEpoch` 的早退读裸指针：陈旧指针骗过它 ⇒ 该发生的加载一次都不发生（重启变空操作）",
        [("fiber",
          """        if (PendingMigration is not null)
        {
            return;
        }""",
          """        if (Inertia is not null)
        {
            return;
        }""")],
        RESTART,
        STALE_PENDING,
    ),
    (
        "M6",
        "`TeardownAsync` 的显式卸载前置读裸指针：陈旧指针 ⇒ PENDING 的 effect 永远没人卸",
        [("fiber",
          "        if (PendingMigration is null)\n        {\n            UpdateState(() =>",
          "        if (Inertia is null)\n        {\n            UpdateState(() =>")],
        STALE_PENDING,
        ROOT,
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
    out_path = Path(tempfile.gettempdir()) / f"mut227_{method.split('.')[-1][:28]}.log"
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
                label = old.strip().splitlines()[0][:56]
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

    log("\n===== 起始基线（五条都该是 GREEN）=====")
    for method in (ROOT, CHILD, PENDING, RESTART, STALE_PENDING):
        verdict, _ = shape(method)
        log(f"    {method.split('.')[-1][:56]}: {verdict}")
        if verdict != "GREEN":
            log("‼️ 基线不是全绿，先修判据再谈变异")
            return 8

    verdicts = []
    log(f"\n===== 第 {time.strftime('%H:%M:%S')} 轮 =====")
    try:
        for number, what, sites, target, control in MUTATIONS:
            control_method, control_expected = control if isinstance(control, tuple) else (control, "GREEN")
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
            control_verdict, _ = shape(control_method)

            if target_verdict != "RED":
                verdict = f"NOT-RED({target_verdict})"
            elif control_verdict != control_expected:
                verdict = f"RED-BUT-COLLATERAL({control_method.split('.')[-1][:24]}={control_verdict})"
            else:
                verdict = f"RED（对照 {control_verdict}）"

            log(f"    目标 {target.split('.')[-1][:46]} ⇒ {target_verdict}；"
                f"对照 {control_method.split('.')[-1][:46]} ⇒ {control_verdict}"
                f"（预期 {control_expected}）")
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
