r"""§249 的变异测试（上游早期工厂组：`resume.spec.ts` 的 `:124`／`:143`／`:152`／`:162`／`:258`／`:300`）。

模板照 §247 那份（`mut_lossless_spliced.py`），硬要求原样保留：
起手先 `rmtree` 再 `snapshot()`、基线前**无条件重建**、变异后 `--nologo --no-incremental` 重建、
跑的是重建出来的那个 exe、输出走**文件重定向**而不是管道、每条变异的原始输出另存一份、
脚本末尾从 pristine 还原并重建。

**跨两个工程**：变异落在 `src/Dsh.AgentLoop/`（`AgentLoop.cs`）与
`src/Dsh.Session/`（`SessionStore.cs`）两边，判据全在
`test/Dsh.AgentLoop.Tests/EarlyFactoryTests.cs`。
`dotnet build <test.csproj> --no-incremental` 会沿 ProjectReference 重建两个后端
并把 DLL copy 进测试输出目录 ⇒ 跑的那个 exe 看得见变异（§244 记的跨子目录问题）。

判据名字（EarlyFactoryTests，全部对应上游一条 `it`）：
  · E1 PUBLISH = ResumePublicationFailureSurfacesTheOriginalAndReleasesTheWriteHandle   (`:124`)
  · E2 IDENTITY = CreateAgentUsesTheCallerSuppliedSessionIdAndMeta                       (`:143`)
  · E3 DUPLICATE = CreateAgentRejectsADuplicateIdentityWithoutOrphaningASession         (`:152`)
  · E4 DURABLE = ACreatedAgentStoresItsSeedAndLiveTurnDurablyThroughItsHandle            (`:162`)
  · E5 ROLLBACK = AStoredSessionCreateFailureRollsTheFreshIdentityBack                   (`:258`)
  · E6 RESIDUE = ASetupFailureBeforePublicationLeavesNoStoredResidueAndTheIdCreatesAgain (`:300`)

⚠️ **判别性设计（六条各红各的格子，没有一条靠别人兜底）**：
  · E1 落在「发布失败要否决发布」那一层——把同步抛错吞掉 ⇒ 失败被当成成功。
  · E2 落在 `BuildHeader` 把 `meta.Cwd` 写进头的那一行 ⇒ 调用方给的 cwd 丢失。
  · E3 落在 `Prepare` 的重复身份检查 ⇒ 第二次创建不再被拒。
  · E4 落在 `AppendUnstoredSuffixAsync`（种子与活回合的落盘补写）。
  · E5 落在 `CreateAgentCoreAsync` 的 catch（准备期释放）⇒ 身份半放掉。
  · E6 落在同一条后缀补写，但**换一条路**：把 `SetupAndPublishAsync` 里
    「装配 → 补写后缀 → 发布」改成「补写后缀 → 装配 → 发布」⇒ 失败的装配
    已经把种子写进了盘上 ⇒ `stat` 有定义了。E4 判的是"种子确实在盘上"，
    E6 判的是"失败的装配没留下东西"，**同一个因、两个落点**，所以两条都能单独红。

⚠️ **E4 与 E6 用同一个函数、但不是同一个变异**：E4 改的是"补不补写"，
E6 改的是"什么时候补写"。若两者都改成"不补写"，E6 会跟着红（那是因为
盘上什么都没有 ⇒ `stat` 仍是 undefined ⇒ E6 反而绿）⇒ **E6 必须换成"提前补写"**，
否则 E6 的牙齿会挂在 E4 上。

⚠️ **本仓有两道重复身份检查 ⇒ 双闸门，E3 的牙只挂在其中一道上**（第二轮实测）：
`SessionStore.Prepare`（造对象时）只挡"**已经在存储里**的 id"；`SessionStore.Enter`
（真正登记进 `_byId`）才是发布时的闸门。
  · M3 打 `Prepare` ⇒ **E3 红**（第二次创建当场被拒）。
  · M7 打 `Enter` ⇒ **E3 反而绿**（`Prepare` 那道先拦住了）⇒ 红的是既有的
    `LetsTheFinalEnterArbitrateConcurrentSameIdCreation`（并发同 id ⇒ 只走 `Enter`）。
⇒ 结论：**E3 对 `Enter` 那道没有牙齿**；两道闸门由两条判据合起来钉住
（本片 E3 钉 `Prepare`、既有的并发判据钉 `Enter`）⇒ M7 的 `expected` 写那条既有判据。
这条要如实记在案：**"两条都红"才说明判据覆盖了两道，"只红一条"说明只覆盖了一半**
（§246 那条"双闸门要如实记"的又一次实例）。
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
PRISTINE = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / "mut-early-factory-pristine"
LOCK = PRISTINE.parent / "mut-early-factory.lock"
OUT = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / "mut-early-factory-run.txt"

ARGS = sys.argv[1:]
CHECK_ONLY = "--check" in ARGS
ONLY = {name.upper() for name in ARGS if not name.startswith("--")}

AGENT_LOOP = "AgentLoop.cs"
SESSION_STORE = "SessionStore.cs"
FILES = {
    AGENT_LOOP: SOURCES["Dsh.AgentLoop"] / AGENT_LOOP,
    SESSION_STORE: SOURCES["Dsh.Session"] / SESSION_STORE,
}

# ── 本片六条 ──────────────────────────────────────────────────────────────
PUBLISH = "ResumePublicationFailureSurfacesTheOriginalAndReleasesTheWriteHandle"
IDENTITY = "CreateAgentUsesTheCallerSuppliedSessionIdAndMeta"
DUPLICATE = "CreateAgentRejectsADuplicateIdentityWithoutOrphaningASession"
DURABLE = "ACreatedAgentStoresItsSeedAndLiveTurnDurablyThroughItsHandle"
ROLLBACK = "AStoredSessionCreateFailureRollsTheFreshIdentityBack"
RESIDUE = "ASetupFailureBeforePublicationLeavesNoStoredResidueAndTheIdCreatesAgain"

# 整个测试工程的规模下限：AgentLoop 325 条存量 + 本片 6 条。
# 变异若把工程打穿（编译错误被当成"没红"），汇总行要么没有要么数字骤减。
TOTAL_FLOOR = 325

# ── 片段（缩进带全，避免子串命中） ────────────────────────────────────────

# E1：SessionStore.Announce 里同步抛错外溢的那一段。
ANNOUNCE_THROW = """            var callbacks = entry.Dispatch(CreatedEvent, DispatchMode.Emit, resolveArgs);
            foreach (var callback in callbacks)
            {
                var returned = callback(invokeArgs);
                Observe(
                    returned,
                    $"session \\"{entry.Id}\\": {CreatedEvent} listener rejected: ");
            }"""

# E2：BuildHeader 把 meta.Cwd 写进头的那一行。
HEADER_CWD = """        return header with
        {
            Cwd = meta.Cwd,"""

# E3：Prepare 的重复身份检查。
DUPLICATE_GUARD = """            if (_byId.ContainsKey(sessionId))
            {
                throw new InvalidOperationException($"session \\"{sessionId}\\" already exists");
            }"""

# E4：后缀补写（种子与活回合落盘）。
APPEND_SUFFIX = """        var suffix = session.SnapshotEvents(new SessionLogOffset(stored.StoredCount));
        if (suffix.Count > 0)
        {
            await stored.Handle.AppendAsync(suffix).ConfigureAwait(false);
        }"""

# E3（第二道）：`Enter` 里真正的登记闸门。
ENTER_GUARD = """            if (_byId.ContainsKey(id))
            {
                throw new InvalidOperationException($"session \\"{id}\\" already exists");
            }"""

# E5：准备期的释放（第一版落点，绿得有理，保留在案）。
PREPARATION_DISPOSE = """        catch (Exception)
        {
            preparation.Dispose();
            throw;
        }"""

# E5（第二版落点）：存储 create 那一段。
CREATE_STORED = """        var handle = signal is null
            ? await persistence.CreateAsync(session.Header, session.InheritedEventCount).ConfigureAwait(false)
            : await persistence.CreateAsync(session.Header, session.InheritedEventCount, signal.Token).ConfigureAwait(false);

        return new StoredSession(handle);"""

# E6：SetupAndPublishAsync 里"装配 → 补写后缀 → 发布"的顺序。
PUBLISH_ORDER = """                setupCommit?.Commit();
                await AppendUnstoredSuffixAsync(stored, session).ConfigureAwait(false);
                return await prepared.Publish(source).ConfigureAwait(false);"""

# E6（第二版落点）：`SetupAndPublishAsync` 的开头 —— 在装配**之前**补写后缀。
SETUP_BEFORE_SUFFIX = """        using var owned = preparation;
        var session = owned.Session;

        PreparedAgent prepared;"""

MUTATIONS = [
    (
        # 发布失败不再否决发布：把 `Announce` 分发里的**同步抛错**吞掉。
        # ⚠️ 第一版只把 `Observe(...)` 包进 try ⇒ `callback(invokeArgs)` 还在 try 之外，
        # 同步抛错照旧外溢 ⇒ E1 照样绿。**这是 §246 那条教训的又一次实例：
        # 变异必须落在真正跑的那一句上。**（§246 M7：`BuildHeader` 不在恢复路上。）
        "M1 发布失败不再否决发布（吞掉同步抛错）",
        [(SESSION_STORE, ANNOUNCE_THROW, """            var callbacks = entry.Dispatch(CreatedEvent, DispatchMode.Emit, resolveArgs);
            foreach (var callback in callbacks)
            {
                try
                {
                    var returned = callback(invokeArgs);
                    Observe(
                        returned,
                        $"session \\"{entry.Id}\\": {CreatedEvent} listener rejected: ");
                }
                catch (Exception)
                {
                }
            }""")],
        # ⚠️ **同一个因、四个落点**：这一条改的是"`session/created` 的同步抛错不再
        # 否决发布"，凡是判"发布失败要回滚/要释放作用域"的判据都吃这一口 ⇒
        #   · E1（本片）—— 发布失败要否决发布、并把写句柄还回去。
        #   · `AConfigCreatePublishFailureSwallowsARejectingClose`（RollbackCloseTests）
        #   · `AThrowingSessionCreatedListenerDisposesTheScope`（AgentLoopFactoryTests）
        #   · `RollsBackWhenPublicationThrows`（AgentLoopFactoryTests）
        # 三条既有的都是**同一个因**（发布失败不再否决发布）⇒ 写进 `expected` 并注明，
        # 不改判据。
        [PUBLISH,
         "AConfigCreatePublishFailureSwallowsARejectingClose",
         "AThrowingSessionCreatedListenerDisposesTheScope",
         "RollsBackWhenPublicationThrows"],
    ),
    (
        # 调用方给的 cwd 不写进头：E2 当场红。
        # ⚠️ 这个落点**不在**恢复路上（恢复走 `Session.FromRestore` 直接吃 `restored.Meta`），
        # 所以它只碰得到 create 那一支 ⇒ 窄变异。
        # ⚠️ 两条既有判据跟着红，是**同一个因**（它们也读会话头里的 cwd）：
        # `ContainsAConfiguredFreshCreateFailureWithoutPersistence` 断言配置启动那条路
        # 造的会话头没有 cwd；`CreateLeavesNoLifecycleStateWhenSessionPreparationFails`
        # 断言准备失败时那条路的头也没带 cwd ⇒ 同一个因、三个落点，写进 `expected`。
        "M2 建头时丢掉调用方给的 cwd",
        [(SESSION_STORE, HEADER_CWD, """        return header with
        {
            Cwd = null,""")],
        [IDENTITY, "ContainsAConfiguredFreshCreateFailureWithoutPersistence",
         "CreateLeavesNoLifecycleStateWhenSessionPreparationFails"],
    ),
    (
        # 重复身份检查失效（`Prepare` 那道）：E3 当场红。
        # ⚠️ 本仓有两道重复检查：`Prepare`（造对象时）与 `Enter`（真正登记进 `_byId`）。
        # `Prepare` 那道只挡"已经在存储里的 id"；`Enter` 那道才是**发布时的真闸门**。
        # 这一条打 `Prepare` ⇒ 顺手验一下 E3 的牙到底挂在哪一道上（M7 打 `Enter`）。
        "M3 Prepare 的重复身份检查失效",
        [(SESSION_STORE, DUPLICATE_GUARD, """            if (false)
            {
                throw new InvalidOperationException($"session \\"{sessionId}\\" already exists");
            }""")],
        [DUPLICATE],
    ),
    (
        # `Enter` 里那道登记闸门失效：**E3 反而绿**（`Prepare` 那道先拦住了）。
        # 红的是既有的 `LetsTheFinalEnterArbitrateConcurrentSameIdCreation`
        # （并发同 id ⇒ 只走 `Enter` 那道闸门）。
        # ⇒ **E3 对 `Enter` 这道闸门没有牙齿**（双闸门如实记：§246 那条教训的又一次实例）。
        # 这一条的 `expected` 写那条既有判据，**不是**写 E3。
        "M7 Enter 的登记闸门失效",
        [(SESSION_STORE, ENTER_GUARD, """            if (false)
            {
                throw new InvalidOperationException($"session \\"{id}\\" already exists");
            }""")],
        ["LetsTheFinalEnterArbitrateConcurrentSameIdCreation"],
    ),

    (
        # 后缀不补写：种子与活回合都不落盘 ⇒ E4 当场红。
        # E6 也可能跟着红（盘上什么都没有 ⇒ `stat` 是 undefined ⇒ E6 的第一格反而绿），
        # 所以 E6 那一格不在这个变异的 `expected` 里。
        # ⚠️ 第一版写成 `if (false)` ⇒ **编译失败**（CS0162：检测到无法访问的代码）。
        # 宽变异里的"判断反转"不能写成恒假条件 ⇒ 改成 `suffix.Count == 0`（永假但编译器不知道）。
        "M4 后缀不补写（种子与活回合不落盘）",
        [(AGENT_LOOP, APPEND_SUFFIX, """        var suffix = session.SnapshotEvents(new SessionLogOffset(stored.StoredCount));
        if (suffix.Count == 0)
        {
            await stored.Handle.AppendAsync(suffix).ConfigureAwait(false);
        }""")],
        # ⚠️ **同一个因、八个落点**：这一条改的是"种子与活回合的落盘补写"，
        # 凡是判"落盘后读得回来"的判据都吃这一口 ⇒
        #   · E4（本片）—— 种子与活回合耐久落盘。
        #   · `ARejectingFinalWriterCloseReleasesTheRegistriesThenRejectsDisposal`
        #   · `AResumedSessionStoresItsRepairSuffixDurablyBeforePublication`
        #   · `ASeedAppendFailureClosesTheFreshWriteHandleAndRethrows`
        #   · `ASeedAppendFailureSwallowsARejectingClose`
        #   · `ResumeAppendsInterruptedTurnClosersDurablyThroughTheHandle`
        #   · `ResumeClosesAnInterruptedToolCallDurably`
        #   · `ResumeOverATornPhysicalTailContinuesFromTheCommittedPrefix`
        # 七条既有的都是**同一个因**（后缀不补写）⇒ 写进 `expected` 并注明。
        [DURABLE,
         "ARejectingFinalWriterCloseReleasesTheRegistriesThenRejectsDisposal",
         "AResumedSessionStoresItsRepairSuffixDurablyBeforePublication",
         "ASeedAppendFailureClosesTheFreshWriteHandleAndRethrows",
         "ASeedAppendFailureSwallowsARejectingClose",
         "ResumeAppendsInterruptedTurnClosersDurablyThroughTheHandle",
         "ResumeClosesAnInterruptedToolCallDurably",
         "ResumeOverATornPhysicalTailContinuesFromTheCommittedPrefix"],
    ),
    (
        # 存储 create 失败之后**把失败吞掉**（当"没有后端"处理）⇒ E5 当场红：
        # 第一格 `Assert.ThrowsAsync` 拿不到异常（创建"成功"了）。
        # ⚠️ 第一版落点选错了：改 `preparation.Dispose()` 那行 ⇒ **绿得有理**。
        # 原因是 `SessionPreparation` 的 `_release` 是 null（本仓的 `Prepare` 不传释放回调），
        # 释放它什么也不做 ⇒ "身份放掉了"根本不是靠它保证的。
        # `:258` 那一格真正的因是：**失败时 `SessionStore.Enter` 从没被调用** ⇒
        # 会话对象从未进 `_byId` ⇒ 同一个 id 当然能再建。
        # 所以要让这一格红，得让"失败"这件事**不发生**或**变成别的事**。
        "M5 存储创建失败被吞掉（当没有后端处理）",
        [(AGENT_LOOP, CREATE_STORED, """        try
        {
            var handle = signal is null
                ? await persistence.CreateAsync(session.Header, session.InheritedEventCount).ConfigureAwait(false)
                : await persistence.CreateAsync(session.Header, session.InheritedEventCount, signal.Token).ConfigureAwait(false);

            return new StoredSession(handle);
        }
        catch (Exception)
        {
            return null;
        }""")],
        [ROLLBACK],
    ),
    (
        # 补写后缀提前到装配**之前**：装配失败时种子已经进了盘上 ⇒ E6 当场红
        # （`stat` 有定义了，而且"失败的尝试留下了记录"）。
        # E4 仍绿——它判的是成功那条路上种子确实在盘上，提前写不影响它。
        # ⚠️ 第一版落点选错了（改的是"删掉补写"）⇒ 那等于 M4：E4 红、E6 反而绿
        # （盘上什么都没有 ⇒ `stat` 是 undefined ⇒ E6 的第一格通过）。
        # **E6 的牙齿是"什么时候写"，不是"写不写"** ⇒ 落点必须在装配之前。
        "M6 后缀补写提前到装配之前",
        [(AGENT_LOOP, SETUP_BEFORE_SUFFIX, """        using var owned = preparation;
        var session = owned.Session;

        await AppendUnstoredSuffixAsync(stored, session).ConfigureAwait(false);

        PreparedAgent prepared;""")],
        # ⚠️ **同一个因、三个落点**：这一条改的是"补写发生在装配**之前**"，
        # 于是失败的装配也把种子写进了盘上 ⇒ 凡是判"失败的尝试不留残留"的判据
        # 都吃这一口 ⇒
        #   · E6（本片）—— setup 失败后 `stat` 必须是 undefined、且 id 能再建。
        #   · `ASeedAppendFailureClosesTheFreshWriteHandleAndRethrows`
        #   · `ASeedAppendFailureSwallowsARejectingClose`
        # 两条既有的都是**同一个因**（提前补写）⇒ 写进 `expected` 并注明。
        [RESIDUE,
         "ASeedAppendFailureClosesTheFreshWriteHandleAndRethrows",
         "ASeedAppendFailureSwallowsARejectingClose"],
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
    total = int(re.search(r"Total:\s*(\d+)", base).group(1))
    if total < TOTAL_FLOOR:
        print(f"BASELINE TOO SMALL: Total={total} < floor {TOTAL_FLOOR} -- 报数口径可疑，先查 exe", flush=True)
        return 7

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
        (OUT.parent / f"mut-early-factory-{label.split()[0]}.txt").write_text(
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
    problems = 0
    for label, state, reds, expected in verdicts:
        missed = [name for name in expected if name not in reds]
        extra = [name for name in reds if name not in expected]
        if state != "RED" or missed or extra:
            problems += 1
        print(f"{label}: {state}", flush=True)
        print(f"    expected={expected}", flush=True)
        print(f"    missed={missed} extra={extra}", flush=True)

    reds = sum(1 for _label, state, _r, _e in verdicts if state == "RED")
    greens = sum(1 for _label, state, _r, _e in verdicts if state == "GREEN")
    print(f"\nRED={reds} GREEN={greens} OTHER={len(verdicts) - reds - greens}", flush=True)
    print(f"MUTATION SUITE: {'ALL DISCRIMINATING' if problems == 0 else f'{problems} PROBLEM(S)'}", flush=True)
    return 0 if problems == 0 else 8


if __name__ == "__main__":
    sys.exit(main())
