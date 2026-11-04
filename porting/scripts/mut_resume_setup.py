r"""§245 的变异测试（`agent-loop/tests/resume.spec.ts` 的恢复 setup 事务：`:621`／`:721`／`:749`）。

模板照 §244 那份（`mut_physical_resume.py`），硬要求原样保留：
起手先 `rmtree` 再 `snapshot()`、基线前**无条件重建**、变异后 `--nologo --no-incremental` 重建、
跑的是重建出来的那个 exe、输出走**文件重定向**而不是管道、每条变异的原始输出另存一份、
脚本末尾从 pristine 还原并重建。

⚠️ 变异跨两个工程（`src/Dsh.AgentLoop` 与 `src/Dsh.Session`）；M7 动的是
`Session.cs` 里"恢复会话末尾补一条 end-seed"那一格。
`dotnet build Dsh.AgentLoop.Tests.csproj` 会沿 ProjectReference 重建 `Dsh.Session`
并把新 DLL copy 进测试输出目录。

判据名字：
  · T1 ORDER         = ResumeAwaitsSetupWhileUnpublishedThenPublishesInOrder
  · T2 REJECT        = ResumeSetupRejectionPublishesNothingUnwindsAndReleasesIdentity
  · T3 COMMITREJECT  = ResumeSetupCommitRejectionPublishesNothingAndReleasesIdentity

⚠️ **`:621` 里最值钱的两格，只有一格是本仓补的**（第一版把两格都写成"补的"，核对
上游 `:642` 后纠正）：① `Assert.Equal(3, ...)` 是**上游字面量**
`expect(agent.session.snapshotEvents()).toHaveLength(3)`（上游注释：两条持久化事件加上
end-seed 标记），不是补格；M7 打它，并连带 §243／§244 三条盘上判据。
② `Assert.Equal(SessionStartSource.Resume, payload.Source)` 才是**本仓补格**——上游
`:621` 只判顺序，起点那一格在隔壁 `:599`，而"恢复却公告成 startup"在顺序表上完全
看不出来；M8 只改一处、只红这一条，是窄变异。
⚠️ 但 `:599` 整条（create/resume 两个生命周期的对比）仍未一比一落，本片不假装覆盖过。

⚠️ **M2 换过一次：宽变异打穿夹具。** 第一版是「setup 委托根本不跑」，改的是
`SetupAndPublishAsync` —— create/resume 共用的那道缝。`AgentLoopFactoryTests` 里一整组
依赖 setup 门闩的判据因此停在 Starting:，跑到第十分钟还不收敛（不是慢，是在等一个
永不发生的事件）。收窄到只改内层 `throw;` 之后才可用。⚠️ 所以这里单工程超时从
900 秒降到 **180 秒**：挂住会被明确记成 TIMEOUT，而不是把整轮拖到一个假的下班时间。
**别把一整组既有判据的挂住记成"红得漂亮"。**

⚠️ **M6 预期 GREEN，理由与 §243 M6 相同**：`AppendUnstoredSuffixAsync` 在本仓写了三处
（`:222` create 的 initialize、`:946` 通用装配、`:1147` 恢复核心）。只删恢复核心那一处，
通用装配仍会把 `session/end-seed` 落盘；而本片三条判据读的是**内存快照／注册表／公告**，
没有一条读盘。这个绿不修判据。

⚠️ **"本片没判" ≠ "全仓没判"** —— M5 第一版和 §244 的"上游盲区"是同一个错。
原先写「上游 `:721`／`:749` 和本片都没判这一格 ⇒ 预期 GREEN」，实测是 RED：
既有 create 路径的 `RollsBackBothRegistriesAndTheScopeWhenCreationFailsAsynchronously`
早就把「失败时按 `KeepInbox=true` 取消」钉在 `Assert.Equal(0, Model.Calls)` 上。
写 expected 时只扫本片三条，就会把别人的牙齿记成自己的盲区。
**先跑变异再判盲区；"绿了／红了"之外还要问"红在哪一行、是不是本片的"。**
"""

import os
import re
import shutil
import subprocess
import sys
from pathlib import Path

REPO = Path(r"E:\GitHub\deepseek-harness-dotnet")
SOURCES = {
    "Dsh.AgentLoop": REPO / "src" / "Dsh.AgentLoop",
    "Dsh.Session": REPO / "src" / "Dsh.Session",
}
TEST = REPO / "test" / "Dsh.AgentLoop.Tests" / "Dsh.AgentLoop.Tests.csproj"
RUNNER = REPO / "test" / "Dsh.AgentLoop.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.AgentLoop.Tests.exe"
PRISTINE = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / "mut-resume-setup-pristine"
LOCK = PRISTINE.parent / "mut-resume-setup.lock"
OUT = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / "mut-resume-setup-run.txt"

ARGS = sys.argv[1:]
CHECK_ONLY = "--check" in ARGS
ONLY = {name.upper() for name in ARGS if not name.startswith("--")}

LOOP = "AgentLoop.cs"
SESSION = "Session.cs"
FILES = {
    LOOP: SOURCES["Dsh.AgentLoop"] / LOOP,
    SESSION: SOURCES["Dsh.Session"] / SESSION,
}

# ── 判据名字（只留最后一段） ─────────────────────────────────────────────
ORDER = "ResumeAwaitsSetupWhileUnpublishedThenPublishesInOrder"
REJECT = "ResumeSetupRejectionPublishesNothingUnwindsAndReleasesIdentity"
COMMITREJECT = "ResumeSetupCommitRejectionPublishesNothingAndReleasesIdentity"

# create 路径那组的既有判据（会作为 collateral 出现）
CREATE_ORDER = "KeepsBothObjectsUnpublishedUntilAsyncSetupCompletesThenAnnouncesInOrder"
CREATE_SETUP = "RunsSetupInTheGuaranteedSlotBeforeAgentCreated"
CREATE_REJECT = "ARejectingSetupPublishesNothingAndUnwindsTheUnpublishedScope"

# §243／§244 的既有判据
DURABLE = "ResumeAppendsInterruptedTurnClosersDurablyThroughTheHandle"
TOOL = "ResumeClosesAnInterruptedToolCallDurably"
TORN = "ResumeOverATornPhysicalTailContinuesFromTheCommittedPrefix"

# ── 片段 ────────────────────────────────────────────────────────────────
RETHROW = """                    prepared.Agent.Cancel(new DisposedAgentCancel(), new CancelOptions { KeepInbox = true });
                    throw;"""

COMMIT = """                setupCommit?.Commit();"""

PUBLISH_BLOCK = """                setupCommit?.Commit();
                await AppendUnstoredSuffixAsync(stored, session).ConfigureAwait(false);
                return await prepared.Publish(source).ConfigureAwait(false);"""

DISPOSE_ROLLBACK = """            await prepared.Dispose().ContinueWith(
                static task => _ = task.Exception,
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default).ConfigureAwait(false);"""

CANCEL_ON_FAILURE = """                    prepared.Agent.Cancel(new DisposedAgentCancel(), new CancelOptions { KeepInbox = true });"""

# ⚠️ `AppendUnstoredSuffixAsync(stored, preparation.Session)` 全仓两处（:222 与 :1147），
# 带上一行 `stored = new StoredSession(...)` 才是恢复核心独有的锚点。
STORED_AND_SUFFIX = """                stored = new StoredSession(handle, persisted.Count + closers.Count);
                await AppendUnstoredSuffixAsync(stored, preparation.Session).ConfigureAwait(false);"""

END_SEED = """        else if (seed is not null
            && !(!restore && Header.IsSeeded)
            && (_log.Count == 0 || _log[^1] is not SessionEndSeedEvent))
        {
            Append(new SessionEndSeedEvent());
        }"""

RESUME_SOURCE = """                SessionStartSource.Resume,"""

MUTATIONS = [
    (
        # 提交回调根本不跑：T1 的顺序表少 setup:commit，T3 等不到那个异常。
        "M1 不跑 setupCommit.Commit()",
        [(LOOP, COMMIT, """                _ = setupCommit;""")],
        [ORDER, COMMITREJECT, CREATE_ORDER],
    ),
    (
        # ⚠️ 这一格换过一次。第一版是「setup 委托根本不跑」，`SetupAndPublishAsync` 是
        # create/resume 共用的那一道缝，于是 `AgentLoopFactoryTests` 里一整组依赖 setup
        # 门闩的判据全部挂住（第十分钟还停在 Starting:）——宽变异打穿夹具，不收敛。
        # 改成只把内层 `throw;` 包一层：两条拒绝判据的「原样交回」当场红，别的路不动。
        "M2 装配失败时把异常包一层",
        [(LOOP, RETHROW, """                    prepared.Agent.Cancel(new DisposedAgentCancel(), new CancelOptions { KeepInbox = true });
                    throw new InvalidOperationException("wrapped setup failure");""")],
        [
            REJECT, COMMITREJECT, CREATE_REJECT,
            # ⚠️ 「装配失败的异常必须原样交回」是全仓共用的一句话；这 13 条是同一个因
            # 在 create／配置启动／取消边界各处的落点，不是别的缺陷。写进 expected 而不是
            # 记成 extra：宽变异的代价是覆盖表变长，不是判决表变脏。
            "AConfigCreatePublishFailureSwallowsARejectingClose",
            "ALoopUnloadAbortsAPendingSetupAndReleasesBothIds",
            "ASeedAppendFailureClosesTheFreshWriteHandleAndRethrows",
            "ASeedAppendFailureSwallowsARejectingClose",
            "AThrowingSessionCreatedListenerDisposesTheScope",
            "LetsTheFinalEnterArbitrateConcurrentSameIdCreation",
            "OwnerUnloadAbortsAPendingSetupAndPublishesNothing",
            "PairsAnnouncementsWhenCreationAbortsPublication",
            "RejectsWhenSetupSynchronouslyAbortsItsCallerSignal",
            "RollsBackBothRegistriesAndTheScopeWhenCreationFailsAsynchronously",
            "RollsBackWhenPublicationThrows",
            "UsesTheSignalOnlyForCreation",
            "WrapsANonErrorAbortReasonThatArrivesDuringSetup",
        ],
    ),
    (
        # 把提交挪到发布之后：commit 里断言"两个注册表还查不到"当场破，顺序也错位。
        "M3 commit 挪到发布之后",
        [(LOOP, PUBLISH_BLOCK, """                await AppendUnstoredSuffixAsync(stored, session).ConfigureAwait(false);
                var published = await prepared.Publish(source).ConfigureAwait(false);
                setupCommit?.Commit();
                return published;""")],
        [ORDER, COMMITREJECT, CREATE_ORDER],
    ),
    (
        # 装配失败不拆未发布的世界：注册表留条目、写所有权不放、同 id 重试当场失败。
        "M4 装配失败不回滚（不拆 prepared）",
        [(LOOP, DISPOSE_ROLLBACK, """            await Task.CompletedTask.ConfigureAwait(false);""")],
        [
            REJECT, COMMITREJECT,
            # ⚠️ 实测 `ARejectingSetupPublishesNothingAndUnwindsTheUnpublishedScope`
            # 在这条变异下**绿**：create 路径那一条有别的清理兜住，别把它记成预期红。
            "AConfigCreatePublishFailureSwallowsARejectingClose",
            "ASeedAppendFailureClosesTheFreshWriteHandleAndRethrows",
            "ASeedAppendFailureSwallowsARejectingClose",
            "AThrowingSessionCreatedListenerDisposesTheScope",
            "PairsAnnouncementsWhenCreationAbortsPublication",
            "RollsBackBothRegistriesAndTheScopeWhenCreationFailsAsynchronously",
            "RollsBackWhenPublicationThrows",
        ],
    ),
    (
        # ⚠️ 这一格的"预期 GREEN"被实测推翻（详见文件头注）。原先只看「上游 `:721`／
        # `:749` 和本片三条没判」就写成「全仓没判」。实际 RED，红在**既有 create 路径**：
        # `RollsBackBothRegistriesAndTheScopeWhenCreationFailsAsynchronously` 在
        # `agent/created` 里排一条 followup 再抛错；`DisposedAgentCancel(KeepInbox=true)`
        # 拦的正是失败回滚时那条排队消息跑起来，于是 `Assert.Equal(0, Model.Calls)` 变成 1。
        # ⇒ 相对本片三条是 **RED-BUT-COLLATERAL**：规则在别处有牙齿，本片没钉。
        # 不补判据：恢复拒绝路径里 `agent/created` 根本不发布，没有可排队的入口，
        # 在这里加一格 `Model.Calls` 是死断言（绿得没有判别力）。
        # ⚠️ 第一版写 `_ = prepared;` 编译失败：这里的 `_` 是
        # `RunMaintenanceAsync(async _ => ...)` 的 **lambda 参数**（CancellationToken），
        # 于是那行变成"把 PreparedAgent 赋给 CancellationToken"（CS0029）。
        # 换成一句不带变量的 await，语义同样是"什么都不做"。
        "M5 装配失败时不取消（实测红：既有 create 判据顺带打红，本片没钉）",
        [(LOOP, CANCEL_ON_FAILURE, """                    await Task.CompletedTask.ConfigureAwait(false);""")],
        [
            # 同一个因在 create 路径的落点；不是本片三条里的任何一条。
            "RollsBackBothRegistriesAndTheScopeWhenCreationFailsAsynchronously",
        ],
    ),
    (
        # 只删恢复核心那处未存后缀：通用装配（:946）仍把 end-seed 落盘，
        # 而本片三条判据一条都不读盘 ⇒ 预期 GREEN（§243 M6 的第三次佐证）。
        "M6 只删恢复核心那处未存后缀（预期绿：双闸门）",
        [(LOOP, STORED_AND_SUFFIX, """                stored = new StoredSession(handle, persisted.Count + closers.Count);
                await Task.CompletedTask.ConfigureAwait(false);""")],
        [],
    ),
    (
        # 恢复会话末尾不补 end-seed：T1 的 `toHaveLength(3)`（两条物理 + 边界标记）先红。
        # ⚠️ 宽变异：end-seed 是 `Dsh.Session` 的全局行为，§243／§244 的盘上判据会一起红。
        "M7 恢复会话不补 end-seed（宽：全局行为）",
        [(SESSION, END_SEED, """        else if (seed is not null
            && !(!restore && Header.IsSeeded)
            && (_log.Count == 0 || _log[^1] is not SessionEndSeedEvent))
        {
        }""")],
        [ORDER, DURABLE, TOOL, TORN],
    ),
    (
        # 恢复公告成 startup：只有本片补的那格 Source 断言红（`SessionStartSource.Resume`
        # 全仓只在恢复路径用一次，是窄变异）。
        "M8 恢复公告的 source 改成 Startup",
        [(LOOP, RESUME_SOURCE, """                SessionStartSource.Startup,""")],
        [ORDER],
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
    for name, folder in SOURCES.items():
        destination = PRISTINE / name
        destination.mkdir(parents=True)
        for path in folder.glob("*.cs"):
            shutil.copy2(path, destination / path.name)


def restore():
    for name, folder in SOURCES.items():
        for path in folder.glob("*.cs"):
            shutil.copyfile(PRISTINE / name / path.name, path)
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
    print(f"pristine snapshot: {sum(len(list((PRISTINE / n).iterdir())) for n in SOURCES)} files", flush=True)

    # ⚠️ 基线前**无条件重建**：判据是 mtime，源码比 DLL 新就是脏。
    code, out = run(["dotnet", "build", str(TEST), "--nologo", "--no-incremental"])
    if code != 0 or " error " in out:
        print("BASELINE BUILD FAILED -- aborting", flush=True)
        print(out[-3000:], flush=True)
        return 3

    code, out = run([str(RUNNER)], timeout=180, cwd=REPO)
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

        code, out = run([str(RUNNER)], timeout=180, cwd=REPO)
        if code == 124:
            print(f"{label}: TIMEOUT -- 某条用例挂住了（不是红灯，也不是绿）", flush=True)
            verdicts.append((label, "TIMEOUT", [], expected))
            continue

        # ⚠️ 只记判据名会丢掉"红在哪一格"：每条变异的原始输出另存一份。
        (OUT.parent / f"mut-resume-setup-{label.split()[0]}.txt").write_text(
            out, encoding="utf-8", errors="replace")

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
        code, out = run([str(RUNNER)], timeout=180, cwd=REPO)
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
