r"""§241 的变异测试（`agent-loop/tests/resume.spec.ts` 的回滚句柄收口：`:273`／`:322`／`:348`／`:383`／`:412`／`:436`）。

模板照 §240 那份（`mut_resume_cancellation.py`），五条硬要求原样保留：
先 `rmtree` 再 `snapshot()`、变异后 `--no-incremental` 重建、跑的是重建出来的那个 exe、
输出走**文件重定向**而不是管道、脚本末尾从 pristine 还原并重建。

这一片的判据全在"失败之后谁来关句柄、关不掉时谁说了算"上，所以变异全部落在
`AgentLoop.cs` 的三段回滚代码与 `CloseQuietlyAsync` 自己身上。

实测（VERDICT TABLE）：**8 条变异 / 7 红 / 1 绿（带理由）/ 0 挂住 / 0 编译失败**。
基线是整个工程 **310 条全绿**（304 ＋ 本片 6），还原后 310 条再跑一遍仍全绿。

  · **M1** 装配失败后不关句柄（消费者那条入口的回滚）—— RED：`RollbackSwallowsARejectingClose…`
  · **M2** 同一条规则的另一处（配置那条入口）—— RED：同一条判据
  · **M3** `CloseQuietlyAsync` 不再吞失败 —— RED：`RollbackSwallowsARejectingClose…`／`AResumeReadFailure…`
  · **M4** 恢复失败后不走 `finally` 关句柄 —— RED：`AResumeReadFailure…`（＋ §240 的
    `ClosesTheResumeWriteHandleWhenTheLoopIsInactiveBeforeSetup`，同一段代码）
  · **M5** 回滚里的拆解不吞失败 —— RED：`ASeedAppendFailureSwallows…`
    （＋ `AConfigCreatePublishFailureSwallows…`，同一个 `Dispose` 吞异常）
  · **M6** 拆除时把关闭失败咽掉 —— **GREEN**（见下）
  · **M7** 拆除时根本不关句柄 —— RED：`ASeedAppendFailureCloses…`／`AConfigCreatePublishFailure…`／
    `ASeedAppendFailureSwallows…`
  · **M8** 被放弃的操作不交给回收函数 —— RED：`AReentrantAbortDuringPreparation…`
    （＋ §240 的四条，同一个回收）

覆盖：**六条判据全被打红过**（T1←M7；T2←M1／M2／M3；T3←M8；T4←M5／M7；T5←M5／M7；T6←M3／M4）。

**判据的牙齿分两种，判决表要分开读**：
  · "关过没有"那一半（`CloseCalls > 0`）只有**删掉那次关闭**才红（M1／M2／M4／M7）；
  · "主因说了算"那一半只有**取掉吞异常**才红（M3／M5）。
  两半各自独立，**一条变异只打得动一半**——所以这一片不会出现"一条变异红一片"。

⚠️ **M1 打不中第 3 条，而这是这一片最值钱的发现**：`AReentrantAbortDuringPreparation…`
的关闭**不在回滚的 catch 里**，而在 `CallAsync` 的"被放弃的操作"回收里。原因是 `C365` 的替换
（上游在 `internal/plugin` 里中止，本仓在 `create` 返回之前中止）让 `RaceAsync` 先赢，
句柄还没交给准备阶段 ⇒ **它钉的是"放弃之后仍然有人收拾"，与 §240 那条同源**。
为它补的 M8 一跑就红，红的位置正是那条判据。

⚠️ **M6 绿（不是漏判）**：上游 `:192` 有一条判"拆解要拒绝"的判据，本片六条**都不看拆解结局**
——`prepared.Dispose()` 的拒绝在回滚里被吞掉是**对的**，而"该拒绝的时候拒绝"由另一条管。
这一格留给 `:192` 那一片，本表不假装打过。

⚠️ **替身自己也要诚实**（`C364` 的同一件事）：`create` 只登记、第一次成功的追加才物化。
少了这条，`:273` 的"追加失败之后 open 报 not found"**永远绿**——替身会把一个不存在的
会话当成存在。那条物化规则在 `RollbackCloseTests.ScriptedPersistence` 里，不在 `src` 里，
所以它没有配套变异；它的对错由判据自己的正对照（`SeedAsync` 之后句柄能重开）兜。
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
PRISTINE = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / "mut-rollback-close-pristine"
LOCK = PRISTINE.parent / "mut-rollback-close.lock"
OUT = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / "mut-rollback-close-run.txt"

ARGS = sys.argv[1:]
CHECK_ONLY = "--check" in ARGS
ONLY = {name.upper() for name in ARGS if not name.startswith("--")}

LOOP = "AgentLoop.cs"
RACES = "AbortRaces.cs"
FILES = {LOOP: SOURCE / LOOP, RACES: SOURCE / RACES}

# ── 判据名字（只留最后一段） ─────────────────────────────────────────────
SEEDCLOSE = "ASeedAppendFailureClosesTheFreshWriteHandleAndRethrows"
PREPAREFAIL = "RollbackSwallowsARejectingCloseAfterAPrepareFailure"
REENTRANT = "AReentrantAbortDuringPreparationSwallowsARejectingClose"
PUBLISHFAIL = "AConfigCreatePublishFailureSwallowsARejectingClose"
SEEDSWALLOW = "ASeedAppendFailureSwallowsARejectingClose"
READSWALLOW = "AResumeReadFailureSwallowsARejectingClose"

# ── 片段 ────────────────────────────────────────────────────────────────
CONFIG_CREATE_CATCH = """            prepared = Prepare(_ctx, id, options ?? new AgentOptions(), preparation.Session, null, stored?.Handle, null);
        }
        catch (Exception)
        {
            await CloseQuietlyAsync(stored).ConfigureAwait(false);
            throw;
        }"""

OWNED_CREATE_CATCH = """            prepared = Prepare(ownerCtx, id, agentOptions, session, signal, stored?.Handle, parentAgent);
        }
        catch (Exception)
        {
            await CloseQuietlyAsync(stored).ConfigureAwait(false);
            throw;
        }"""

CLOSE_SWALLOW = """    private static async Task CloseQuietlyAsync(ISessionHandle handle)
    {
        try
        {
            await handle.CloseAsync().ConfigureAwait(false);
        }
        catch (Exception)
        {
            // 有意为之：关不掉的那一次不该盖住主因（上游 `catch(() => {})`）。
        }
    }"""

RESUME_FINALLY_CLOSE = """            preparation?.Dispose();
            if (handle is not null)
            {
                await CloseQuietlyAsync(handle).ConfigureAwait(false);
            }"""

ROLLBACK_DISPOSE_SWALLOW = """            await prepared.Dispose().ContinueWith(
                static task => _ = task.Exception,
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default).ConfigureAwait(false);"""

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

CALL_RELEASE = """            if (signal.IsAborted && releaseAbandoned is not null)
            {
                _ = ReleaseAsync(pending, releaseAbandoned);
            }"""

MUTATIONS = [
    (
        "M1 装配失败后不关句柄（消费者那条入口的回滚）",
        [(LOOP, OWNED_CREATE_CATCH, """            prepared = Prepare(ownerCtx, id, agentOptions, session, signal, stored?.Handle, parentAgent);
        }
        catch (Exception)
        {
            _ = stored;
            throw;
        }""")],
        [PREPAREFAIL],
    ),
    (
        "M2 装配失败后不关句柄（配置那条入口的回滚）",
        [(LOOP, CONFIG_CREATE_CATCH, """            prepared = Prepare(_ctx, id, options ?? new AgentOptions(), preparation.Session, null, stored?.Handle, null);
        }
        catch (Exception)
        {
            _ = stored;
            throw;
        }""")],
        [PREPAREFAIL],
    ),
    (
        "M3 关句柄不再吞失败（关不掉的那一次盖住主因）",
        [(LOOP, CLOSE_SWALLOW, """    private static async Task CloseQuietlyAsync(ISessionHandle handle)
    {
        await handle.CloseAsync().ConfigureAwait(false);
    }""")],
        [PREPAREFAIL, READSWALLOW],
    ),
    (
        "M4 恢复失败后不走 finally 关句柄",
        [(LOOP, RESUME_FINALLY_CLOSE, """            preparation?.Dispose();""")],
        [READSWALLOW],
    ),
    (
        "M5 回滚里的拆解不吞失败（关不掉的那一次盖住追加失败）",
        [(LOOP, ROLLBACK_DISPOSE_SWALLOW, """            await prepared.Dispose().ConfigureAwait(false);""")],
        [SEEDSWALLOW],
    ),
    (
        # 预期绿：这一格判的是"拆解要拒绝"（上游 :192），本片六条都不看拆解的结局面。
        "M6 拆除时把关闭失败咽掉（预期绿：本片不看拆解结局）",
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
        [],
    ),
    (
        "M7 拆除时根本不关句柄",
        [(LOOP, TEARDOWN_CLOSE, """            _ = handle;""")],
        [SEEDCLOSE, PUBLISHFAIL, SEEDSWALLOW],
    ),
    (
        # 第 3 条的关闭不在回滚的 catch 里，而在"被放弃的操作"那条回收路上（§240 的同一段代码）。
        # 这条变异就是给它牙齿的那一条：删掉回收，它就红。
        "M8 被放弃的操作不交给回收函数（第 3 条的关闭来自这里）",
        [(RACES, CALL_RELEASE, """            if (signal.IsAborted && releaseAbandoned is not null)
            {
                _ = pending;
            }""")],
        [REENTRANT],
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
