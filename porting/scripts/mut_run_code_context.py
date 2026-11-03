"""§226（子调用的上下文走哪条路）的变异：4 条，每条必须让**指定的那个方法**变红。

用法：python porting/scripts/mut_run_code_context.py [--check] [--restore] [--only M3]

纪律（与前几片同）：变异必须能编译；还原后**强制重建**；起始必须**原始**
（`--check` 断言每个片段在原文命中恰好 1 次，命中数不为 1 一律作废）。

落点两个文件、两个"闸门"：
  * `src/Dsh.Tools/PtcRunBridge.cs` —— 图像类最终内容延迟成 `ptc-mode` 上下文那一段；
  * `src/Dsh.Tools/ToolRuntime.cs` —— 管线把 `run.DeferredContexts` 并进结论那一段。

⚠️ **跑的是 `-method`，不是 `-class`**（§216 的坑）：每条变异跑目标 ＋ 对照两个方法，
   目标必须红、对照必须绿，否则判不了"红的是哪一条"。
⚠️ **M2 只应该打红 `replace` 那一支**：`block` 之后 `parts.Content` 是纠错文本（没有图），
   而 `parked.Result` 那份内容仍然带图——所以"用决定之前的内容判断"只会让 replace 漏。
   这是形状差异，不是覆盖不足。
"""

import subprocess
import sys
import tempfile
import time
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]

FILES = {
    "bridge": REPO / "src" / "Dsh.Tools" / "PtcRunBridge.cs",
    "runtime": REPO / "src" / "Dsh.Tools" / "ToolRuntime.cs",
}

PROJECT = REPO / "test" / "Dsh.Tools.Tests" / "Dsh.Tools.Tests.csproj"
EXE = REPO / "test" / "Dsh.Tools.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.Tools.Tests.exe"
CLASS = "Dsh.Tools.Tests.RunCodeContextTests"

PRISTINE_DIR = REPO / "porting" / "scripts" / ".mut_pristine"

ONLY = {arg for arg in sys.argv[1:] if arg.startswith("M") and arg[1:].isdigit()}
TIMEOUT = 180

IMAGE = f"{CLASS}.DoesNotDeferImagesRemovedByANestedPostExecuteDecision"
FAILED = f"{CLASS}.KeepsSubCallContextsWhenTheRunFailsAfterTheNestedDispatch"

# (编号, 说明, [(文件, 旧, 新)], 目标方法, 对照方法)
MUTATIONS = [
    (
        "M1",
        "图像判断的条件恒真（等于删掉那道内容判断）：被拿掉的图像照样延迟一条上下文",
        [("bridge",
          """            if (!parts.IsError && parts.Content.Any(static block => block is ImageBlock))""",
          """            if (!parts.IsError && parts.Content.Count >= 0)""")],
        IMAGE,
        (FAILED, "RED"),
    ),
    (
        "M2",
        "用**决定之前**那份内容判断（`parked.Result`）：replace 换掉的图像漏进上下文",
        [("bridge",
          """            if (!parts.IsError && parts.Content.Any(static block => block is ImageBlock))
            {
                bridge._outer.DeferContext(bridge.ImageContext(subCallId, parts.Content));
            }""",
          """            var imageSource = parked.Result.Value is ToolExecutionResult.Success staged
                ? staged.Content
                : parts.Content;
            if (!parts.IsError && imageSource.Any(static block => block is ImageBlock))
            {
                bridge._outer.DeferContext(bridge.ImageContext(subCallId, imageSource));
            }""")],
        IMAGE,
        FAILED,
    ),
    (
        "M3",
        "失败就不合并延迟上下文：程序失败之后，子调用带回来的那条就没了",
        [("runtime",
          """            var withContexts = run.DeferredContexts.Count == 0
                ? normalized""",
          """            var withContexts = run.DeferredContexts.Count == 0 || ToolOutcomes.IsError(normalized)
                ? normalized""")],
        FAILED,
        IMAGE,
    ),
    (
        "M4",
        "只并结论自己那份上下文（丢掉 `run.DeferredContexts`）：嵌套派发延迟的那条没了",
        [("runtime",
          """MergeContexts(run.DeferredContexts, ToolOutcomes.ContextsOf(normalized))""",
          """ToolOutcomes.ContextsOf(normalized)""")],
        FAILED,
        IMAGE,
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
    out_path = Path(tempfile.gettempdir()) / f"mut226_{method.split('.')[-1][:28]}.log"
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

    log("\n===== 起始基线（两条都该是 GREEN）=====")
    for method in (IMAGE, FAILED):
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
