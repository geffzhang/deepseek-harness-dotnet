"""§238 的变异测试（`agent-loop/src/index.ts` 的 `class AgentLoop`：构造期注册、装配、发布、反向拆除）。

模板照 §183 那份（`mutate_loop_shell.py`），五条硬要求原样保留：
先 `rmtree` 再 `snapshot()`、变异后 `--no-incremental` 重建、跑的是重建出来的那个 exe、
输出走**文件重定向**而不是管道、脚本末尾从 pristine 还原并重建。

本片与 §183 的三处不同：

1. **快照覆盖整个 `src/Dsh.AgentLoop/*.cs`，但变异只落在 `AgentLoop.cs` 上**。
   这一片另外改了两个文件（`AgentRegistry.cs` 与 `Dsh.Session/SessionStore.cs` 的条目表加锁，
   `C360`），但那两处是**并发**修正：它们的变异天然是概率性的（跑一百次红三次），
   放进来只会让判决表变成一个骰子。所以它们不配变异，只在该片的三本账里写清。
2. **判据子集只有 19 条**（`AgentLoopFactoryTests`），全部经"创建 → 发布 → 拆除"观察。
   一个变异红两三条是常态：装配、提交、发布三次都经过同一段顺序。
3. ⚠️ **这一片打出了两处真缺陷，都不是变异打出来的**：
   · `AgentRegistry._store` 与 `SessionStore._byId/_order` 在 .NET 上是**真的会被并发写**的
     （工厂拆解用 `Task.WhenAll` 拆多个活代理；两个消费者同时在一个 id 上 create）。
     上游那句"查表与写入之间没有 await，所以是原子的"只在单线程里成立——
     本仓的症状是 `IndexOutOfRangeException`（`OrderedDictionary` 桶索引错位）与
     "non-concurrent collections must have exclusive access"（`Dictionary`）。（`C360`）
   · `SessionStore.Announce` 的作用域载体是按**存储自己的作用域**铸的，于是作用域内的
     `session/created` 监听器听不到那条公告（`C361`，gap）。

⚠️ **一条不配变异的说明**（`C358`）：上游的"卸载"是 plugin fiber 卸载，本仓
`AgentLoop` 是被 `Plugin` 装进来的普通对象，卸载点只能是 `DisposeAsync()`。
"把 fiber 卸载那条路写成能红的变异"在本仓不存在——那一格不是本片的选择，是 B4 装载管线的欠账。

实测：**12 条变异 / 11 红 / 1 绿（带理由）/ 0 挂住 / 0 编译失败**。
基线是**整个工程 282 条全绿**（263 ＋ 本片 19；本片动了 `SessionStore`，所以不是子集）。
覆盖按**去重后的判据名**数：19 条判据里被至少一条变异打红的有 **16** 条，三条一条没被打到，
各有各的原因，写在这里免得下次当漏判：

  · `OwnsTheInboxProjectionUntilTheLoopUnloads`——唯一打它的那条就是 **M2**，而 M2 本来就绿
    （同一规则写了两遍）。**这条判据今天没有牙齿**，要给它牙齿得先删掉双闸门里的另一处。
  · `TagsTheAgentContextWithTheAgentScopeKey`——作用域键的形状，12 条变异一条都不碰它。
  · `CreateLeavesNoLifecycleStateWhenSessionPreparationFails`——走 `Prepare` 失败那条路，
    本片 12 条变异没有一条落在 `Prepare` 的前半段（那一半的变异在 §183 的 42 条里）。

  · **M2 GREEN，而且是"同一规则写了两遍"**：`unregisterInbox()` 在
    `DisposeOwnershipAsync` 的 `finally` 里写了一遍，前面还有它自己那条独立 disposer。
    删掉 `finally` 里那一句之后另一条照样撤——这正是上游那个 `finally` 的用意
    （"Cordis 在一条拒绝之后会跳过后面的清理项"），**它守的是失败那一条路，不是成功那一条**。
    判据只能钉"撤了没有"，钉不到"哪一条撤的"。
  · **M6 第一轮 GREEN，错在夹具不在判据**：`OwnerUnloadDrainsBefore…` 原来用"立刻说完"那个假适配器，
    回合在 `turn/start` 与 `owner.dispose()` 之间**自己就跑完了** ⇒「先排干再摘登记」退化成
    「两个条目先后消失」（那件事任何顺序下都成立）。换成 `HangingAdapter`（挂在 `options.Signal` 上、
    不是 `Task.Yield()`）之后一次就红。**判据的判别力有一半在夹具里**（§231 M8 同族）。
  · **M8 的 `expected` 里那一条 `missed` 不是漏判**：装配失败不回滚时
    `ARejectingSetupPublishesNothingAndUnwindsTheUnpublishedScope` 反而**绿**——
    它判的是"抛出来的还是装配那个错"，而不回滚改的是"抛完之后世界没收拾"。
    **同一条判据在两种因下红的位置不同**，所以 M8 打在别处；这里如实记 `missed`。
  · **M9 的失败形态是"消息不对"而不是"没打断"**：`AbortSetupAsync` 不 abort 之后，
    `Teardown()` 自己那一句仍会中止信号（原因换成 `lifecycle disposed`），于是装配照样醒过来，
    只是错误消息不是上游那句。**同一条判据在两种因下都红，红的位置不同**——记在这里，
    免得下次有人以为"红的就是对的"。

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
RUNNER = REPO / "test" / "Dsh.AgentLoop.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.AgentLoop.Tests.exe"
PRISTINE = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / "mut-factory-pristine"
LOCK = PRISTINE.parent / "mut-factory.lock"
OUT = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / "mut-factory-run.txt"

ARGS = sys.argv[1:]
CHECK_ONLY = "--check" in ARGS
ONLY = {name.upper() for name in ARGS if not name.startswith("--")}

LOOP = "AgentLoop.cs"

FILES = {LOOP: SOURCE / LOOP}

# ── 判据名字（只留最后一段，报告里好读） ──────────────────────────────────
INBOX = "OwnsTheInboxProjectionUntilTheLoopUnloads"
FACTORY = "DropsTheFactorySlotWhenTheLoopUnloads"
SERIAL = "AwaitsSerialCreationBeforeCallerReadiness"
SCOPEKEY = "TagsTheAgentContextWithTheAgentScopeKey"
PREPFAIL = "CreateLeavesNoLifecycleStateWhenSessionPreparationFails"
PUBROLLBACK = "RollsBackWhenPublicationThrows"
GUARANTEED = "RunsSetupInTheGuaranteedSlotBeforeAgentCreated"
ATOMIC = "KeepsBothObjectsUnpublishedUntilAsyncSetupCompletesThenAnnouncesInOrder"
ARBITRATE = "LetsTheFinalEnterArbitrateConcurrentSameIdCreation"
SIGNALONLY = "UsesTheSignalOnlyForCreation"
OWNERABORT = "OwnerUnloadAbortsAPendingSetupAndPublishesNothing"
LOOPABORT = "ALoopUnloadAbortsAPendingSetupAndReleasesBothIds"
COOWNER = "AnUnloadIsAStructuralCoOwnerOfEveryLiveAgent"
REJECTSETUP = "ARejectingSetupPublishesNothingAndUnwindsTheUnpublishedScope"
ROLLBACKSCOPE = "RollsBackBothRegistriesAndTheScopeWhenCreationFailsAsynchronously"
THROWCREATED = "AThrowingSessionCreatedListenerDisposesTheScope"
PAIRING = "PairsAnnouncementsWhenCreationAbortsPublication"
DRAINORDER = "OwnerUnloadDrainsBeforeUnregisteringAndBeforeDetachingTheSession"
REOPEN = "ReopensIdsOnlyAfterThePriorPrivateScopeFinishesQuiescing"

# ── 片段 ────────────────────────────────────────────────────────────────
FACTORY_SLOT = """            () =>
            {
                var slot = _agents.SetFactory(this);
                return new Effect.Disposer(() => slot.DisposeAsync());
            },"""

OWNERSHIP_FINALLY = """        finally
        {
            unregisterInbox();
            unregisterTurnBoundary();
        }"""

ANNOUNCE_AWAIT = """                        await _agents.AnnounceAsync(agent, source, abort.Signal.Token).ConfigureAwait(false);"""

ENTER_BLOCK = """                        detachSession = _sessions.Enter(session);

                        // 挂载中的后端按会话 id 把已公告的直播事件路由进活写句柄；
                        // 循环只拥有那个句柄本身。
                        detachAgent = _agents.Enter(agent, parentAgent);
                        _sessions.Announce(session);"""

DETACH_BLOCK = """                detachAgent?.Invoke();
                detachSession?.Invoke();"""

CANCEL_BLOCK = """                if (machine is not null)
                {
                    machine.Cancel(new DisposedAgentCancel());
                    await machine.WhenIdleAsync().ConfigureAwait(false);
                }"""

SETUP_COMMIT = """                setupCommit?.Commit();
                await AppendUnstoredSuffixAsync(stored, session).ConfigureAwait(false);
                return await prepared.Publish(source).ConfigureAwait(false);"""

ROLLBACK = """            await prepared.Dispose().ContinueWith(
                static task => _ = task.Exception,
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default).ConfigureAwait(false);"""

ABORT_SETUP = """                        abort.Abort(new InvalidOperationException(
                            $"agent \\"{id}\\" setup aborted: owner disposed during setup"));"""

TRACK = """        untrack = _ownership.Track(DisposeLifecycleAsync);"""

RUN_SETUP = """                var setupCommit = setup is null
                    ? null
                    : await AbortRaces.RaceAsync(setup(prepared.Agent.Ctx, prepared.Agent), prepared.Signal, id)
                        .ConfigureAwait(false);"""

COMMIT_CALL = """                setupCommit?.Commit();"""

MUTATIONS = [
    (
        "M1 工厂槽不撤",
        [(LOOP, FACTORY_SLOT, """            () =>
            {
                _ = _agents.SetFactory(this);
                return Effect.None.Instance;
            },""")],
        [FACTORY],
    ),
    (
        # ⚠️ 预期绿：这句与它前面那条独立 disposer 是同一件事（双闸门）。
        "M2 finally 里不撤收件箱投影（预期绿：另一条照样撤）",
        [(LOOP, OWNERSHIP_FINALLY, """        finally
        {
            unregisterTurnBoundary();
        }""")],
        [],
    ),
    (
        "M3 公告不等（发出去就返回）",
        [(LOOP, ANNOUNCE_AWAIT, """                        _ = _agents.AnnounceAsync(agent, source, abort.Signal.Token);""")],
        [SERIAL],
    ),
    (
        "M4 代理条目挪到会话公告之后",
        [(LOOP, ENTER_BLOCK, """                        detachSession = _sessions.Enter(session);
                        _sessions.Announce(session);
                        detachAgent = _agents.Enter(agent, parentAgent);""")],
        [ATOMIC],
    ),
    (
        "M5 会话条目先于代理条目摘掉",
        [(LOOP, DETACH_BLOCK, """                detachSession?.Invoke();
                detachAgent?.Invoke();""")],
        [DRAINORDER],
    ),
    (
        "M6 拆除不取消驱动器（不排干）",
        [(LOOP, CANCEL_BLOCK, """                if (machine is not null)
                {
                    await Task.Yield();
                }""")],
        [DRAINORDER],
    ),
    (
        "M7 提交挪到发布之后",
        [(LOOP, SETUP_COMMIT, """                await AppendUnstoredSuffixAsync(stored, session).ConfigureAwait(false);
                var published = await prepared.Publish(source).ConfigureAwait(false);
                setupCommit?.Commit();
                return published;""")],
        [ATOMIC],
    ),
    (
        "M8 装配失败不回滚",
        [(LOOP, ROLLBACK, """            await Task.CompletedTask.ConfigureAwait(false);""")],
        [REJECTSETUP],
    ),
    (
        "M9 owner 卸载不中止装配（只剩拆除自己那一句）",
        [(LOOP, ABORT_SETUP, """                        await Task.Yield();""")],
        [OWNERABORT],
    ),
    (
        "M10 活代理不记进账",
        [(LOOP, TRACK, """        untrack = static () => { };""")],
        [COOWNER],
    ),
    (
        "M11 装配整段不跑",
        [(LOOP, RUN_SETUP, """                IAgentSetupCommit? setupCommit = null;""")],
        [GUARANTEED, ATOMIC],
    ),
    (
        "M12 提交点不调用",
        [(LOOP, COMMIT_CALL, """                _ = setupCommit;""")],
        [ATOMIC],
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

    # ⚠️ 基线前**无条件重建**：判据是 mtime，源码比 DLL 新就是脏（§237 记过这一条）。
    code, out = run(["dotnet", "build", str(TEST), "--nologo", "--no-incremental"])
    if code != 0 or " error " in out:
        print("BASELINE BUILD FAILED -- aborting", flush=True)
        print(out[-3000:], flush=True)
        return 3

    code, out = run([str(RUNNER)], timeout=600, cwd=RUNNER.parent)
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

        code, out = run([str(RUNNER)], timeout=600, cwd=RUNNER.parent)
        if code == 124:
            print(f"{label}: TIMEOUT -- 某条用例挂住了（不是红灯，也不是绿）", flush=True)
            verdicts.append((label, "TIMEOUT", [], expected))
            continue

        reds = failed_tests(out)
        state = "RED" if code != 0 or reds else "GREEN"
        missed = [name for name in expected if name not in reds]
        extra = [name for name in reds if name not in expected]
        print(
            f"{label}: {state} | failed={reds} | missed={missed} | extra={extra}",
            flush=True,
        )
        verdicts.append((label, state, reds, expected))

    restore()
    code, out = run(["dotnet", "build", str(TEST), "--nologo", "--no-incremental"])
    print(f"RESTORE BUILD: {'ok' if code == 0 else 'FAILED'}", flush=True)
    if code != 0:
        # ⚠️ 重建失败时**不许**再去跑那个 exe：上一轮的产物已经被 --no-incremental 清掉，
        # 直接抛 FileNotFoundError 会把 build 的真实报错（写在同一份 OUT 里）一起盖掉。
        print(out[-3000:], flush=True)
        print("RESTORE TEST: skipped（源码已还原，但产物是空的）", flush=True)
    else:
        code, out = run([str(RUNNER)], timeout=600, cwd=RUNNER.parent)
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
