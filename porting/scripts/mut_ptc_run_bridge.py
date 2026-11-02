"""B3.9h 第三片（run_code 派发桥本体）的变异：16 条，每条必须让指定判据变红。

用法：python porting/scripts/mut_ptc_run_bridge.py [--check]

纪律（与 `mut_run_code_bridge.py` 同）：变异必须能编译；还原后**强制重建**。
⚠️ 变异只能落在 `src/Dsh.Tools/PtcRunBridge.cs`，别去改测试。

**第一轮踩的三个坑，都写进代码里了**：
1. **范围必须覆盖每一条目标判据。** 原先 `-class PtcRunBridgeTests` 让 M3／M5／M6 假绿——它们打的是
   `RunCodeBridgeTests` 里的判据，那三条**根本没被执行**。现在是 `SUITE` 里两个类各跑一次，
   并且逐类断言 `Total > 0`。
2. **超时要能杀进程树。** Windows 上 `shell=True` ＋ `capture_output=True` 的超时只杀 cmd，
   孙进程仍握着管道 ⇒ `communicate()` 永远等不到 EOF（这一轮真的挂死 19 分钟）。现在输出进临时
   文件、超时 `taskkill /F /T`，超时记 `TIMEOUT`——**挂住不计覆盖**。
3. **别为了"范围大"跑整个工程。** 试过，但**一条桥判据变红之后整份跑就再也出不来**（M4 失败
   后挂住）——那是测试卫生问题，不该让变异脚本背。两个类各约 1 秒，够了。
4. **日志要落文件。** `... | tail -50` 起后台的话，挂住那一轮之后的进度全丢（第一轮只捞回 M1–M10）。

每条都先问过"两种写法在哪些输入上分岔"：
- M1 把分类器恒判并行（互斥调用因此会重叠）；
- M2/M5/M6/M7/M9/M10/M11/M15/M16 是"改一格让一个观察面变样"；
- M3 是唯一一条**反向**变异（把 `!=` 写成 `==`），它打的是"升级后不复用旧环境"那一格；
- M12/M13/M14 打的是"收敛"与"落盘"两个不同的面。
"""

import subprocess
import sys
import time
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SRC = REPO / "src" / "Dsh.Tools" / "PtcRunBridge.cs"
TEST_DIR = REPO / "test" / "Dsh.Tools.Tests"
PROJECT = TEST_DIR / "Dsh.Tools.Tests.csproj"
EXE = TEST_DIR / "bin" / "Debug" / "net11.0" / "Dsh.Tools.Tests.exe"

# 16 条变异的落点全在这两个类里：桥本体 15 条 ＋ `KeepsTheStandingPolicyRoot…`（M3／M5／M6）。
SUITE = [
    "Dsh.Tools.Tests.PtcRunBridgeTests",
    "Dsh.Tools.Tests.RunCodeBridgeTests",
]

MUTATIONS = [
    (
        "M1",
        "分类器恒判并行（互斥调用因此会重叠）",
        """        internal ToolExecutionMode Classify() => bridge._registry.ExecutionMode(input);""",
        """        internal ToolExecutionMode Classify() => ToolExecutionMode.Parallel;""",
        "SerializesConcurrentDispatchesInSubmissionOrder",
    ),
    (
        "M2",
        "程序永远拿到 null（成功值不换向）",
        """            var value = parts.IsError ? null : JsonNodes.To(parts.Value);""",
        """            System.Text.Json.Nodes.JsonNode? value = null;""",
        "BridgesTheCallsAndLogsOneEventPerDispatch",
    ),
    (
        "M3",
        "把`模式变了`判反（升级后照旧复用旧环境）",
        """        var escalated = (_policy?.Mode) != (_standingPolicy?.Mode);""",
        """        var escalated = (_policy?.Mode) == (_standingPolicy?.Mode);""",
        "KeepsTheStandingPolicyRootWhenTheEscalationIsApproved",
    ),
    (
        "M4",
        "失败文本丢掉`Captured output`那一段",
        """        var logsText = result.Logs.Count > 0
            ? $"\\nCaptured output:\\n{string.Join("\\n", result.Logs)}"
            : string.Empty;""",
        """        var logsText = string.Empty;""",
        "ConvertsAFailedRunIntoTheStructuredFailureText",
    ),
    (
        "M5",
        "不把工作目录交给运行时",
        """            Cwd: _cwd,""",
        """            Cwd: null,""",
        "KeepsTheStandingPolicyRootWhenTheEscalationIsApproved",
    ),
    (
        "M6",
        "把**常驻**策略交给运行时（升级被吞掉）",
        """            SandboxPolicy: _policy,""",
        """            SandboxPolicy: _standingPolicy,""",
        "KeepsTheStandingPolicyRootWhenTheEscalationIsApproved",
    ),
    (
        "M7",
        "不写 tool/ptc-dispatch 记录",
        """        Append("tool/ptc-dispatch", data);""",
        """        _ = data;""",
        "BridgesTheCallsAndLogsOneEventPerDispatch",
    ),
    (
        "M8",
        "不透传嵌套的终局结论",
        """            if (parts.ConcludesTurn)
            {
                bridge._outer.ConcludeTurn();
            }
""",
        "",
        "ForwardsANestedTerminalConclusionOntoTheRunResult",
    ),
    (
        "M9",
        "把图像内容延迟的条件写反（只有失败才延迟）",
        """            if (!parts.IsError && parts.Content.Any(static block => block is ImageBlock))""",
        """            if (parts.IsError && parts.Content.Any(static block => block is ImageBlock))""",
        "DefersImageBearingFinalContentOntoTheOuterResult",
    ),
    (
        "M10",
        "不把子调用的附加上下文转运到外层",
        """            foreach (var context in parts.Contexts ?? [])
            {
                bridge._outer.DeferContext(context);
            }
""",
        """            foreach (var context in Array.Empty<UserMessage>())
            {
                _ = context;
            }
""",
        "DefersSubCallAdditionalContextsOntoTheOuterResult",
    ),
    (
        "M11",
        "嵌套派发不带父令牌",
        """            Parent: _outer.Execution.Token);""",
        """            Parent: null);""",
        "ExposesAnOpaqueParentTokenToNestedDispatches",
    ),
    (
        "M12",
        "收敛不驱驱动道（只等 settle 记录）",
        """        await DriveAsync().ConfigureAwait(false);

        while (_logWork.Count > 0)""",
        """        while (_logWork.Count > 0)""",
        "ReachesQuiescenceWhenTheRuntimeRejectsAfterStartingADispatch",
    ),
    (
        "M13",
        "结算时不中止 run 自己的信号（在飞的子派发被孤儿化）",
        """            _runController.Abort(new InvalidOperationException("run_code settled"));
            await DrainAsync().ConfigureAwait(false);""",
        """            await DrainAsync().ConfigureAwait(false);""",
        "ReachesQuiescenceWhenTheRuntimeRejectsAfterStartingADispatch",
    ),
    (
        "M14",
        "派发日志瀑布收到的是空内容",
        """            parts.Content,
            _outer.Execution.Agent)).ConfigureAwait(false);""",
        """            [],
            _outer.Execution.Agent)).ConfigureAwait(false);""",
        "ContainsAThrowingDispatchLogListener",
    ),
    (
        "M15",
        "不把 run_code 自己从程序可见集里排掉",
        """            if (string.Equals(schema.Name, ToolRuntime.RunCodeName, StringComparison.Ordinal))
            {
                continue;
            }
""",
        "",
        "OmitsRunCodeFromTheProgramBindings",
    ),
    (
        "M16",
        "派发与日志共用一份参数快照",
        """        var dispatched = Norm(rawArgs);
        var logged = Norm(rawArgs);""",
        """        var dispatched = Norm(rawArgs);
        var logged = dispatched;""",
        "DispatchesAndLogsIndependentArgumentSnapshots",
    ),
]


LOG = Path(__file__).resolve().parent / ".mut_ptc_run_bridge.log"
PRISTINE = Path(__file__).resolve().parent / ".mut_ptc_run_bridge.pristine.cs"


def log(text=""):
    """进度同时进 stdout 与日志文件。

    ⚠️ 第一轮是 `... | tail -50` 起的，结果跑了 23 分钟只在最后吐了 10 行（M11 挂住之后剩下的
    全丢）。**带管道的后台跑法等于没有日志**：tail 只在进程结束时才输出，而挂住的那一轮不会结束。
    """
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


def run_class(klass, timeout=120):
    """跑一个类，超时按**进程树**杀干净。返回 (total, failed, red_lines, hung)。"""
    out_path = LOG.parent / ".mut_ptc_run_bridge.out"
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


def run_suite(timeout=120):
    """跑 `SUITE` 里那两个类，逐类都要 `Total > 0`。

    <para>
    三个坑都在这一轮踩过：① 原先只跑 `PtcRunBridgeTests`，于是 M3／M5／M6 打的是
    `RunCodeBridgeTests` 里的判据、**根本没被执行** ⇒ 假绿；② 改成跑**整个工程**之后，
    一条桥判据变红就会让整份跑再也出不来（M4 失败后挂住）——那是测试卫生问题，不该由
    变异脚本承担；③ 原先 `subprocess.run(..., capture_output=True, timeout=…)` 在 Windows 上
    **杀不掉**测试进程（`shell=True` 只杀 cmd，孙进程仍握着管道）⇒ `communicate()` 永远等不到
    EOF，脚本挂死 19 分钟。所以现在是"**两个类各跑一次 ＋ 输出进临时文件 ＋ 超时 `taskkill /F /T`**"。
    </para>
    <para>
    `Total == 0` 一律当**没测到**（§212：`-class` 传错名字时 xunit 一条都不选，而"没有失败"
    会被读成 GREEN）。
    </para>
    """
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
    original = SRC.read_text(encoding="utf-8")
    if "--check" in sys.argv:
        bad = 0
        for row in MUTATIONS:
            hits = original.count(row[2])
            print(f"  {row[0]}: 命中 {hits} 次")
            bad += 0 if hits == 1 else 1
        return 0 if bad == 0 else 3

    # 起始必须**原始**：上一轮被强杀会把变异留在盘上，而那之后所有结论都是对着变异体算的。
    # 这一片真的撞过（M6 ＋ M13 同时残留，M6 的下一轮直接报"片段命中 0 次"）。
    offenders = [row[0] for row in MUTATIONS if original.count(row[2]) != 1]
    if "--restore" in sys.argv:
        if not PRISTINE.exists():
            log("没有 pristine 副本，无法还原")
            return 7
        SRC.write_text(PRISTINE.read_text(encoding="utf-8"), encoding="utf-8")
        log("已从 pristine 副本还原 src/Dsh.Tools/PtcRunBridge.cs")
        return 0
    if offenders:
        log(f"源码不是原始状态（{offenders}）：先跑 `--restore`，别在这一份上算变异")
        return 6
    PRISTINE.write_text(original, encoding="utf-8")

    verdicts = []
    started = time.strftime("%H:%M:%S")
    log(f"\n===== 第 {started} 轮（两个类：{' + '.join(SUITE)}，超时 120 秒/类）=====")
    try:
        for number, what, old, new, expected in MUTATIONS:
            if original.count(old) != 1:
                log(f"{number}: 片段命中 {original.count(old)} 次 ⇒ 作废")
                verdicts.append((number, "BAD-PATTERN"))
                continue
            SRC.write_text(original.replace(old, new), encoding="utf-8")
            if not build():
                verdicts.append((number, "BUILD-FAIL"))
                SRC.write_text(original, encoding="utf-8")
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
            verdicts.append((number, verdict))
            SRC.write_text(original, encoding="utf-8")
    finally:
        SRC.write_text(original, encoding="utf-8")
        if not build():
            log("‼️ 还原后的重建失败")
            return 5

    log("\n===== 变异表 =====")
    for number, verdict in verdicts:
        log(f"{number}: {verdict}")
    reds = sum(1 for _, v in verdicts if v.startswith("RED"))
    greens = [number for number, v in verdicts if v == "GREEN"]
    hangs = [number for number, v in verdicts if v == "TIMEOUT"]
    log(f"\n红 {reds} / 绿 {len(greens)} / 挂住 {len(hangs)} / 共 {len(verdicts)}")
    if greens:
        log(f"没牙齿的：{greens}（必须在 §216 的缺口表里写清为什么）")
    if hangs:
        log(f"挂住的：{hangs}（记 TIMEOUT，**不计覆盖**）")
    targets = len({row[4] for row in MUTATIONS})
    log(f"落点（去重后的判据名）：{targets} 条")
    return 0 if reds == len(MUTATIONS) else 4


if __name__ == "__main__":
    sys.exit(main())
