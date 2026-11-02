"""B3.9h 收尾片（§217：把 `PtcCalls` 接进 `run_code`）的变异：9 条，每条必须让指定判据变红。

用法：python porting/scripts/mut_run_code_calls.py [--check] [--restore]

纪律（与前两个变异脚本同）：变异必须能编译；还原后**强制重建**；起始必须**原始**。
与 `mut_ptc_run_bridge.py` 的区别只有一个：**落点是两个文件**
（`src/Dsh.Tools/ToolRuntime.cs` 与 `src/Dsh.Tools/PtcCalls.cs`），所以每条变异自己带文件名，
`--check` 与 `--restore` 也按文件各查一遍。

⚠️ 两条纪律是上一片用 19 分钟挂死换来的，这一片照抄：输出进临时文件 ＋ 超时 `taskkill /F /T`；
`Total == 0` 一律当**没测到**。范围是**两个类**各跑一次（`RunCodeCallsTests` 十条 ＋
`RunCodeBridgeTests` 八条）：M1／M8 会把 `RunCodeBridgeTests` 里的"策略读两次"与"会话接缝"
一起打红，那是**同一个因**，不是越界。

每条都先问过"两种写法在哪些输入上分岔"：
- M1 把合成信号换回外层信号（于是"换模式"到不了程序、审批、目录）；
- M2／M3 各自只切一路（审批、目录），用来证明 M1 的四条不是"一条判据判了四遍"；
- M4 删掉"等前驱"，M9 把 `mode()` 提到等待之前——两个都是**顺序**上的错，落点不同；
- M5 去掉会话过滤、M6 把模式比较写反、M7 只留策略那一路、M8 把缺失接缝降级成兜底会话。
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
    "calls": REPO / "src" / "Dsh.Tools" / "PtcCalls.cs",
}

SUITE = [
    "Dsh.Tools.Tests.RunCodeCallsTests",
    "Dsh.Tools.Tests.RunCodeBridgeTests",
]

WAIT_LOOP = """        while (true)
        {
            var pending = CanceledPredecessors(sessionId);
            if (pending.Count == 0)
            {
                break;
            }

            await Task.WhenAll(pending).ConfigureAwait(false);
        }

"""

ADMIT_BLOCK = """        while (true)
        {
            var pending = CanceledPredecessors(sessionId);
            if (pending.Count == 0)
            {
                break;
            }

            await Task.WhenAll(pending).ConfigureAwait(false);
        }

        signal.ThrowIfAborted();
        if (_disposed)
        {
            throw new InvalidOperationException(DisposedMessage);
        }

        var controller = new AbortController();
        var done = new TaskCompletionSource();
        var call = new Call(mode(), controller, done.Task);"""

ADMIT_HOISTED = """        var admission = mode();

        while (true)
        {
            var pending = CanceledPredecessors(sessionId);
            if (pending.Count == 0)
            {
                break;
            }

            await Task.WhenAll(pending).ConfigureAwait(false);
        }

        signal.ThrowIfAborted();
        if (_disposed)
        {
            throw new InvalidOperationException(DisposedMessage);
        }

        var controller = new AbortController();
        var done = new TaskCompletionSource();
        var call = new Call(admission, controller, done.Task);"""

MUTATIONS = [
    (
        "M1",
        "tools",
        "交给 run 的信号是外层那条（换模式到不了程序、审批、目录）",
        """                signal => RunProgramAsync(args, run, execution, runtime, signal)).ConfigureAwait(false);""",
        """                signal => RunProgramAsync(args, run, execution, runtime, CallSignal(execution))).ConfigureAwait(false);""",
        "CancelsTheRunningProgramWhenTheSandboxModeChanges",
    ),
    (
        "M2",
        "tools",
        "审批挂在外层信号上（换模式放不过一次等批准的调用）",
        """                    Signal = callSignal,""",
        """                    Signal = CallSignal(execution),""",
        "CancelsAnOutstandingApprovalWithoutLaunchingTheProgram",
    ),
    (
        "M3",
        "tools",
        "目录查询挂在外层信号上",
        """            ? await ResolveWorkingDirectory(agent, callSignal).ConfigureAwait(false)""",
        """            ? await ResolveWorkingDirectory(agent, CallSignal(execution)).ConfigureAwait(false)""",
        "CancelsTheWorkingDirectoryLookupWhenTheSandboxModeChanges",
    ),
    (
        "M4",
        "calls",
        "准入不等被取消的前驱结算（两次调用因此重叠）",
        WAIT_LOOP,
        "",
        "WaitsForTheCanceledPredecessorToFinishCleaningUpBeforeAdmittingTheNext",
    ),
    (
        "M5",
        "calls",
        "策略变更不看会话（别的会话改模式也取消这一条）",
        """        if (!_calls.TryGetValue(session.Id, out var calls))
        {
            return null;
        }""",
        """        var calls = _calls.Values.SelectMany(static set => set).ToArray();""",
        "IgnoresAModeChangeInAnotherSession",
    ),
    (
        "M6",
        "calls",
        "模式比较写反（同值才取消）",
        """            if (call.Mode != change.Mode)""",
        """            if (call.Mode == change.Mode)""",
        "KeepsTheProgramRunningWhenTheModeIsSetToTheSameValue",
    ),
    (
        "M7",
        "calls",
        "合成信号只留策略那一路（调用方中止到不了程序）",
        """        using var linked = AbortSignal.Any(signal, controller.Signal);""",
        """        using var linked = AbortSignal.Any(controller.Signal, controller.Signal);""",
        "ReachesTheProgramWhenTheCallerAbortsMidRun",
    ),
    (
        "M8",
        "tools",
        "取不到会话就造一个兜底会话（静默地登记到别处）",
        """            : throw new InvalidOperationException("dsh-tools: run_code with an Agent requires agentSession");""",
        """            : Session.Create(new SessionId("fallback"));""",
        "RefusesAnAgentOwnedProgramWithoutASessionSeam",
    ),
    (
        "M9",
        "calls",
        "模式在**等前驱之前**读（排队期间收窄的变更被穿过去）",
        ADMIT_BLOCK,
        ADMIT_HOISTED,
        "ReadsTheModeOnlyAfterThePredecessorHasSettled",
    ),
]

# `--only M9` 只跑指定的几条（改完一条变异之后补跑用；省掉八条无关的重跑）。
ONLY = [part.strip() for part in
        (sys.argv[sys.argv.index("--only") + 1].split(",") if "--only" in sys.argv else [])]


LOG = Path(__file__).resolve().parent / ".mut_run_code_calls.log"
PRISTINE_DIR = Path(__file__).resolve().parent / ".mut_run_code_calls.pristine"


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
    out_path = LOG.parent / ".mut_run_code_calls.out"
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
    """跑 `SUITE` 里那两个类，逐类都要 `Total > 0`。"""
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

    # 起始必须**原始**：上一片被强杀把变异留在盘上的事真的发生过（M6 ＋ M13 同时残留）。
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
    log(f"\n===== 第 {started} 轮（两个类：{' + '.join(SUITE)}，超时 180 秒/类）=====")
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
        log(f"没牙齿的：{greens}（必须在 §217 的缺口表里写清为什么）")
    if hangs:
        log(f"挂住的：{hangs}（记 TIMEOUT，**不计覆盖**）")
    targets = len({row[5] for row in MUTATIONS if not ONLY or row[0] in ONLY})
    log(f"落点（去重后的判据名）：{targets} 条")
    expected_count = len([row for row in MUTATIONS if not ONLY or row[0] in ONLY])
    return 0 if reds == expected_count else 4


if __name__ == "__main__":
    sys.exit(main())
