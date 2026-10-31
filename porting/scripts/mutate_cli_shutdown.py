"""§137 的变异测试（`src/Dsh.Cli`）。模板照 §135/§136 那两份，三条硬要求原样保留：

  1. 先建 pristine 并**校验基线全绿**——否则"红"可能来自上一轮残留；
  2. 还原用**整文件复制**（不是反向替换）＋ `os.utime`——`copy2` 会保留旧 mtime，
     `.cs` 比 `bin/` 旧 → MSBuild 跳过编译 → "还原后仍红"其实跑的是上次变异的二进制；
  3. 片段出现次数 ≠ 1 记 INVALID——不许当成"变异没引起红灯"。

十三条各打一条通道：
  M1–M3   `Interrupt` 的两条分支（已启动就强退 / 未启动就拆完再强退）与汇合
  M4     宽限期的长度（常量与默认参数是同一个数）
  M5     自然结束后撤掉宽限句柄
  M6     "已强退就不再自然结束"那道闸
  M7     "只强退一次"那道闸
  M8     拆除不在调用栈上跑
  M9     `pending` 必须在**排拆除之前**就落到字段上（重入汇合的唯一依据）
  M10    拆除失败 → 强退
  M11    信号起头的拆除完成后仍强退（而不是自然结束）
  M12    默认的"自然结束"写进程退出码
  M13    定时器回调捕获的退出码是起头那一次的

两条踩过的坑，都留在代码里：

  - **M9 第一版把脚本自己弄成了编译错误**：删掉 `_pending` 的赋值 → CS0649（字段从未赋值）
    → 十条里九条红、一条 BUILD-FAILED，而 BUILD-FAILED 不是"产品有保护"。
    改成两处替换（把赋值挪进延后调用的 lambda 末尾）才真的打在那条通道上。
  - **M9 第二版把脚本弄成了挂住**：第一版改成 `_pending = null` 时，
    `DrainsOnTheFirstSignal…` 里第三次 `ShutdownAsync` 拿到一个永远没人完成的任务 → 用例等到天荒地老。
    挂住既不是红也不是绿，还会让上一轮的变异留在工作树里（§135 栽过）。所以 `run()` 现在带
    `timeout=240` 并把这种结局单独记成 `TIMEOUT`，同时 `taskkill` 掉残留的 testhost。
  - **M9 第三版的第四轮被上一次长跑踩了**：上一轮卡在 M9（用例挂住），我只杀了它派生的
    `testhost` / `dotnet`，**python 进程没死**——kill 子进程不等于 kill 脚本。它继续往下跑
    M10–M13，而我同时手工还原 + 构建，两边竞写同一个 `src/Dsh.Cli` 与同一个 `bin/`，
    于是"基线红"看起来像产品 bug。所以现在：`main()` 先清残留进程并 `build-server shutdown`，
    再用 `O_CREAT|O_EXCL` 的单实例锁——**同一个工程目录不许有两个变异脚本同时跑**。
"""

import os
import re
import shutil
import subprocess
import sys
from pathlib import Path

REPO = Path(r"E:\GitHub\deepseek-harness-dotnet")
SRC = REPO / "src" / "Dsh.Cli"
TEST = REPO / "test" / "Dsh.Cli.Tests" / "Dsh.Cli.Tests.csproj"
PRISTINE = Path(r"C:\Users\geffz\AppData\Local\Temp\mut-cli-shutdown-pristine")
LOCK = PRISTINE.parent / "mut-cli-shutdown.lock"

SHUTDOWN = "ProcessShutdown.cs"

MUTATIONS = [
    (
        "M1 已启动时 interrupt 不强退",
        SHUTDOWN,
        "        if (started)\n"
        "        {\n"
        "            ForceExitOnce(code);\n"
        "            return;\n"
        "        }\n",
        "        if (started)\n"
        "        {\n"
        "            return;\n"
        "        }\n",
        [
            "LetsACtrlCForceANormalShutdownAlreadyStuckInDisposal",
            "DrainsOnTheFirstSignalAndForcesOnTheSecondSignal",
            "LetsASignalForceExitWhileNaturalCompletionDrainsRemainingHandles",
        ],
    ),
    (
        "M2 信号起头的拆除不再强退",
        SHUTDOWN,
        "        _ = Start(code, forceAfterDispose: true);\n",
        "        _ = Start(code, forceAfterDispose: false);\n",
        ["ForcesExitAfterDisposalStartedByASignal"],
    ),
    (
        "M3 重复调用不返回同一个任务",
        SHUTDOWN,
        "            if (_pending is not null) return _pending;\n",
        "            if (_pending is not null) return Task.CompletedTask;\n",
        ["CoalescesNormalShutdownCallsWithoutTreatingThemAsEscalation"],
    ),
    (
        "M4 宽限期常量改短",
        SHUTDOWN,
        "    public const int TimeoutMs = 5_000;\n",
        "    public const int TimeoutMs = 4_000;\n",
        ["ForcesExitWhenGracefulDisposalReachesItsBound"],
    ),
    (
        "M5 自然结束后不撤宽限句柄",
        SHUTDOWN,
        "            if (_completed || _forceExited) return;\n"
        "            _completed = true;\n"
        "            ClearTimeoutLocked();\n",
        "            if (_completed || _forceExited) return;\n"
        "            _completed = true;\n",
        ["CancellingTheGraceTimeoutPreventsALateForce"],
    ),
    (
        "M6 已强退仍允许自然结束",
        SHUTDOWN,
        "            if (_completed || _forceExited) return;\n",
        "            if (_completed) return;\n",
        [
            "LetsACtrlCForceANormalShutdownAlreadyStuckInDisposal",
            "ForcesExitWhenGracefulDisposalReachesItsBound",
        ],
    ),
    (
        "M7 强退不再只发生一次",
        SHUTDOWN,
        "            if (_forceExited) return;\n"
        "            _forceExited = true;\n",
        "            _forceExited = true;\n",
        ["DrainsOnTheFirstSignalAndForcesOnTheSecondSignal"],
    ),
    (
        "M8 拆除在调用栈上跑",
        SHUTDOWN,
        "        _schedule(() => { _ = DisposeThenFinishAsync(completion, code, forceAfterDispose); });\n",
        "        _ = DisposeThenFinishAsync(completion, code, forceAfterDispose);\n",
        [
            "DoesNotEnterDisposalUntilTheScheduledTurn",
            "DrainsOnTheFirstSignalAndForcesOnTheSecondSignal",
        ],
    ),
    (
        "M9 只把 pending 留到延后那一轮才赋值（重入无法汇合）",
        SHUTDOWN,
        (
            "            _pending = completion.Task;\n"
            "            pending = _pending;\n",
            "        _schedule(() => { _ = DisposeThenFinishAsync(completion, code, forceAfterDispose); });\n",
        ),
        (
            "            pending = completion.Task;\n",
            "        _schedule(() => { _ = DisposeThenFinishAsync(completion, code, forceAfterDispose); _pending = pending; });\n",
        ),
        [
            "AssignsTheSharedTaskBeforeDisposalCanReenter",
            "CoalescesNormalShutdownCallsWithoutTreatingThemAsEscalation",
        ],
    ),
    (
        "M10 拆除失败不强退",
        SHUTDOWN,
        "            ForceExitOnce(code);\n"
        "            completion.TrySetResult();\n"
        "            return;\n",
        "            completion.TrySetResult();\n"
        "            return;\n",
        ["ForcesExitWhenDisposalRejects", "ForcesExitWhenDisposalThrowsSynchronously"],
    ),
    (
        "M11 信号起头的拆除完成后当成自然结束",
        SHUTDOWN,
        "        if (forceAfterDispose) ForceExitOnce(code);\n"
        "        else CompleteOnce(code);\n",
        "        CompleteOnce(code);\n",
        ["ForcesExitAfterDisposalStartedByASignal"],
    ),
    (
        "M12 默认的收尾不写进程退出码",
        SHUTDOWN,
        "    private static void CompleteProcess(int code) => Environment.ExitCode = code;\n",
        "    private static void CompleteProcess(int code)\n"
        "    {\n"
        "        _ = code;\n"
        "    }\n",
        ["UsesTheProcessExitCodeForDefaultNormalCompletion"],
    ),
    (
        "M13 定时器回调捕获错码",
        SHUTDOWN,
        "            _timeout = _timer.Arm(TimeSpan.FromMilliseconds(_timeoutMs), () => ForceExitOnce(code));\n",
        "            _timeout = _timer.Arm(TimeSpan.FromMilliseconds(_timeoutMs), () => ForceExitOnce(0));\n",
        ["TheGraceTimeoutForcesWithTheCodeTheRunStartedWith"],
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
        # 变异把某条用例变成**永远等下去**时，重启 host 才算安全：
        # 否则下一轮构建会撞上还在跑的旧 host。
        # ⚠️ xunit v3 的测试工程**本身就是可执行文件**（`Dsh.Cli.Tests.exe`），
        # 不是 v2 时代的 `testhost.exe`——只杀 testhost 会留下锁着 `Dsh.Cli.dll` 的进程，
        # 下一轮构建报 MSB3027（"文件被 Dsh.Cli.Tests 锁定"），看起来像环境问题。
        for image in ("Dsh.Cli.Tests.exe", "testhost.exe"):
            subprocess.run(["taskkill", "/F", "/IM", image], capture_output=True)
        return 124, f"<timeout after {timeout}s>"
    return done.returncode, (done.stdout or "") + (done.stderr or "")


def pairs_of(old, new):
    olds = old if isinstance(old, tuple) else (old,)
    news = new if isinstance(new, tuple) else (new,)
    if len(olds) != len(news):
        raise SystemExit("mutation has mismatched edit counts")
    return list(zip(olds, news))


def snapshot():
    if PRISTINE.exists():
        for path in PRISTINE.glob("*.cs"):
            target = SRC / path.name
            if target.exists():
                shutil.copyfile(path, target)
                os.utime(target, None)
    else:
        PRISTINE.mkdir(parents=True)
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
        if stripped.startswith("失败 ") and "Dsh.Cli.Tests" in stripped:
            names.append(stripped.split()[1].split("(")[0])
    return sorted(set(names))


def summary(output):
    for line in output.splitlines():
        if line.startswith("已通过!") or line.startswith("失败!"):
            return line.strip()
    return "<no summary line>"


def main():
    # 单实例锁：同一个工程目录 + 同一个输出目录，两个脚本同时跑必然互相踩
    # （上一轮的锁文件若残留，删掉它再跑——宁可让人看一眼，也不要静默并发）。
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
    # 残留进程会锁住 `bin/Debug/net11.0/Dsh.Cli.dll` → 构建报 MSB3027，
    # 看起来像"环境问题"，实际是上一次被杀了一半的运行留下的。
    for image in ("Dsh.Cli.Tests.exe", "testhost.exe"):
        subprocess.run(["taskkill", "/F", "/IM", image], capture_output=True)
    subprocess.run(["dotnet", "build-server", "shutdown"], capture_output=True)

    snapshot()
    print(f"pristine snapshot: {len(list(PRISTINE.glob('*.cs')))} files", flush=True)

    code, out = run(["dotnet", "build", str(TEST), "--nologo"])
    if code != 0 or "error" in out:
        print("BASELINE BUILD FAILED -- aborting", flush=True)
        print(out[-3000:], flush=True)
        return 3

    code, out = run(["dotnet", "test", str(TEST), "--no-build", "--nologo"])
    base = summary(out)
    print(f"BASELINE TEST: {base}", flush=True)
    match = re.search(r"失败:\s*(\d+)", base)
    if code != 0 or match is None or int(match.group(1)) != 0:
        print("BASELINE IS RED -- aborting", flush=True)
        return 4

    verdicts = []
    for label, filename, old, new, expected in MUTATIONS:
        restore()
        target = SRC / filename
        text = target.read_text(encoding="utf-8")

        # 一条变异可以有多处替换（M9 就是两处：一处删赋值、一处把赋值挪进延后调用的 lambda）。
        # 全部片段先各自校验次数，一个不合法就整条记 INVALID——不许"改了一半"。
        edits = pairs_of(old, new)
        counts = [text.count(o) for o, _ in edits]
        if any(c != 1 for c in counts):
            print(f"{label}: INVALID -- fragment occurs {counts} times", flush=True)
            verdicts.append((label, "INVALID", []))
            continue

        mutated = text
        for one_old, one_new in edits:
            mutated = mutated.replace(one_old, one_new, 1)
        target.write_text(mutated, encoding="utf-8")

        code, out = run(["dotnet", "build", str(TEST), "--nologo"])
        if code != 0 or "error" in out:
            errors = [line.strip() for line in out.splitlines() if "error" in line]
            print(f"{label}: BUILD FAILED -- {errors[:2]}", flush=True)
            verdicts.append((label, "BUILD-FAILED", []))
            continue

        code, out = run(["dotnet", "test", str(TEST), "--no-build", "--nologo"], timeout=240)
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
    code, out = run(["dotnet", "build", str(TEST), "--nologo"])
    print(f"RESTORE BUILD: {'ok' if code == 0 else 'FAILED'}", flush=True)
    code, out = run(["dotnet", "test", str(TEST), "--no-build", "--nologo"])
    print(f"RESTORE TEST: {summary(out)}", flush=True)

    print("\n===== VERDICT TABLE =====", flush=True)
    for label, state, reds in verdicts:
        print(f"{state:12s} {label} -> {reds}", flush=True)
    return 0


if __name__ == "__main__":
    sys.exit(main())
