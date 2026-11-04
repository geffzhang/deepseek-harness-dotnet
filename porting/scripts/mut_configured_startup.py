"""§239 的变异测试（`agent-loop/src/index.ts` 构造函数末尾的配置驱动启动：
`for (… of this.config.agents)` ＋ `restoreOrCreateConfigured` ＋ `waitForDrainingConfiguredIdentity`）。

模板照 §238 那份（`mut_agent_loop_factory.py`），五条硬要求原样保留：
先 `rmtree` 再 `snapshot()`、变异后 `--no-incremental` 重建、跑的是重建出来的那个 exe、
输出走**文件重定向**而不是管道、脚本末尾从 pristine 还原并重建。

本片与 §238 的三处不同：

1. **快照仍然覆盖整个 `src/Dsh.AgentLoop/*.cs`，而变异落在两个文件上**。
   这一片的判据有一条（`SuppressesTheConfiguredRestoreFailureReport…`）的牙齿长在
   `AgentLoopStartup.cs` 的上报器里，不在 `AgentLoop.cs`。
2. **基线是整个工程 295 条**（282 ＋ 本片 13）。配置驱动的启动从构造函数里发起，
   于是任何一条碰"创建/恢复"的判据都可能在变异下变红——判决表里如实记 `extra`。
3. ⚠️ **同一规则写了几遍，本片特别密**。"工厂不活跃就不许继续"这一条至少写在四处：
   `RestoreOrCreateConfiguredAsync` 的**两道** `IsActive()` 检查（wait 之后一处、失败之后一处）、
   `ResumeWithCoreAsync` 的 `agent loop is not active`、上报器自己的 `IsActive()` 闸门。
   删掉其中任一处，其余几处兜得住——**M10 与 M5 的绿就是这个形状**，理由见下。

实测（VERDICT TABLE）：**13 条变异 / 10 红 / 3 绿（各带理由）/ 0 挂住 / 0 编译失败**。
基线是**整个工程 295 条全绿**（282 ＋ 本片 13），还原后 295 条再跑一遍仍全绿。
覆盖按**去重后的判据名**数：13 条判据里被至少一条变异打红的有 **10** 条，两条没被打到，
原因写在这里免得下次当漏判：

  · `CancelsAnExactIdReloadWhileThePriorLifecycleIsStillDraining` **没有牙齿**：
    "取消之后不许补做"被两道闸门同时兜住（`_ownership` 不活跃 ⇒ `ResumeWithCoreAsync`
    自己抛 `agent loop is not active`；上报器又不再报），于是"把等待撤掉"与"不等"在
    这一条上长得一样。判据自己钉的三格（旧条目还在、取消之后仍然只有它、排干之后仍没有新的）
    在**任何一种"什么都没做"的实现**下都成立——这是它没有判别力的根。
  · `DisposingTheLoopTearsDownTheDeferredResumeBeforeTheBackendArrives` 同样**没有牙齿**：
    上游判的是**效果树的形状**（`loopFiber.getEffects()` 里 `agentLoop.resume(main)` 下面
    挂着 `ctx.plugin()`），本仓没有效果树枚举（`C363`），退而判"拆掉的工厂在后端到达后
    仍不发布"——而那条后果**已经被所有权闸门兜住了**：即使 resume 的 effect 没拆，
    迟到的那次恢复也会在 `ResumeWithCoreAsync` 里撞上 `agent loop is not active`。
    **M2 绿就是这个形状。**要给它牙齿得先有 `getEffects()`，那是 C363 的欠账。
  · `ContainsStartupAndObserverFailuresWhoseStringCoercionThrows` 只被 **M3／M12** 打，
    而两条都是宽变异（都落在"打开失败"这条路上）：它们打的是"失败不许被咽成新建"那半句。
    "渲染失败时不许再抛一次"那半句的牙齿在 `HarnessErrors.RenderChain` 的 `catch` 上
    （`src/Dsh.Ai/Errors.cs`，**不在本脚本的快照范围里**），要打它得另开一份 `Dsh.Ai` 的变异——
    本表不假装打过。

三格细节记在判决表下面：

  · **M5 绿（`missed`）不是漏判，是夹具里没有那条缝**：这条变异只查代理条目、不查会话条目。
    本仓的拆除顺序把"摘代理"与"摘会话"排在**同一个同步段**里（`DrainOrder` 那一条判据），
    于是两个条目之间没有可观察的时间窗——检查一半与检查两半在这份夹具上等价。
    会话条目单独存活的形态（`handle.dispose()` 晚于代理卸载）不在本片的配置启动路线上。
  · **M1 的失败形态是"断言没到"**：铸造 id 固定之后第二轮 `create` 撞
    `SessionAlreadyExistsException`，于是 `Eventually` 在 5 秒后抛 `TimeoutException`——
    红是红了，但那 5 秒是**判据的有界等待**在响，不是断言在响。有界等待是判据的一部分（§228）。
  · **M7 打中的是旧判据**（`AnInactiveOwnershipSuppressesBothTheLogAndTheEvent`，§185 那一片）：
    上报器自己的闸门早有判据，本片那条 `SuppressesTheConfiguredRestoreFailureReport…` 反而
    **绿**——它的牙齿长在 `RestoreOrCreateConfiguredAsync` 的 catch 侧闸门上（M11 一次两处
    才打得动）。**同一个因写两处，只删一处不算变异**（§238 M2 的同族）。

⚠️ **一条不配变异的说明**（`C362`）：上游用真 JSONL 后端 ＋ `vi.spyOn(open)` 打断
`open`；本仓 `JsonlSessionPersistence` 是 `sealed`，打断不了，于是夹具换成内存替身
（`FakePersistence`）。"替身会不会替上游的语义撒谎"这件事不在变异能判的范围里——
真后端自己的语义在 `Dsh.Session.Persistence.Jsonl.Tests` 里判过。所以这一片没有
"把后端换掉"的变异。

⚠️ **另一条不配变异的说明**：`WaitWhileActive` 写成 `await released.Task`（不看所有权）
会让 `CancelsAnExactIdReload…` 在 `await secondLoop.DisposeAsync()` 上**挂住**
（那条启动工作等 `released`，而测试要等 `DisposeAsync` 回来才放闸门）。
挂住不是红，跑一次要赔 600 秒超时，所以放不进判决表——只在这里写清。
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
PRISTINE = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / "mut-startup-pristine"
LOCK = PRISTINE.parent / "mut-startup.lock"
OUT = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / "mut-startup-run.txt"

ARGS = sys.argv[1:]
CHECK_ONLY = "--check" in ARGS
ONLY = {name.upper() for name in ARGS if not name.startswith("--")}

LOOP = "AgentLoop.cs"
STARTUP = "AgentLoopStartup.cs"

FILES = {LOOP: SOURCE / LOOP, STARTUP: SOURCE / STARTUP}

# ── 判据名字（只留最后一段，报告里好读） ──────────────────────────────────
RESTORES = "RestoresAMaterializedExactIdAcrossAnAgentLoopOnlyReload"
WAITSDRAIN = "WaitsForADrainingExactIdLifecycleDuringAnOverlappingReload"
CANCELDRAIN = "CancelsAnExactIdReloadWhileThePriorLifecycleIsStillDraining"
FRESHCREATEFAIL = "ContainsAConfiguredFreshCreateFailureWithoutPersistence"
OPENFAIL = "ContainsAnExactIdPersistenceOpenFailure"
UNRENDERABLE = "ContainsStartupAndObserverFailuresWhoseStringCoercionThrows"
ABANDONED = "AbandonsAnExactIdOpenThatLaterSettlesWhenDisposalStarts"
DEFERRED = "DisposingTheLoopTearsDownTheDeferredResumeBeforeTheBackendArrives"
FRESHID = "ConfigDrivenCreateUsesAFreshSessionPerRun"
RESUMECONT = "ConfigDrivenResumeSessionIdContinuesAPersistedSession"
RESUMEMISS = "ConfigDrivenResumeOfAMissingSessionIsContained"
SUPPRESS = "SuppressesTheConfiguredRestoreFailureReportOnceTheLoopIsDisposed"

# 上报器自己的闸门在 §185 那一片就有判据；本片 M7 打中的是它，不是本片那条。
REPORTER_LOG = "AnInactiveOwnershipSuppressesBothTheLogAndTheEvent"

# ── 片段 ────────────────────────────────────────────────────────────────
MINTED_ID = """                var configuredId = agent.SessionId
                    ?? new SessionId($"{agent.ConfigId}-session-{Guid.NewGuid():D}");"""

RESUME_TEARDOWN = """        for (var index = _resumeEffects.Count - 1; index >= 0; index--)
        {
            await _resumeEffects[index].DisposeAsync().ConfigureAwait(false);
        }"""

FALLBACK_ONLY_NOTFOUND = """            if (error is not SessionPersistenceNotFoundException)
            {
                throw;
            }"""

WAIT_FOR_DRAIN = """        await WaitForDrainingConfiguredIdentityAsync(ownerCtx, sessionId).ConfigureAwait(false);
        if (!_ownership.IsActive())"""

WAIT_GUARD_HEAD = """        if (_agents.Get(sessionId) is null && _sessions.Get(sessionId) is null)
        {
            return;
        }"""

WAIT_GUARD_RECHECK = """            if (_agents.Get(sessionId) is null && _sessions.Get(sessionId) is null)
            {
                released.TrySetResult();
            }"""

RESUME_ACTION = """            _startupReporter.Report(agent.ConfigId, ConfiguredStartupAction.Resume, resumeId, error);"""

CREATE_REPORTS = """            _ = await CreateAsync(id, agent.Options, meta).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            _startupReporter.Report(agent.ConfigId, ConfiguredStartupAction.Restore, id, error);
        }"""

ABANDONED_HANDLE = """                handle = await AbortRaces.CallAsync(
                    () => persistence.OpenAsync(id, SessionAccess.Write, fused.Signal.Token),
                    fused.Signal,
                    id,
                    abandoned => _ = CloseQuietlyAsync(abandoned)).ConfigureAwait(false);"""

POST_WAIT_ACTIVE = """        await WaitForDrainingConfiguredIdentityAsync(ownerCtx, sessionId).ConfigureAwait(false);
        if (!_ownership.IsActive())
        {
            return;
        }"""

REPORTER_ACTIVE = """        if (!_ownership.IsActive())
        {
            return;
        }"""

CATCH_ACTIVE = """        catch (Exception error)
        {
            if (!_ownership.IsActive())
            {
                return;
            }

            if (error is not SessionPersistenceNotFoundException)"""

RESUME_ID_LINE = """                ResumeSessionId = resumeId,"""

RESUME_OR_CREATE = """            _ = await ResumeWithAsync(ownerCtx, persistence, new ResumeAgentOptions
            {
                ResumeSessionId = sessionId,
                AgentOptions = agentOptions,
            }).ConfigureAwait(false);
            return;"""

MUTATIONS = [
    (
        "M1 铸造的会话 id 固定（去掉 uuid）",
        [(LOOP, MINTED_ID, """                var configuredId = agent.SessionId
                    ?? new SessionId($"{agent.ConfigId}-session");""")],
        [FRESHID],
    ),
    (
        "M2 拆解不拆延后恢复那几条 effect",
        [(LOOP, RESUME_TEARDOWN, """        for (var index = -1; index >= 0; index--)
        {
            await _resumeEffects[index].DisposeAsync().ConfigureAwait(false);
        }""")],
        [],
    ),
    (
        "M3 任何打开失败都回落创建（不只 NotFound）",
        [(LOOP, FALLBACK_ONLY_NOTFOUND, """            _ = error;""")],
        [OPENFAIL, UNRENDERABLE],
    ),
    (
        "M4 恢复前不等同 id 的旧生命周期排空",
        [(LOOP, WAIT_FOR_DRAIN, """        if (!_ownership.IsActive())""")],
        [WAITSDRAIN],
    ),
    (
        "M5 等排干时只查代理条目（会话条目不算）",
        [
            (LOOP, WAIT_GUARD_HEAD, """        if (_agents.Get(sessionId) is null)
        {
            return;
        }"""),
            (LOOP, WAIT_GUARD_RECHECK, """            if (_agents.Get(sessionId) is null)
            {
                released.TrySetResult();
            }"""),
        ],
        [WAITSDRAIN],
    ),
    (
        "M6 延后恢复失败的动作用 restore 报（不是 resume）",
        [(LOOP, RESUME_ACTION, """            _startupReporter.Report(agent.ConfigId, ConfiguredStartupAction.Restore, resumeId, error);""")],
        [RESUMEMISS],
    ),
    (
        "M7 上报器不看所有权",
        [(STARTUP, REPORTER_ACTIVE, """        _ = _ownership;""")],
        [REPORTER_LOG],
    ),
    (
        "M8 纯创建那条路的失败不上报",
        [(LOOP, CREATE_REPORTS, """            _ = await CreateAsync(id, agent.Options, meta).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            _ = error;
        }""")],
        [FRESHCREATEFAIL],
    ),
    (
        "M9 迟到的那次打开不关句柄",
        [(LOOP, ABANDONED_HANDLE, """                handle = await AbortRaces.CallAsync(
                    () => persistence.OpenAsync(id, SessionAccess.Write, fused.Signal.Token),
                    fused.Signal,
                    id,
                    static _ => { }).ConfigureAwait(false);""")],
        [ABANDONED],
    ),
    (
        # ⚠️ 预期绿：同一规则写了好几遍（双闸门），删这一处其余兜得住。
        "M10 排干之后不看所有权就继续（预期绿：prepare/上报器兜底）",
        [(LOOP, POST_WAIT_ACTIVE, """        await WaitForDrainingConfiguredIdentityAsync(ownerCtx, sessionId).ConfigureAwait(false);""")],
        [],
    ),
    (
        # 一个因、两个落点：catch 侧的闸门与上报器的闸门是同一句话。
        "M11 所有权不活跃时照样上报（catch 侧 ＋ 上报器两处一起拆）",
        [
            (LOOP, CATCH_ACTIVE, """        catch (Exception error)
        {
            if (error is not SessionPersistenceNotFoundException)"""),
            (STARTUP, REPORTER_ACTIVE, """        _ = _ownership;"""),
        ],
        [SUPPRESS],
    ),
    (
        "M12 恢复那条路退化成纯创建",
        [(LOOP, RESUME_OR_CREATE, """            _ = await CreateAsync(sessionId, agentOptions, meta).ConfigureAwait(false);
            return;""")],
        [RESTORES, WAITSDRAIN, OPENFAIL, UNRENDERABLE, ABANDONED],
    ),
    (
        # 上游注释点名的那条错法：把 resume 也走成"新造一个 id"。
        # ⚠️ 它只红 RESUMECONT 不红 RESUMEMISS：上报时用的标签还是 `resumeId`（原样），
        # 只有真正去恢复的那个 id 被换掉了 ⇒ "缺那个会话"的文案照样对。M6 打的正是那一格。
        "M13 延后恢复也铸造新 id（不复用 resumeSessionId）",
        [(LOOP, RESUME_ID_LINE, """                ResumeSessionId = new SessionId($"{agent.ConfigId}-session-{Guid.NewGuid():D}"),""")],
        [RESUMECONT],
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
        # ⚠️ 重建失败时**不许**再去跑那个 exe：产物已经被 --no-incremental 清掉，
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
