"""§218（派发前决定：拒、抛、取消 ＋ 绑定期声明）的变异：8 条，每条必须让指定判据变红。

用法：python porting/scripts/mut_run_code_pre_execute.py [--check] [--restore] [--only M3,M4]

纪律（与前三片同）：变异必须能编译；还原后**强制重建**；起始必须**原始**。
落点是**三个文件**（`ToolRuntime.cs`、`ToolDefinition.cs`、`PtcRunBridge.cs`），所以每条
变异自己带文件名，`--check`／`--restore` 按文件各查一遍。

⚠️ 输出进临时文件 ＋ 超时 `taskkill /F /T`；`Total == 0` 一律当**没测到**。
范围是**三个类**各跑一次：`RunCodePreExecuteTests`（六条，本片新增）＋ `PtcRunBridgeTests`
（§216 的十六条）＋ `ToolRuntimeStagedTests`（§209 的分段调度，pre-execute 的旧家）。
后两个类不是目标，它们的作用是让"改了一处、别处也红"看得见——**同一个因**要在表里写明。

每条都先问过"两种写法在哪些输入上分岔"：
- M1／M2 是同一句话的两个落点（桥交给执行身份的声明 vs 执行身份自己造的时候转发）；
- M3 把"绑定时读"换成"派发时读"——这是本片最核心的一条，只有并发两条运行才分得开；
- M4 把"管线失败跳过 post-execute"改成"仍要过"；
- M5 把取消折成拒绝、M6 把拒绝的身份丢掉、M7 把日志里的 reason 丢掉；
- M8 去掉投影时的 detach（参数树与工具声明共享容器）。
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
    "Dsh.Tools.Tests.RunCodePreExecuteTests",
    "Dsh.Tools.Tests.PtcRunBridgeTests",
    "Dsh.Tools.Tests.ToolRuntimeStagedTests",
]

MUTATIONS = [
    (
        "M1",
        "bridge",
        "桥不把声明交给内层派发（`exec.schema` 永远是 null）",
        """            Parent: _outer.Execution.Token,
            Schema: schema);""",
        """            Parent: _outer.Execution.Token,
            Schema: null);""",
        "KeepsEachConcurrentRunBoundToItsOwnImmutableSchemaSnapshot",
    ),
    (
        "M2",
        "tools",
        "执行身份造出来的时候丢掉声明（输入上有、执行上没有）",
        """            input.Parent,
            input.Schema);""",
        """            input.Parent);""",
        "KeepsEachConcurrentRunBoundToItsOwnImmutableSchemaSnapshot",
    ),
    (
        "M3",
        "bridge",
        "声明改成**派发时**读注册表（绑定期的快照被绕过）",
        """            Schema: schema);""",
        """            Schema: _registry.Schemas(_outer.Execution.Agent).First(candidate => candidate.Name == name));""",
        "KeepsEachConcurrentRunBoundToItsOwnImmutableSchemaSnapshot",
    ),
    (
        "M4",
        "tools",
        "`pre-execute` 抛错之后仍然过 `post-execute`（管线失败被当成派发结论）",
        """            return new ScheduledStep(StepKind.FinalResult, run, ToolOutcomes.Failure(error));""",
        """            return new ScheduledStep(StepKind.PostResult, run, ToolOutcomes.Failure(error));""",
        "SettlesTheSubCallWhenAPreExecuteListenerThrows",
    ),
    (
        "M5",
        "tools",
        "取消折成一条策略拒绝（文案与错误身份两处同时变）",
        """                case PreToolDecision.Cancel:
                    return new ScheduledStep(StepKind.PostResult, run, ToolOutcomes.AbortedBeforeDispatch());""",
        """                case PreToolDecision.Cancel:
                    return new ScheduledStep(StepKind.PostResult, run, ToolOutcomes.Materialize(ToolOutcomes.Failure("cancelled")));""",
        "MapsAPreExecuteCancellationToTheCanonicalBindingRejection",
    ),
    (
        "M6",
        "tools",
        "拒绝丢掉了结构化身份（`info` 不进失败结果）",
        """                        ToolOutcomes.Materialize(ToolOutcomes.Failure(deny.Reason, deny.Info)));""",
        """                        ToolOutcomes.Materialize(ToolOutcomes.Failure(deny.Reason)));""",
        "DeliversAPreExecuteDenyAsABindingRejection",
    ),
    (
        "M7",
        "bridge",
        "日志里的 `reason` 被丢掉（`{name, code}` 两格）",
        """        if (info.Reason is { } reason)
        {
            json["reason"] = reason;
        }

""",
        "",
        "DeliversAPreExecuteDenyAsABindingRejection",
    ),
    (
        "M8",
        "tools",
        "投影时不 detach（绑定快照与工具声明共享参数容器）",
        """            schemas.Add(SchemaOf(definition, detach: true));""",
        """            schemas.Add(SchemaOf(definition, detach: false));""",
        "KeepsTheBoundSnapshotDetachedFromTheToolDeclaration",
    ),
]

# `--only M3,M4` 只跑指定的几条（改完一条变异之后补跑用）。
ONLY = [part.strip() for part in
        (sys.argv[sys.argv.index("--only") + 1].split(",") if "--only" in sys.argv else [])]


LOG = Path(__file__).resolve().parent / ".mut_run_code_pre_execute.log"
PRISTINE_DIR = Path(__file__).resolve().parent / ".mut_run_code_pre_execute.pristine"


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
    out_path = LOG.parent / ".mut_run_code_pre_execute.out"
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
            hits = originals[row[1]].count(row[3])
            print(f"  {row[0]}（{row[1]}）: 命中 {hits} 次")
            bad += 0 if hits == 1 else 1
        return 0 if bad == 0 else 3

    # 起始必须**原始**：上一片被强杀把变异留在盘上的事真的发生过。
    offenders = [row[0] for row in MUTATIONS if originals[row[1]].count(row[3]) != 1]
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
            if original.count(old) != 1:
                log(f"{number}: 片段命中 {original.count(old)} 次 ⇒ 作废")
                verdicts.append((number, "BAD-PATTERN", expected))
                continue
            source.write_text(original.replace(old, new), encoding="utf-8")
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
        log(f"没牙齿的：{greens}（必须在 §218 的缺口表里写清为什么）")
    if hangs:
        log(f"挂住的：{hangs}（记 TIMEOUT，**不计覆盖**）")
    targets = len({row[5] for row in MUTATIONS if not ONLY or row[0] in ONLY})
    log(f"落点（去重后的判据名）：{targets} 条")
    expected_count = len([row for row in MUTATIONS if not ONLY or row[0] in ONLY])
    return 0 if reds == expected_count else 4


if __name__ == "__main__":
    sys.exit(main())
