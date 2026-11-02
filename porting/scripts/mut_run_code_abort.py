"""§219（取消面：三个入口）的变异：5 条，每条必须让指定判据变红。

用法：python porting/scripts/mut_run_code_abort.py [--check] [--restore] [--only M3,M4]

纪律（与前四片同）：变异必须能编译；还原后**强制重建**；起始必须**原始**。
落点是两个文件（`ToolRuntime.cs` 四条、`PtcRunBridge.cs` 一条），每条变异自带文件名。

⚠️ 输出进临时文件 ＋ 超时 `taskkill /F /T`；`Total == 0` 一律当**没测到**。
范围是**三个类**各跑一次：`RunCodeAbortTests`（本片三条目标）＋ `RunCodePreExecuteTests`
（§218 的六条）＋ `ToolRuntimePipelineTests`（注册表取消面的旧家）。后两个不是目标，
它们的作用是让"改了一处、别处也红"看得见——**同一个因**要在表里写明。

每条都先问过"两种写法在哪些输入上分岔"：
- M1 删掉准备段那句 `callerCancelled`：已中止的信号会一路走到运行时（1928 的 `LastRequest` 立刻有值）；
- M2 把折叠那格的三元钉死成"未知工具"：已中止与未中止两格合并（2037 的正对照打红）；
- M3 删掉派发段末尾那句 `isAborted`：跑到一半被取消的程序会被当成成功（1952 的整条结论翻面）；
- M4 删掉派发段开头那句 `isAborted`：**预期是绿**——它守的是"准备段放行之后、工具体之前信号响"，
  今天没有任何判据造出那个时刻。绿的结论要写进文档，不许悄悄当成覆盖；
- M5 把桥的 `not dispatched` 换成 `result discarded`：三种"运行已结束"的文案合并（1952 钉住的那一句）。
"""

import subprocess
import sys
import time
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
TEST_DIR = REPO / "test" / "Dsh.Tools.Tests"
PROJECT = TEST_DIR / "Dsh.Tools.Tests.csproj"
EXE = TEST_DIR / "bin" / "Debug" / "net11.0" / "Dsh.Tools.Tests.exe"

FILES = {
    "tools": REPO / "src" / "Dsh.Tools" / "ToolRuntime.cs",
    "bridge": REPO / "src" / "Dsh.Tools" / "PtcRunBridge.cs",
}

SUITE = [
    "Dsh.Tools.Tests.RunCodeAbortTests",
    "Dsh.Tools.Tests.RunCodePreExecuteTests",
    "Dsh.Tools.Tests.ToolRuntimePipelineTests",
]

MUTATIONS = [
    (
        "M1",
        "tools",
        "取消不再短路派发（准备段两道 ＋ 派发体开头那道，同一条规则的三处一起删）",
        [
            """        var run = created.Run;
        if (CallerCancelled(run))
        {
            return new ScheduledStep(StepKind.FinalResult, run, ToolOutcomes.AbortedBeforeDispatch());
        }
""",
            """            return CallerCancelled(run)
                ? new ScheduledStep(StepKind.PostResult, run, ToolOutcomes.AbortedBeforeDispatch())
                : new ScheduledStep(StepKind.Dispatch, run);""",
            """            if (signal.IsAborted)
            {
                return ToolOutcomes.AbortedBeforeDispatch();
            }

""",
        ],
        [
            """        var run = created.Run;
""",
            """            return new ScheduledStep(StepKind.Dispatch, run);""",
            "",
        ],
        "ShortCircuitsAPreAbortedOuterSignalBeforeThePtcRuntime",
    ),
    (
        "M2",
        "tools",
        "折叠那格不再看信号（已中止的直呼也报未知工具）",
        """            input.Signal.IsAborted
                ? ToolOutcomes.AbortedBeforeDispatch()
                : ToolOutcomes.Failure(new ToolNotFoundError(""",
        """            ToolOutcomes.Failure(new ToolNotFoundError(""",
        "RoutesAPreAbortedCollapsedCallThroughAbortedBeforeDispatch",
    ),
    (
        "M3",
        "tools",
        "跑到一半被取消的程序算成功（派发体末尾 ＋ 派发后 ＋ 收尾段，同一条规则的三处一起删）",
        [
            """            return signal.IsAborted
                ? ToolOutcomes.Aborted(ToolOutcomes.ContextsOf(result))
                : result;""",
            """                CallerCancelled(run) && !ToolOutcomes.IsError(withContexts)
                    ? CancellationResult(run, withContexts)
                    : withContexts);""",
            """                CallerCancelled(run) && !ToolOutcomes.IsError(post) ? CancellationResult(run, post) : post);""",
        ],
        [
            """            return result;""",
            """                withContexts);""",
            """                post);""",
        ],
        "ReportsCancellationAfterRejectingALateBindingWithoutDispatchingIt",
    ),
    (
        "M4",
        "tools",
        "派发体不再看融合后的信号（包装器换上一条已中止的信号时工具体照样跑）",
        """            if (signal.IsAborted)
            {
                return ToolOutcomes.AbortedBeforeDispatch();
            }

""",
        "",
        "AWrapperAbortedSignalStopsTheBodyBeforeItStarts",
    ),
    (
        "M5",
        "bridge",
        "三种\"运行已结束\"的文案合并成一个（`not dispatched` → `result discarded`）",
        """                $"run_code run is over ({ReasonText()}); {name} not dispatched");""",
        """                $"run_code run is over ({ReasonText()}); {name} result discarded");""",
        "ReportsCancellationAfterRejectingALateBindingWithoutDispatchingIt",
    ),
]

# `--only M3,M4` 只跑指定的几条（改完一条变异之后补跑用）。
ONLY = [part.strip() for part in
        (sys.argv[sys.argv.index("--only") + 1].split(",") if "--only" in sys.argv else [])]


LOG = Path(__file__).resolve().parent / ".mut_run_code_abort.log"
PRISTINE_DIR = Path(__file__).resolve().parent / ".mut_run_code_abort.pristine"


def log(text=""):
    """进度同时进 stdout 与日志文件（⚠️ 别用 `| tail`：挂住那轮之后的进度全丢）。"""
    print(text, flush=True)
    with LOG.open("a", encoding="utf-8") as handle:
        handle.write(text + "\n")


def shell(command, timeout=400):
    return subprocess.run(command, cwd=str(REPO), shell=True, capture_output=True,
                          text=True, encoding="utf-8", errors="replace", timeout=timeout)


def build():
    result = shell(f'dotnet build "{PROJECT}" --nologo')
    if result.returncode != 0:
        tail = "\n".join(result.stdout.strip().splitlines()[-6:])
        log(f"    ‼️ 构建失败：\n{tail}")
        return False
    return True


def run_class(klass, timeout=180):
    """跑一个类，超时按**进程树**杀干净。返回 (total, failed, red_lines, hung)。"""
    out_path = LOG.parent / ".mut_run_code_abort.out"
    with out_path.open("w", encoding="utf-8", errors="replace") as sink:
        process = subprocess.Popen(
            [str(EXE), "-class", klass], cwd=str(REPO),
            stdout=sink, stderr=subprocess.STDOUT, text=True)
        try:
            process.wait(timeout=timeout)
        except subprocess.TimeoutExpired:
            subprocess.run(["taskkill", "/F", "/T", "/PID", str(process.pid)],
                           capture_output=True, check=False)
            try:
                process.wait(timeout=20)
            except subprocess.TimeoutExpired:
                pass
            return 0, 0, [f"<TIMEOUT {klass}>"], True

    out = out_path.read_text(encoding="utf-8", errors="replace")
    total = failed = 0
    for line in out.splitlines():
        if "Total: " in line and "Failed: " in line:
            parts = line.split(",")
            total = int(parts[0].split("Total:")[1].strip())
            failed = int(parts[2].split("Failed:")[1].strip())
    return total, failed, [line.strip() for line in out.splitlines() if "[FAIL]" in line], False


def run_suite(timeout=180):
    """跑 `SUITE` 里那三个类，逐类都要 `Total > 0`。"""
    total = failed = 0
    reds: list[str] = []
    for klass in SUITE:
        class_total, class_failed, class_reds, hung = run_class(klass, timeout)
        if hung:
            return 0, 0, class_reds, True
        if class_total == 0:
            return 0, 0, [f"<NO-TESTS {klass}>"], False
        total += class_total
        failed += class_failed
        reds.extend(class_reds)
    return total, failed, reds, False


def main():
    originals = {key: path.read_text(encoding="utf-8") for key, path in FILES.items()}
    if "--check" in sys.argv:
        bad = 0
        for row in MUTATIONS:
            olds = row[3] if isinstance(row[3], list) else [row[3]]
            hits = [originals[row[1]].count(old) for old in olds]
            print(f"  {row[0]}（{row[1]}）: 命中 {hits} 次")
            bad += 0 if all(hit == 1 for hit in hits) else 1
        return 0 if bad == 0 else 3

    # 起始必须**原始**：上一片被强杀把变异留在盘上的事真的发生过。
    offenders = [row[0] for row in MUTATIONS
                 if any(originals[row[1]].count(old) != 1
                        for old in (row[3] if isinstance(row[3], list) else [row[3]]))]
    if "--restore" in sys.argv:
        if not PRISTINE_DIR.exists():
            log("没有 pristine 副本，无法还原")
            return 7
        for key, path in FILES.items():
            path.write_text((PRISTINE_DIR / f"{key}.cs").read_text(encoding="utf-8"), encoding="utf-8")
            log(f"已从 pristine 副本还原 {path.relative_to(REPO)}")
        return 0
    if offenders:
        log(f"源码不是原始状态（{offenders}）：先跑 `--restore`，别在这一份上算变异")
        return 6
    PRISTINE_DIR.mkdir(exist_ok=True)
    for key, path in FILES.items():
        (PRISTINE_DIR / f"{key}.cs").write_text(originals[key], encoding="utf-8")

    verdicts = []
    hits_by_number: dict[str, list[str]] = {}
    started = time.strftime("%H:%M:%S")
    log(f"\n===== 第 {started} 轮（{' + '.join(SUITE)}，超时 180 秒/类）=====")
    try:
        for number, key, what, old, new, expected in MUTATIONS:
            if ONLY and number not in ONLY:
                continue
            source = FILES[key]
            original = originals[key]
            olds = old if isinstance(old, list) else [old]
            news = new if isinstance(new, list) else [new]
            counts = [original.count(one) for one in olds]
            if any(count != 1 for count in counts):
                log(f"{number}: 片段命中 {counts} 次 ⇒ 作废")
                verdicts.append((number, "BAD-PATTERN", expected))
                continue
            mutated = original
            for one, other in zip(olds, news):
                mutated = mutated.replace(one, other)
            source.write_text(mutated, encoding="utf-8")
            if not build():
                verdicts.append((number, "BUILD-FAIL", expected))
                source.write_text(original, encoding="utf-8")
                continue
            total, failed, red, hung = run_suite()
            hit = any(expected in line for line in red)
            if hung:
                verdict = "TIMEOUT"
            elif total == 0:
                verdict = "ABORTED(total=0)"
            elif failed == 0:
                verdict = "GREEN"
            elif hit:
                verdict = f"RED({failed})"
            else:
                verdict = f"WRONG-TARGET({failed}: {red[:3]})"
            log(f"{number}: {what}\n    ⇒ {verdict}")
            if hit_names := [line.split("  ")[0].strip() for line in red]:
                log("       · " + " / ".join(hit_names))
            hits_by_number[number] = hit_names
            verdicts.append((number, verdict, expected))
            source.write_text(original, encoding="utf-8")
    finally:
        for key, path in FILES.items():
            path.write_text(originals[key], encoding="utf-8")
        if not build():
            log("‼️ 还原后的重建失败")
            return 5

    log("\n===== 变异表 =====")
    for number, verdict, _ in verdicts:
        hits = hits_by_number.get(number) or []
        detail = f"  ← {'; '.join(hits)}" if hits else ""
        log(f"{number}: {verdict}{detail}")
    reds = sum(1 for _, v, _ in verdicts if v.startswith("RED"))
    greens = [number for number, v, _ in verdicts if v == "GREEN"]
    hangs = [number for number, v, _ in verdicts if v == "TIMEOUT"]
    log(f"\n红 {reds} / 绿 {len(greens)} / 挂住 {len(hangs)} / 共 {len(verdicts)}")
    if greens:
        log(f"没牙齿的：{greens}（必须在 §219 的缺口表里写清为什么）")
    if hangs:
        log(f"挂住的：{hangs}（记 TIMEOUT，**不计覆盖**）")
    targets = len({row[5] for row in MUTATIONS if not ONLY or row[0] in ONLY})
    log(f"落点（去重后的判据名）：{targets} 条")
    expected_count = len([row for row in MUTATIONS if not ONLY or row[0] in ONLY])
    return 0 if reds == expected_count else 4


if __name__ == "__main__":
    sys.exit(main())
