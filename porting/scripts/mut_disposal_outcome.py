r"""§242 的变异测试（`agent-loop/tests/resume.spec.ts` 的拆解结局：`:192`／`:220`／`:240`）。

模板照 §241 那份（`mut_rollback_close.py`），硬要求原样保留：
起手先 `rmtree` 再 `snapshot()`、基线前**无条件重建**、变异后 `--nologo --no-incremental` 重建、
跑的是重建出来的那个 exe、输出走**文件重定向**而不是管道、脚本末尾从 pristine 还原并重建。

这一片三条判据判的都是 `AgentLoop.TeardownAsync` 的**结局**，所以变异落在那个方法的三个
`try` 块、摘注册表的那一段，以及 `CollectedFailures`／`AgentLoopAggregateException` 自己身上。

实测（VERDICT TABLE）：**8 条变异 / 8 红 / 0 绿 / 0 挂住 / 0 编译失败**。
基线是整个工程 **313 条全绿**（310 ＋ 本片 3），还原后 313 条再跑一遍仍全绿。

  · **M1** 关句柄失败不入账（吞掉）—— RED：`ARejectingFinalWriterClose…`／`Combines…`（无 extra）
  · **M2** 有失败就不摘注册表 —— RED：`ARejectingFinalWriterClose…`／`Combines…`
    （＋ §241 的 `AConfigCreatePublishFailure…`：回滚里同一条"先抛后拆"规则）
  · **M3** 只摘 agent、不摘 session —— RED：`ARejectingFinalWriterClose…`／`Combines…` ＋ **11 条 collateral**
  · **M4** 作用域拆解失败不入账 —— RED：`Combines…`（无 extra）
  · **M5** 只把第一条交出去（不聚合）—— RED：`Combines…`（无 extra）
  · **M6** 聚合消息回到 `AggregateException` 的追加形态 —— RED：`Combines…`
    （＋ `FactoryOwnershipTests.SeveralFailuresAreAggregatedInOrderWithThePinnedMessage`，
    同一句消息在 loop 级也被钉住）
  · **M7** 内层顺序反转 —— RED：`Combines…`（无 extra）
  · **M8** 拆除时根本不关句柄 —— RED：`ARejectingFinalWriterClose…`／`AgentDisposeReleasesWriteOwnership…`
    （＋ §241 的三条与 `Combines…`，同一次关闭／同一份聚合）

覆盖：**三条判据全被打红过**（T1←M1／M2／M3／M8；T2←M1／M2／M3／M4／M5／M6／M7／M8；T3←M8）。

**T3 只有一条牙齿，这是实情不是漏判**：它前半句"活着的时候独占"
（`open(write)` 报 `already owned`）的落点在替身的 `_writers` 表里，后半句"拆完就还回去"
在 src 侧只剩"拆除要关句柄"这一处 —— 一个不登记所有权的实现会让前半句红，而那种实现
在 src 里不存在（所有权是 `SessionPersistence` 后端的职责，本仓由 `JsonlSessionHandle` 持有）。
与 §241 的物化规则同类：**替身里的规则没有配套变异，它们的对错由判据自己的正对照兜**。

⚠️ **M6 的 `extra` 是应得的**：`AgentLoopAggregateException.Message` 是**一条**被两处判据
钉住的属性（per-agent 与 loop 级），而这两处判的不是同一件事（一个是 `agent "<id>"`，
一个是 `agent loop`）。判决表要求"红要红在对的地方"，所以这条记 `extra` 而不是收窄它 ——
收窄到 per-agent 只能在 `AgentLoop.cs` 里另写一个构造，那已经不是同一个因了。

⚠️ **M3 的 11 条 collateral 是宽变异，不是打错地方**：`detachSession` 是**唯一**一处
"把会话从注册表摘掉"的调用，判据里凡是拆解之后读 `sessions.get` 的都会跟着红
（`RollsBackBothRegistries…`／`ReopensIdsOnlyAfter…`／`OwnerUnloadDrains…` 等）。
它给 T1 的牙齿是"`sessions.get` 必须为空"那一格，而那格子**没有第二处**可拆 ——
这条变异的宽度是结构决定的，判决表照实记。

⚠️ **M1 与 M8 都会连带 §241 的三条**，这也是应得的：那三条判"回滚里关不掉被吞"，
而这里拆的是**同一个关闭**在**另一条路**上的记账。同一个因、不同落点，判决表里分列。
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
RUNNER = REPO / "test" / "Dsh.AgentLoop.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.AgentLoop.Tests.exe"
PRISTINE = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / "mut-disposal-outcome-pristine"
LOCK = PRISTINE.parent / "mut-disposal-outcome.lock"
OUT = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / "mut-disposal-outcome-run.txt"

ARGS = sys.argv[1:]
CHECK_ONLY = "--check" in ARGS
ONLY = {name.upper() for name in ARGS if not name.startswith("--")}

LOOP = "AgentLoop.cs"
FAILS = "AgentLoopFailures.cs"
FILES = {LOOP: SOURCE / LOOP, FAILS: SOURCE / FAILS}

# ── 判据名字（只留最后一段） ─────────────────────────────────────────────
CLOSEREJECT = "ARejectingFinalWriterCloseReleasesTheRegistriesThenRejectsDisposal"
COMBINE = "CombinesAMachineTeardownFailureWithACloseFailureIntoOneRejection"
OWNERSHIP = "AgentDisposeReleasesWriteOwnershipOfItsStoredSession"

# ── 片段 ────────────────────────────────────────────────────────────────
SCOPE_BLOCK = """            try
            {
                if (machine is not null)
                {
                    await machine.Scope.DisposeAsync().ConfigureAwait(false);
                }
            }
            catch (Exception error)
            {
                failures.Add(error);
            }"""

TEARDOWN_CLOSE = """            try
            {
                if (handle is not null)
                {
                    await handle.CloseAsync().ConfigureAwait(false);
                }
            }
            catch (Exception error)
            {
                failures.Add(error);
            }"""

DETACH_BLOCK = """            try
            {
                detachAgent?.Invoke();
                detachSession?.Invoke();
            }
            finally
            {
                untrack?.Invoke();
            }"""

THROW = """            CollectedFailures.Throw(failures, $"agent \\"{id}\\" disposal failed");"""

AGGREGATE_MESSAGE = """    /// <inheritdoc />
    public override string Message => _message;"""

MUTATIONS = [
    (
        # 预期红两条：拒绝消失（T1），而且只剩作用域那一条、于是不再聚合（T2）。
        "M1 关句柄失败不入账（吞掉）",
        [(LOOP, TEARDOWN_CLOSE, """            try
            {
                if (handle is not null)
                {
                    await handle.CloseAsync().ConfigureAwait(false);
                }
            }
            catch (Exception error)
            {
                _ = error;
            }""")],
        [CLOSEREJECT, COMBINE],
    ),
    (
        "M2 有失败就不摘注册表（先抛后拆）",
        [(LOOP, DETACH_BLOCK, """            try
            {
                if (failures.Count == 0)
                {
                    detachAgent?.Invoke();
                    detachSession?.Invoke();
                }
            }
            finally
            {
                untrack?.Invoke();
            }""")],
        [CLOSEREJECT, COMBINE],
    ),
    (
        "M3 只摘 agent、不摘 session",
        [(LOOP, DETACH_BLOCK, """            try
            {
                detachAgent?.Invoke();
            }
            finally
            {
                untrack?.Invoke();
            }""")],
        [CLOSEREJECT],
    ),
    (
        "M4 作用域拆解失败不入账",
        [(LOOP, SCOPE_BLOCK, """            try
            {
                if (machine is not null)
                {
                    await machine.Scope.DisposeAsync().ConfigureAwait(false);
                }
            }
            catch (Exception error)
            {
                _ = error;
            }""")],
        [COMBINE],
    ),
    (
        "M5 只把第一条交出去（不聚合）",
        [(LOOP, THROW, """            CollectedFailures.Throw([.. failures.Take(1)], $"agent \\"{id}\\" disposal failed");""")],
        [COMBINE],
    ),
    (
        "M6 聚合消息回到 AggregateException 的追加形态",
        [(FAILS, AGGREGATE_MESSAGE, """    /// <inheritdoc />
    public override string Message => base.Message;""")],
        [COMBINE],
    ),
    (
        "M7 内层顺序反转",
        [(LOOP, THROW, """            CollectedFailures.Throw([.. Enumerable.Reverse(failures)], $"agent \\"{id}\\" disposal failed");""")],
        [COMBINE],
    ),
    (
        "M8 拆除时根本不关句柄",
        [(LOOP, TEARDOWN_CLOSE, """            _ = handle;""")],
        [CLOSEREJECT, OWNERSHIP],
    ),
]


def run(cmd, timeout=900, cwd=None):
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
    for path in SOURCE.glob("*.cs"):
        target = PRISTINE / path.name
        shutil.copyfile(target, path)
        os.utime(path, None)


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
            total, errors, failed, skipped = (int(match.group(i)) for i in (1, 2, 3, 4))
            return f"Total: {total}, Errors: {errors}, Failed: {failed}, Skipped: {skipped}"
        match = re.search(r"失败:\s*(\d+)，通过:\s*(\d+)，已跳过:\s*(\d+)，总计:\s*(\d+)", line)
        if match:
            failed, passed, skipped, total = (int(match.group(i)) for i in (1, 2, 3, 4))
            return f"Total: {total}, Errors: 0, Failed: {failed}, Skipped: {skipped}"
    return None


def check_fragments():
    problems = 0
    for label, patches, _expected in MUTATIONS:
        for filename, old, _new in patches:
            path = FILES.get(filename)
            if path is None:
                print(f"{label}: UNKNOWN FILE {filename}", flush=True)
                problems += 1
                continue
            count = path.read_text(encoding="utf-8").count(old)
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

    # ⚠️ 基线前**无条件重建**：判据是 mtime，源码比 DLL 新就是脏。
    code, out = run(["dotnet", "build", str(TEST), "--nologo", "--no-incremental"])
    if code != 0 or " error " in out:
        print("BASELINE BUILD FAILED -- aborting", flush=True)
        print(out[-3000:], flush=True)
        return 3

    code, out = run([str(RUNNER)], timeout=900, cwd=RUNNER.parent)
    base = summary(out)
    print(f"BASELINE TEST: {base or '<no summary line>'}", flush=True)
    if code != 0 or base is None:
        print("BASELINE IS RED -- aborting", flush=True)
        print(out[-3000:], flush=True)
        return 4

    verdicts = []
    for label, patches, expected in MUTATIONS:
        if ONLY and label.split()[0] not in ONLY:
            continue
        restore()

        bad = None
        for filename, old, new in patches:
            target = FILES[filename]
            text = target.read_text(encoding="utf-8")
            count = text.count(old)
            if count != 1:
                bad = f"fragment occurs {count} times: {old.strip()[:70]!r}"
                break
            target.write_text(text.replace(old, new, 1), encoding="utf-8", newline="")
            os.utime(target, None)

        if bad is not None:
            print(f"{label}: INVALID -- {bad}", flush=True)
            verdicts.append((label, "INVALID", [], expected))
            continue

        code, out = run(["dotnet", "build", str(TEST), "--nologo", "--no-incremental"])
        if code != 0 or " error " in out:
            errors = [line.strip() for line in out.splitlines() if " error " in line]
            print(f"{label}: BUILD FAILED -- {errors[:2]}", flush=True)
            verdicts.append((label, "BUILD-FAILED", [], expected))
            continue

        code, out = run([str(RUNNER)], timeout=900, cwd=RUNNER.parent)
        if code == 124:
            print(f"{label}: TIMEOUT -- 某条用例挂住了（不是红灯，也不是绿）", flush=True)
            verdicts.append((label, "TIMEOUT", [], expected))
            continue

        reds = failed_tests(out)
        state = "RED" if code != 0 or reds else "GREEN"
        missed = [name for name in expected if name not in reds]
        extra = [name for name in reds if name not in expected]
        print(f"{label}: {state} | failed={reds} | missed={missed} | extra={extra}", flush=True)
        verdicts.append((label, state, reds, expected))

    restore()
    code, out = run(["dotnet", "build", str(TEST), "--nologo", "--no-incremental"])
    print(f"RESTORE BUILD: {'ok' if code == 0 else 'FAILED'}", flush=True)
    if code != 0:
        print(out[-3000:], flush=True)
        print("RESTORE TEST: skipped（源码已还原，但产物是空的）", flush=True)
    else:
        code, out = run([str(RUNNER)], timeout=900, cwd=RUNNER.parent)
        print(f"RESTORE TEST: {summary(out) or '<no summary line>'}", flush=True)

    print("\n===== VERDICT TABLE =====", flush=True)
    for label, state, reds, expected in verdicts:
        missed = [name for name in expected if name not in reds]
        extra = [name for name in reds if name not in expected]
        print(f"{label}: {state}", flush=True)
        print(f"    expected={expected}", flush=True)
        print(f"    missed={missed} extra={extra}", flush=True)

    reds = sum(1 for _label, state, _r, _e in verdicts if state == "RED")
    greens = sum(1 for _label, state, _r, _e in verdicts if state == "GREEN")
    print(f"\nRED={reds} GREEN={greens} OTHER={len(verdicts) - reds - greens}", flush=True)
    return 0


if __name__ == "__main__":
    sys.exit(main())
