"""§150 的变异测试（`src/Dsh.Boot.AppBoot/FailLoud.cs`）。模板照 §149 那份，硬要求原样保留：

  1. 先建 pristine 并**校验基线全绿**——否则"红"可能来自上一轮残留；
  2. 还原用**整文件复制**（不是反向替换）＋ `os.utime`——`copy2` 会保留旧 mtime，
     `.cs` 比 `bin/` 旧 → MSBuild 跳过编译 → "还原后仍红"其实跑的是上次变异的二进制；
  3. 片段出现次数 ≠ 1 记 INVALID——不许当成"变异没引起红灯"；
  4. **`run_all()` 先 `rmtree(PRISTINE)` 再 `snapshot()`**（§145 的返工：旧快照会吃掉这一轮的新代码）。

十五条各打一条通道：

  M1      闩去掉（后来的失败也报）
  M2      卸载动作空转（什么都不摘）
  M3      先退出再跑释放
  M4      释放钩子的异常不吞
  M5      不等释放（超时被绕过）
  M6      超时量级错（2000 → 500）
  M7      两条事件的标签互换
  M8      字符串不加单引号
  M9      不印可枚举属性
  M10     不印原因链
  M11     不印栈
  M12     描述不了时不让路（直接抛）
  M13     退出码写成 0
  M14     省略进程面时不接真进程
  M15     链接目标的解析退回 `Path.Join`（§150 里那条"一直自跳、真跑起来就红"的缺陷）

三条这一片自己的注意事项：

  - **M3 制造的是"退出过早"，不是"退不出"**：§188 把两条"等释放"用例的夹具从 `Task.Yield`
    换成闸门之后，那句 `Assert.Empty(proc.Exits)` 成了**确定成立**的前置（闸关着时退出不许
    兑现），于是 M3 红在**这一句**上——命中 5 条，与 §150 记的一致；变的只是红在哪一行的落点
    （旧夹具下只能红在紧接着的 `Assert.Equal(["released"], order)`，因为那时"退出已兑现"
    是常态、判不出来）。⚠️ **旧夹具下那句断言永远不成立**：触发那一次调用本身要 ~9 ms
    （首调 JIT ＋ 拼诊断行），而 `Task.Yield` 的续体只要一次线程池跳（~0.7 ms，落在那儿）⇒
    释放必然在 `Rejection` 返回**之前**跑完——这就是第 63 次报数里 AppBoot 报 397/2 的全部
    原因（实现一个字没动，见 §188）。`Assert.Empty` 之后那句 `order` 在 M3 下**不会被执行**
    （断言当场终止），别把它算成第二处命中。
  - **M4 的红是"退不出"**：释放钩子的异常一路冒到 `ExitAfterReleaseAsync`，`Exit(1)` 那句
    永远到不了，用例卡在 `WaitForAsync` 上返回 false。这不是挂住，是一条带原因的失败。
  - **M5/M6 都要靠时间判**：这条片里唯一"用时间钉常量"的地方就是
    `ExitsWithoutWaitingWhenAReleaseHookNeverSettles`，所以它真的等 2 秒（见该用例的注释）。

一次返工：**M10 第一版编译不过**（`CS8604`）。它把条件写成
`error.InnerException is not null && error.InnerException is null`，可空流分析于是认定
下一行的 `DescribeException(error.InnerException)` 拿到的是 null。改成
`… && error.Data.Count < 0`（语义恒假、却不干扰流分析）后才既编译又变红。
编译不过既不是红也不是绿——这是"变异本身也得能编译"的第 N 次（§147 M6 / §148 M13 同族）。
"""

import os
import re
import shutil
import subprocess
import sys
from pathlib import Path

REPO = Path(r"E:\GitHub\deepseek-harness-dotnet")
SRC = REPO / "src" / "Dsh.Boot.AppBoot"
TEST = REPO / "test" / "Dsh.Boot.AppBoot.Tests" / "Dsh.Boot.AppBoot.Tests.csproj"
FILTER = ""
PRISTINE = Path(r"C:\Users\geffz\AppData\Local\Temp\mut-failloud-pristine")
LOCK = PRISTINE.parent / "mut-failloud.lock"

FAIL = "FailLoud.cs"
LOADER = "ProfileLoader.cs"

MUTATIONS = [
    (
        "M1 闩去掉（后来的失败也报）",
        FAIL,
        "            if (Interlocked.Exchange(ref exiting, 1) == 1) return;\n",
        "            if (Interlocked.Exchange(ref exiting, 1) == -1) return;\n",
        ["ReportsOnlyTheFirstFailureAndKeepsHandlingLaterOnesDuringTheRelease"],
    ),
    (
        "M2 卸载动作空转",
        FAIL,
        "            target.Off(FailLoudEvent.UnhandledRejection, onRejection);\n"
        "            target.Off(FailLoudEvent.UncaughtException, onException);\n",
        "            _ = (onRejection, onException);\n",
        ["ReturnsAnUninstallerThatRemovesBothHandlers"],
    ),
    (
        "M3 先退出再跑释放",
        FAIL,
        "            _ = ExitAfterReleaseAsync(target, release);\n",
        "            target.Exit(1);\n"
        "            _ = ExitAfterReleaseAsync(target, release);\n",
        ["AwaitsTheReleaseHookBeforeExiting", "AwaitsTheReleaseHookForAnUncaughtException"],
    ),
    (
        "M4 释放钩子的异常不吞",
        FAIL,
        "        catch\n"
        "        {\n"
        "            // 见 ExitAfterReleaseAsync 的注释：这里的失败不影响结局。\n"
        "        }\n",
        "        catch (Exception error)\n"
        "        {\n"
        "            throw new InvalidOperationException(\"release failed\", error);\n"
        "        }\n",
        ["StillExitsWhenTheReleaseHookRejects"],
    ),
    (
        "M5 不等释放（超时被绕过）",
        FAIL,
        "        await Task.WhenAny(running, Task.Delay(ReleaseTimeoutMs)).ConfigureAwait(false);\n",
        "        await Task.Delay(0).ConfigureAwait(false);\n"
        "        _ = ReleaseTimeoutMs;\n",
        ["ExitsWithoutWaitingWhenAReleaseHookNeverSettles"],
    ),
    (
        "M6 超时量级错（2000 → 500）",
        FAIL,
        "        await Task.WhenAny(running, Task.Delay(ReleaseTimeoutMs)).ConfigureAwait(false);\n",
        "        await Task.WhenAny(running, Task.Delay(ReleaseTimeoutMs / 4)).ConfigureAwait(false);\n",
        ["ExitsWithoutWaitingWhenAReleaseHookNeverSettles"],
    ),
    (
        "M7 两条事件的标签互换",
        FAIL,
        "        Action<object?> onException = error => Report(error, UncaughtLabel);\n",
        "        Action<object?> onException = error => Report(error, LoadFailureLabel);\n",
        ["TurnsAnUncaughtExceptionIntoALabelledDiagnosticWithItsEnumerableProperties"],
    ),
    (
        "M8 字符串不加单引号",
        FAIL,
        "            case string text:\n                return Quote(text);\n",
        "            case string text:\n                return text;\n",
        ["RendersTheScalarShapesTheDiagnosticNeeds"],
    ),
    (
        "M9 不印可枚举属性",
        FAIL,
        "        if (error.Data.Count > 0)\n",
        "        if (error.Data.Count < 0)\n",
        ["TurnsAnUncaughtExceptionIntoALabelledDiagnosticWithItsEnumerableProperties"],
    ),
    (
        "M10 不印原因链",
        FAIL,
        "        if (error.InnerException is not null)\n",
        "        if (error.InnerException is not null && error.Data.Count < 0)\n",
        ["IncludesTheCauseChainInTheDiagnostic"],
    ),
    (
        "M11 不印栈",
        FAIL,
        "        if (!string.IsNullOrEmpty(error.StackTrace))\n",
        "        if (!string.IsNullOrEmpty(error.StackTrace) && error.StackTrace.Length < 0)\n",
        ["WritesOneLabelledLineWithTheStackAndExitsOneOnARejection"],
    ),
    (
        "M12 描述不了时不让路（直接抛）",
        FAIL,
        "        catch (NotSupportedException)\n",
        "        catch (NotSupportedException) when (error is string && error is not string)\n",
        ["AdmitsWhenItCannotDescribeTheValue"],
    ),
    (
        "M13 退出码写成 0",
        FAIL,
        "            ObserveOnly(running);\n"
        "\n"
        "        target.Exit(1);\n",
        "            ObserveOnly(running);\n"
        "\n"
        "        target.Exit(0);\n",
        ["AwaitsTheReleaseHookBeforeExiting"],
    ),
    (
        "M14 省略进程面时不接真进程",
        FAIL,
        "        var target = proc ?? FailLoudProcess.CreateSystem();\n",
        "        var target = proc!;\n",
        ["ReturnsAnUninstallerThatRemovesBothHandlers"],
    ),
    (
        # 这一条不是 FailLoud 的，是同一轮里那条"链接一直自跳、真跑起来就红"的缺陷：
        # 把 §150 修好的解析改回 `Path.Join`（绝对目标会被拼成垃圾）。放在这个脚本里
        # 是因为它和这一片同时进来，且需要同一个工程的可运行状态。
        "M15 链接目标的解析退回 Path.Join",
        LOADER,
        "        Path.GetFullPath(target, Path.GetDirectoryName(link) ?? \".\");\n",
        "        Path.GetFullPath(Path.Join(Path.GetDirectoryName(link) ?? \".\", target));\n",
        ["ResolvesAnAbsoluteLinkTargetToItself"],
    ),
]


def run(cmd, timeout=None):
    try:
        done = subprocess.run(
            cmd,
            cwd=str(REPO),
            capture_output=True,
            text=True,
            encoding="utf-8",
            errors="replace",
            timeout=timeout,
        )
    except subprocess.TimeoutExpired:
        for image in ("Dsh.Boot.AppBoot.Tests.exe", "testhost.exe"):
            subprocess.run(["taskkill", "/F", "/IM", image], capture_output=True)
        return 124, f"<timeout after {timeout}s>"
    return done.returncode, (done.stdout or "") + (done.stderr or "")


def snapshot():
    for path in SRC.glob("*.cs"):
        shutil.copy2(path, PRISTINE / path.name)


def restore():
    for path in PRISTINE.glob("*.cs"):
        target = SRC / path.name
        shutil.copyfile(path, target)
        os.utime(target, None)


def failed_tests(output):
    names = []
    for line in output.splitlines():
        stripped = line.strip()
        if stripped.startswith("失败 ") and "AppBoot.Tests" in stripped:
            names.append(stripped.split()[1].split("(")[0])
    return sorted(set(names))


def summary(output):
    for line in output.splitlines():
        if line.startswith("已通过!") or line.startswith("失败!"):
            return line.strip()
    return "<no summary line>"


def build():
    return run(["dotnet", "build", str(TEST), "--nologo"])


def test():
    # 整个工程跑（不是 `--filter`）：M15 打的是 `ProfileLoader.cs`，它的判据在另一个测试类里。
    return run(["dotnet", "test", str(TEST), "--no-build", "--nologo"], timeout=300)


def main():
    try:
        handle = os.open(str(LOCK), os.O_CREAT | os.O_EXCL | os.O_WRONLY)
    except FileExistsError:
        print(f"ANOTHER RUN IN PROGRESS (lock: {LOCK}) -- 删掉锁文件再跑", flush=True)
        return 5

    os.write(handle, str(os.getpid()).encode("ascii"))
    os.close(handle)
    try:
        return run_all()
    finally:
        LOCK.unlink(missing_ok=True)


def run_all():
    for image in ("Dsh.Boot.AppBoot.Tests.exe", "testhost.exe"):
        subprocess.run(["taskkill", "/F", "/IM", image], capture_output=True)
    subprocess.run(["dotnet", "build-server", "shutdown"], capture_output=True)

    if PRISTINE.exists():
        shutil.rmtree(PRISTINE)
    PRISTINE.mkdir(parents=True)
    snapshot()
    print(f"pristine snapshot: {len(list(PRISTINE.glob('*.cs')))} files", flush=True)

    code, out = build()
    if code != 0 or "error" in out:
        print("BASELINE BUILD FAILED -- aborting", flush=True)
        print(out[-3000:], flush=True)
        return 3

    code, out = test()
    base = summary(out)
    print(f"BASELINE TEST: {base}", flush=True)
    match = re.search(r"失败:\s*(\d+)", base)
    if code != 0 or match is None or int(match.group(1)) != 0:
        print("BASELINE IS RED -- aborting", flush=True)
        print(out[-3000:], flush=True)
        return 4

    verdicts = []
    for label, filename, old, new, expected in MUTATIONS:
        restore()
        target = SRC / filename
        text = target.read_text(encoding="utf-8")

        if text.count(old) != 1:
            print(f"{label}: INVALID -- fragment occurs {text.count(old)} times", flush=True)
            verdicts.append((label, "INVALID", []))
            continue

        target.write_text(text.replace(old, new, 1), encoding="utf-8")

        code, out = build()
        if code != 0 or "error" in out:
            errors = [line.strip() for line in out.splitlines() if "error" in line]
            print(f"{label}: BUILD FAILED -- {errors[:2]}", flush=True)
            verdicts.append((label, "BUILD-FAILED", []))
            continue

        code, out = test()
        if code == 124:
            print(f"{label}: TIMEOUT -- 某条用例挂住了（不是红灯，也不是绿）", flush=True)
            verdicts.append((label, "TIMEOUT", []))
            continue

        reds = failed_tests(out)
        state = "RED" if code != 0 or reds else "GREEN"
        landed = [name for name in expected if any(name in red for red in reds)]
        print(f"{label}: {state} | failed={reds} | expected-hit={landed}", flush=True)
        verdicts.append((label, state, reds))

    restore()
    code, _ = build()
    print(f"RESTORE BUILD: {'ok' if code == 0 else 'FAILED'}", flush=True)
    code, out = test()
    print(f"RESTORE TEST: {summary(out)}", flush=True)

    print("\n===== VERDICT TABLE =====", flush=True)
    for label, state, reds in verdicts:
        print(f"{state:12s} {label} -> {reds}", flush=True)

    missed = [label for label, state, _ in verdicts if state != "RED"]
    print(f"\nNOT-RED: {missed if missed else 'none'}", flush=True)
    return 0


if __name__ == "__main__":
    sys.exit(main())
