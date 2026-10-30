"""§181 的变异测试（B3.4f 第一片：`packages/core/agent` 的发起者作用域）。

模板照 §180 那份（`mutate_archive.py`），五条硬要求原样保留：
先 `rmtree` 再 `snapshot()`、变异后 `--no-incremental` 重建、跑的是重建出来的那个 exe、
输出走**文件重定向**而不是管道、脚本末尾从 pristine 还原并重建。

一片一条通道（`Dsh.AgentLoop.Tests`），只动一个文件：`src/Dsh.AgentLoop/AgentRegistry.cs`。

  M1  同步段不还原发起者（`finally` 里丢掉 agent 那一句）
  M2  `WithoutInitiator` 变成"继承父"
  M3  排空时不把自己那条边界链摘出去（自死锁）
  M4  排空不等还活着的边界
  M5  排空完成不把状态置成 `Disposed`（残留引用照样能读）
  M6  "关闭中"仍然接受新边界
  M7  已经结算的边界不再释放（漏放 ⇒ 计数永远停在 1）
  M8  同步段也放一次（边界不再拖住排空）
  M9  删掉幂等守卫（**诊断用**：预期绿，当前没有双放路径）
  M10 M8 ＋ M9 一起打（双放 ⇒ 计数变负 ⇒ 排空提前放行）
  M11 排空函数里不关作用域（**诊断用**：预期绿，另一个清理条目兜住了）

⚠️ M5 与 M6 打的是三态机相邻的两格、M3 与 M4 打的是排空的先后两句——**必须分开打**：
任何一格写成恒定，其余几格的效果都会被它盖住。M8/M9/M10 是 §171 那种"两枪"：
单打 M8 红 4 条（提前释放直接取消了排空）、单打 M9 绿（没有双放路径）、
合起来红 11 条（计数变负）——**三种结果各说明一件不同的事**，合成一枪就全丢了。
M11 存在的意义正是把"被另一道闸门兜底"这件事量出来
（§180 M2 的教训：红了不代表判住了，绿了也不代表没写）。

⚠️ **第一版 M7 是哑的**（把条件改成 `result is Task task && !task.IsCompleted`）：
条件不成立时仍然落到下面的 `else` 去释放，两路等价 ⇒ 什么都没改（§173 M4）。
现在这条改成"已结算就提前 `return`"，才真的把释放漏掉——而且只红 **1** 条，
说明**已结算那条路只有一条用例在判**。

实测见脚本末尾的 VERDICT TABLE。
"""

import os
import re
import shutil
import subprocess
import sys
from pathlib import Path

REPO = Path(r"E:\GitHub\deepseek-harness-dotnet")
SOURCE = REPO / "src" / "Dsh.AgentLoop"
TEST = REPO / "test" / "Dsh.AgentLoop.Tests" / "Dsh.AgentLoop.Tests.csproj"
RUNNER = REPO / "test" / "Dsh.AgentLoop.Tests" / "bin" / "Debug" / "net10.0" / "Dsh.AgentLoop.Tests.exe"
PRISTINE = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / "mut-initiator-pristine"
LOCK = PRISTINE.parent / "mut-initiator.lock"
OUT = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / "mut-initiator-run.txt"

ARGS = sys.argv[1:]
CHECK_ONLY = "--check" in ARGS
ONLY = {name.upper() for name in ARGS if not name.startswith("--")}

REGISTRY = "AgentRegistry.cs"

# ── 判据名字（只留最后一段，报告里好读） ──────────────────────────────────
ABSENT = "ReportsAnAbsentInitiatorAndRequiresAnActiveBoundary"
IDENTITY = "PreservesExactSynchronousAndTaskReturnIdentitiesAcrossAwait"
PENDING = "HoldsDisposalUntilAPendingBoundarySettlesWithoutReplacingIt"
SETTLED = "ReleasesASettledBoundaryExactlyOnce"
OVERLAP = "IsolatesOverlappingInitiators"
NESTED = "RestoresNestedAndExplicitlyClearedBoundaries"
THROWS = "RestoresTheParentAfterSynchronousThrowsAndRejectedOperations"
STOPS = "StopsNewBoundariesDrainsActiveTasksAndInvalidatesRetainedReferences"
THREAD = "TracksBoundariesThatSettleOnAnotherThread"
SELF = "DoesNotSelfDeadlockWhenABoundaryReturnsServiceDisposal"
NESTSELF = "DoesNotSelfDeadlockWhenNestedBoundariesReturnAncestorDisposal"
EXCLUDES = "ExcludesAnAsynchronousTeardownInitiatorWhileDrainingUnrelatedBoundaries"

RESTORE_AGENT = "            _initiators.Value = previousAgent;"

WITHOUT = "    public T WithoutInitiator<T>(Func<T> operation) => RunWithInitiator(null, operation);"

REENTRANT = "        var run = _runs.Value;"

DRAIN_WAIT = "        if (Volatile.Read(ref _activeRuns) != 0)"

DISPOSE_STATE = "        _state = InitiatorScopeState.Disposed;"

OPEN_GUARD = """        if (_state != InitiatorScopeState.Active)
        {
            throw new InvalidOperationException(DisposedInitiatorMessage);
        }"""

TASK_ATTACH = """        if (result is Task task)
        {
"""

GUARD = """        // 幂等：同一个 run 可能同时被"任务完成"与"重入摘除"两条路碰到。
        if (!run.Active)
        {
            return;
        }

"""

CLOSE_IN_DRAIN = """        CloseInitiators();

        // 先把"正在把自己拆掉"那条链摘出去。"""

MUTATIONS = [
    (
        "M1 同步段不还原发起者",
        [(REGISTRY, RESTORE_AGENT, "")],
        [IDENTITY, NESTED, THROWS],
    ),
    (
        "M2 WithoutInitiator 变成继承父",
        [(REGISTRY, WITHOUT,
          "    public T WithoutInitiator<T>(Func<T> operation) =>\n"
          "        RunWithInitiator(_initiators.Value, operation);")],
        [NESTED],
    ),
    (
        "M3 排空时不摘自己的链",
        [(REGISTRY, REENTRANT, "        InitiatorRun? run = null;")],
        [SELF, NESTSELF, EXCLUDES],
    ),
    (
        "M4 排空不等边界",
        [(REGISTRY, DRAIN_WAIT, "        if (Volatile.Read(ref _activeRuns) == int.MinValue)")],
        [PENDING, SETTLED, STOPS, THREAD, EXCLUDES],
    ),
    (
        "M5 排空完成不置 Disposed",
        [(REGISTRY, DISPOSE_STATE, "")],
        [PENDING, SETTLED, STOPS, THREAD, SELF, NESTSELF, EXCLUDES],
    ),
    (
        "M6 关闭中仍接受新边界",
        [(REGISTRY, OPEN_GUARD, """        if (_state == InitiatorScopeState.Disposed)
        {
            throw new InvalidOperationException(DisposedInitiatorMessage);
        }""")],
        [STOPS],
    ),
    (
        "M7 已结算的边界不再释放",
        [(REGISTRY,
          TASK_ATTACH,
          TASK_ATTACH + """            if (task.IsCompleted)
            {
                return result;
            }

""")],
        [SETTLED, PENDING, STOPS, THREAD, SELF, NESTSELF, EXCLUDES],
    ),
    (
        "M8 同步段也放一次（提前取消排空）",
        [(REGISTRY, TASK_ATTACH, "        ReleaseInitiatorRun(run);\n\n" + TASK_ATTACH)],
        [PENDING, STOPS, THREAD, EXCLUDES],
    ),
    (
        "M9 删掉幂等守卫（诊断）",
        [(REGISTRY, GUARD, "")],
        [],
    ),
    (
        "M10 同步段也放 ＋ 删守卫（两枪合打）",
        [
            (REGISTRY, TASK_ATTACH, "        ReleaseInitiatorRun(run);\n\n" + TASK_ATTACH),
            (REGISTRY, GUARD, ""),
        ],
        [SETTLED],
    ),
    (
        "M11 排空函数里不关作用域（诊断）",
        [(REGISTRY, CLOSE_IN_DRAIN, """        // 先把"正在把自己拆掉"那条链摘出去。""")],
        [],
    ),
]


def run(cmd, timeout=600, cwd=None):
    with open(OUT, "wb") as sink:
        try:
            done = subprocess.run(
                cmd,
                cwd=str(cwd or REPO),
                stdout=sink,
                stderr=subprocess.STDOUT,
                timeout=timeout,
            )
        except subprocess.TimeoutExpired:
            for image in ("Dsh.AgentLoop.Tests.exe", "testhost.exe"):
                subprocess.run(["taskkill", "/F", "/IM", image], capture_output=True)
            return 124, f"<timeout after {timeout}s>"

    return done.returncode, OUT.read_text(encoding="utf-8", errors="replace")


def snapshot():
    if PRISTINE.exists():
        shutil.rmtree(PRISTINE)
    PRISTINE.mkdir(parents=True)
    for path in SOURCE.glob("*.cs"):
        shutil.copy2(path, PRISTINE / path.name)


def restore():
    for path in PRISTINE.iterdir():
        target = SOURCE / path.name
        shutil.copyfile(path, target)
        os.utime(target, None)


def failed_tests(output):
    names = []
    for line in output.splitlines():
        stripped = line.strip()
        if stripped.endswith("[FAIL]"):
            names.append(stripped.split()[0].split("(")[0].split(".")[-1])
    return sorted(set(names))


def summary(output):
    for line in output.splitlines():
        match = re.search(r"Total:\s*(\d+), Errors:\s*(\d+), Failed:\s*(\d+), Skipped:\s*(\d+)", line)
        if match:
            return match
        match = re.search(r"失败:\s*(\d+)，通过:\s*(\d+)，已跳过:\s*(\d+)，总计:\s*(\d+)", line)
        if match:
            failed, passed, skipped, total = (int(match.group(i)) for i in (1, 2, 3, 4))
            return re.match(
                r"(?P<all>.*)",
                f"Total: {total}, Errors: 0, Failed: {failed}, Skipped: {skipped}",
            )
    return None


def check_fragments():
    problems = 0
    target = SOURCE / REGISTRY
    for label, patches in ((entry[0], entry[1]) for entry in MUTATIONS):
        for filename, old, _new in patches:
            if filename != REGISTRY:
                print(f"{label}: UNKNOWN FILE {filename}", flush=True)
                problems += 1
                continue
            count = target.read_text(encoding="utf-8").count(old)
            if count != 1:
                print(f"{label}: fragment occurs {count}x: {old.strip()[:70]!r}", flush=True)
                problems += 1
    print(f"fragment check: {len(MUTATIONS)} mutations, {problems} problems", flush=True)
    return 0 if problems == 0 else 6


def main():
    if CHECK_ONLY:
        return check_fragments()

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
    for image in ("Dsh.AgentLoop.Tests.exe", "testhost.exe"):
        subprocess.run(["taskkill", "/F", "/IM", image], capture_output=True)
    subprocess.run(["dotnet", "build-server", "shutdown"], capture_output=True)

    snapshot()
    print(f"pristine snapshot: {len(list(PRISTINE.iterdir()))} files", flush=True)

    # 先确认基线是绿的：否则后面每一格的红都不可信。
    code, out = run(["dotnet", "build", str(TEST), "--nologo", "--no-incremental"])
    if code != 0 or " error " in out:
        print("BASELINE BUILD FAILED -- aborting", flush=True)
        print(out[-3000:], flush=True)
        return 3

    code, out = run([str(RUNNER)], timeout=300, cwd=RUNNER.parent)
    base = summary(out)
    print(f"BASELINE TEST: {base.group(0) if base else '<no summary line>'}", flush=True)
    if code != 0 or base is None:
        print("BASELINE IS RED -- aborting", flush=True)
        print(out[-3000:], flush=True)
        return 4

    verdicts = []
    target = SOURCE / REGISTRY
    for label, patches, expected in MUTATIONS:
        if ONLY and label.split()[0] not in ONLY:
            continue
        restore()

        bad = None
        for _filename, old, new in patches:
            text = target.read_text(encoding="utf-8")
            count = text.count(old)
            if count != 1:
                bad = f"fragment occurs {count} times: {old.strip()[:70]!r}"
                break
            target.write_text(text.replace(old, new, 1), encoding="utf-8", newline="")
            os.utime(target, None)

        if bad is not None:
            print(f"{label}: INVALID -- {bad}", flush=True)
            verdicts.append((label, "INVALID", []))
            continue

        code, out = run(["dotnet", "build", str(TEST), "--nologo", "--no-incremental"])
        if code != 0 or " error " in out:
            errors = [line.strip() for line in out.splitlines() if " error " in line]
            print(f"{label}: BUILD FAILED -- {errors[:2]}", flush=True)
            verdicts.append((label, "BUILD-FAILED", []))
            continue

        code, out = run([str(RUNNER)], timeout=300, cwd=RUNNER.parent)
        if code == 124:
            print(f"{label}: TIMEOUT -- 某条用例挂住了（不是红灯，也不是绿）", flush=True)
            verdicts.append((label, "TIMEOUT", []))
            continue

        reds = failed_tests(out)
        landed = [name for name in expected if name in reds]
        state = "RED" if code != 0 or reds else "GREEN"
        print(f"{label}: {state} | failed={reds} | expected-hit={landed}", flush=True)
        verdicts.append((label, state, reds))

    restore()
    code, out = run(["dotnet", "build", str(TEST), "--nologo", "--no-incremental"])
    print(f"RESTORE BUILD: {'ok' if code == 0 else 'FAILED'}", flush=True)
    code, out = run([str(RUNNER)], timeout=300, cwd=RUNNER.parent)
    tail = summary(out)
    print(f"RESTORE TEST: {tail.group(0) if tail else '<no summary line>'}", flush=True)

    print("\n===== VERDICT TABLE =====", flush=True)
    for label, state, reds in verdicts:
        print(f"{state:12s} {label} -> {reds}", flush=True)
    return 0


if __name__ == "__main__":
    sys.exit(main())
