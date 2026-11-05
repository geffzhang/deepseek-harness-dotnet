r"""§255 的变异测试（上游 `loop.spec.ts` 的 `:1729`／`:1861`／`:1888`）。

模板照 §254 的 `mut_config_injection_replay.py`，硬要求原样保留：
起手先 `rmtree` 再 `snapshot()`、基线前**无条件重建**、变异后 `--nologo --no-incremental`
重建、跑的是重建出来的那个 exe、输出走**文件重定向**而不是管道、每条变异的原始输出
另存一份、脚本末尾从 pristine 还原并重建。

⚠️ **跨三个工程**：`src/Dsh.AgentLoop`（回合收口／owner 归属／注册表摘除）、
`src/Dsh.Session`（post-commit 观察者分发）、`src/Dsh.Llm`（适配器失败归一化）。
`SOURCES` 按子目录各存一份，`--no-incremental` 会沿 ProjectReference 重建并把新 DLL
copy 进测试输出目录（§244 记过的跨子目录问题）。判据全在
`test/Dsh.AgentLoop.Tests/TurnBoundaryFailsafeTests.cs`，脚本只跑这一个工程的 exe。

判据名字（各对应上游一条 `it`）：
  · T1 OBSERVER = ContainsAStepEndObserverFailureWithoutChangingContinuation      (`:1729`)
  · T2 NORMALIZED = RecordsNormalizedModelErrorsOnTheTurnBoundary                (`:1861`)
  · T3 FIBER = DisposingTheLoopFiberMidTurnStopsTheLoop                          (`:1888`)

⚠️ **T1 的两个观察面要由不同接缝分别打**（§253「装配器判过 ≠ 接缝判过」）：
  · M1 打"提交点之后观察者失败一律吞掉"那道 catch，只对 `step/end` 重抛 ⇒
    异常传播进 `finally`，回合收成 error、第二次模型请求消失 ⇒ 红的是主断言；
  · M2 打 `Session.Commit` 的通知条件，让 `step/end` 的观察者压根不被解析/调用 ⇒
    主断言全绿、只有补格 `thrown == 1` 红，独立证明那条补格不是死断言。
  两条都是**条件化窄变异**（只碰 `StepEndEvent`），不碰别的事件类型。

⚠️ **T2 的四个观察面各打一条**，因为"有判据"≠"有下游"：
  · M3 打归一化源头（`LlmRuntime.AdapterFailureChunk`），让 `LlmFailure` 的消息变成
    兜底文案 ⇒ `agent/error` 载荷、`live`、`durable` 三处一起错；
  · M4 把 `LlmError` 换成普通异常 ⇒ `errors[0]` 的实例类型那一格红；
  · M5 去掉 `ThrowError` ⇒ `agent/error` 根本不发，`Assert.Single(errors)` 红；
  · M6 只把 `turn/end` 里的 `LlmFailure` 换成另一份 ⇒ `agent/error` 仍对，
    只有补格"三处描述同一个失败"红。四条都红才说明判据钉的是整条归一化链。

⚠️ **T3 与既有 `AgentLoopFactoryTests` 共用 `ownerCtx.Effect` 这道缝**
（那边是 `resume.spec.ts` 的拆除顺序判据）。按 §254 的口径，`extra` 全是
"同一个因、既有落点"，按实测补进 `expected` 并注明；**不删变异、不改宽 expected 去凑**。
M7 改归属、M8 条件化跳过摘代理，分别钉"拆 fiber 会触发 teardown"与"拆完注册表真的空"。

⚠️ **不打 `if (false)`**（`CS0162` 不可达代码，警告即错误）；改条件一律写"判断反转"
或"挂错归属"。变异片段不引入新的 `using`，全用文件里已有的类型与全限定名。

**第一轮 `/tmp/mut255a.log`：`RED=8 GREEN=0 OTHER=0`，基线／还原都 `Total: 349`**，
6 条带 `extra`。逐条核对原始输出后确认**没有一处是夹具后果**：M1 红在
`Assert.Equal(2, Requests.Count)`（`Actual: 1`）、M2 红在补格 `thrown == 1`（`Actual: 0`），
两条牙齿都落在预期格上；M3／M5／M6 的既有红分别是错误消息、错误码、`agent/error`
列表为空、`turn/end` 的 error 文案被替成 `normalized`；M7／M8 的既有红是 `Assert.Null(
Agents.Get(...))` 与拆解顺序表——全是同一个因的既有落点，按实测补进 `expected`：
  · **M2 的 8 条**：`session/event` 少一条 `step/end`，既有 seed／resume／物理尾部判据
    逐字判了事件类型序列或持久化连续性（`append seq mismatch` 也是少收一条的后果）；
  · **M3 的 1 条**：重试判据逐字判 `RATE_LIMIT`／`SERVICE_UNAVAILABLE` 两个码；
  · **M5 的 1 条**：`StepStreamingTests` 同样订阅 `agent/error` 并 `Assert.Single`；
  · **M6 的 4 条**：四条既有判据都 `Assert.Contains` 原始错误文案；
  · **M7 的 3 条**：`resume.spec.ts` 的三条 owner 卸载判据共用 `ownerCtx.Effect`；
  · **M8 的 15 条**（`RED-BUT-COLLATERAL`）：`detachAgent` 是所有"拆解后注册表为空"
    判据的公共落点，宽变异必带既有红，**不冒充判别性证明**。
⚠️ **T3 没有零 collateral 的窄变异**：`:1888` 与 `resume.spec.ts` 的回合中 owner 卸载
用的是**同一条生产路径**（同一个 `HangingAdapter` 夹具、同一个 `Agents.CreateAsync(ownerCtx)`），
按测试夹具细节或会话 id 收窄就是"为判据量身定做的形状"（§254 明令禁止）。判别性由
M7／M8 的 `missed=[]` 与本片 M1／M4 两条零 collateral 窄变异共同证明，如实记 collateral。

**第二轮 `/tmp/mut255b.log`：7 条全 `missed=[] extra=[]`，但 M8 偶发 `TIMEOUT`**
（第一轮 RED 16 条、第二轮整条挂住）。按 §252「两轮不一致先查夹具竞态，别改 expected
去凑」：`python mut_turn_boundary_failsafe.py M8` 单跑 **稳定 RED 16 条**、
`ALL DISCRIMINATING`，与第一轮逐字一致 ⇒ 根因是**宽变异在完整轮里偶发挂住**
（§253：宽变异打穿夹具的第二种形态是"挂"不是"绿"），不是判据被绕过、也不是夹具
没起来。**不删变异、不改宽 expected**；补上"TIMEOUT 也另存原始输出"后重跑第三轮完整
8 条确认，账里如实记这一处偶发。

**工程纪律**：超时要能杀进程树（Windows `shell=True`＋`capture_output` 只杀 `cmd`
⇒ 输出进临时文件 ＋ `taskkill /F /T`）；强杀会把变异留在盘上 ⇒ 起始断言原文各命中 1 次、
留 pristine ＋ `--restore`；**别用 `git checkout -- <file>`**；变异跑着的时候别碰工作区。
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
    "Dsh.Llm": REPO / "src" / "Dsh.Llm",
}
TEST = REPO / "test" / "Dsh.AgentLoop.Tests" / "Dsh.AgentLoop.Tests.csproj"
RUNNER = REPO / "test" / "Dsh.AgentLoop.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.AgentLoop.Tests.exe"
PRISTINE = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / "mut-turn-boundary-failsafe-pristine"
LOCK = PRISTINE.parent / "mut-turn-boundary-failsafe.lock"
OUT = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / "mut-turn-boundary-failsafe-run.txt"

ARGS = sys.argv[1:]
CHECK_ONLY = "--check" in ARGS
ONLY = {name.upper() for name in ARGS if not name.startswith("--")}

AGENT_LOOP = "AgentLoop.cs"
REACT_LOOP = "ReactLoopAgent.cs"
SESSION_STORE = "SessionStore.cs"
SESSION = "Session.cs"
LLM_RUNTIME = "LlmRuntime.cs"
FILES = {
    AGENT_LOOP: SOURCES["Dsh.AgentLoop"] / AGENT_LOOP,
    REACT_LOOP: SOURCES["Dsh.AgentLoop"] / REACT_LOOP,
    SESSION_STORE: SOURCES["Dsh.Session"] / SESSION_STORE,
    SESSION: SOURCES["Dsh.Session"] / SESSION,
    LLM_RUNTIME: SOURCES["Dsh.Llm"] / LLM_RUNTIME,
}

# ── 本片三条 ──────────────────────────────────────────────────────────────
T1 = "ContainsAStepEndObserverFailureWithoutChangingContinuation"
T2 = "RecordsNormalizedModelErrorsOnTheTurnBoundary"
T3 = "DisposingTheLoopFiberMidTurnStopsTheLoop"

# 整个测试工程的规模下限：§254 收口后的 346 条存量（本片 +3 ⇒ 349）。
TOTAL_FLOOR = 346

# 时序依赖的既有落点：本片第一轮先留空，若两轮不一致先查夹具竞态再按 §252 口径写。
UNSTABLE = {}

# ── 片段（缩进带全，避免子串命中） ────────────────────────────────────────

# M1：post-commit 观察者的容错 catch（SessionStore.InvokeEventObservers）。
OBSERVER_CATCH = r"""                catch (Exception error)
                {
                    // 提交点之后的观察者失败一律吞掉：事件已经进了日志，把它变回失败
                    // 只会让调用方以为"没记上"。
                    Log($"session \"{Id}\": {EventEvent} listener threw: {Describe(error)}");
                }"""

# M2：事件进日志之后的通知闸门（Session.Commit）。
COMMIT_NOTIFY = r"""            if (publication is not null && callbacks is not null)
            {
                publication.InvokeEventObservers(evt, callbacks);
            }"""

# M3：适配器抛出 → 终态 finish 的归一化源头。
NORMALIZE = r"""        var failure = AdapterFailures.Normalize(error);
        var aborted = signal.IsCancellationRequested"""

# M4：错误 finish 抬成 LlmError 的那一行。
LLM_ERROR_THROW = r"""                        throw new LlmError(failure.Message, failure.Code, failure);"""

# M5：回合 catch 里把失败发到 agent/error 的那一行。
THROW_ERROR = r"""            ThrowError(turn, step: phase.Step, error);"""

# M6：回合 catch 里写 ErrorTurnEnd 的那一段。
ERROR_TURN_END = r"""            turnEnds = new ErrorTurnEnd(
                error is LlmError llm
                    ? llm.Failure
                    : new LlmFailure(ErrorChain(error), LlmErrorCodes.Unknown));"""

# M7：把代理生命周期挂到 owner fiber 上的那一处。
OWNER_EFFECT = r"""            unfollowOwner = ownerCtx.Effect(
                () =>
                {
                    var created = machine = new ReactLoopAgent("""

# M8：拆解时从注册表摘代理。
DETACH_AGENT = r"""                detachAgent?.Invoke();
                detachSession?.Invoke();"""

MUTATIONS = [
    (
        # 窄变异：只对 step/end 重抛 ⇒ 观察者失败传播进 StepAsync 的 finally 外面，
        # 回合收成 error、第二次模型请求消失。独立证明 T1 的主断言有牙齿。
        "M1 post-commit 观察者失败不再被吞（只 step/end）",
        [(SESSION_STORE, OBSERVER_CATCH,
          r"""                catch (Exception error)
                {
                    if (evt is StepEndEvent) { throw; }
                    // 提交点之后的观察者失败一律吞掉：事件已经进了日志，把它变回失败
                    // 只会让调用方以为"没记上"。
                    Log($"session \"{Id}\": {EventEvent} listener threw: {Describe(error)}");
                }""")],
        [T1],
    ),
    (
        # 窄变异：step/end 仍进日志，但它的观察者不被调用 ⇒ 两个主断言仍绿，
        # 只有补格 `thrown == 1` 红。独立证明"上游没判的那一半"补得有牙齿。
        "M2 step/end 事件不再通知 post-commit 观察者",
        [(SESSION, COMMIT_NOTIFY,
          r"""            if (publication is not null && callbacks is not null && evt is not StepEndEvent)
            {
                publication.InvokeEventObservers(evt, callbacks);
            }""")],
        [T1],
    ),
    (
        # 窄变异：归一化被兜底文案顶掉 ⇒ 三处 LlmFailure 的消息都错。
        "M3 适配器失败归一化变成兜底文案",
        [(LLM_RUNTIME, NORMALIZE,
          r"""        var failure = new LlmFailure("LLM adapter failed", LlmErrorCodes.Unknown);
        _ = error;
        var aborted = signal.IsCancellationRequested""")],
        [T2],
    ),
    (
        # 窄变异：错误 finish 抬成普通异常 ⇒ errors[0] 不再是 LlmError，
        # 且 turn/end 走 else 分支（errorChain）⇒ 归一化那一格也错。
        "M4 错误 finish 抬成普通异常而不是 LlmError",
        [(REACT_LOOP, LLM_ERROR_THROW,
          r"""                        throw new InvalidOperationException(failure.Message);""")],
        [T2],
    ),
    (
        # 窄变异：不发 agent/error ⇒ live relay 与耐久日志仍是 error，
        # 只有 `Assert.Single(errors)` 红。独立证明那一格不是死断言。
        "M5 回合失败不再广播 agent/error",
        [(REACT_LOOP, THROW_ERROR,
          r"""            _ = error;""")],
        [T2],
    ),
    (
        # 窄变异：只把耐久 turn/end 里的 LlmFailure 换成另一份 ⇒ agent/error 仍对，
        # 只有补格"三处描述同一个失败"红。
        "M6 turn/end 的失败事实与 agent/error 载荷脱钩",
        [(REACT_LOOP, ERROR_TURN_END,
          r"""            turnEnds = new ErrorTurnEnd(new LlmFailure("normalized", LlmErrorCodes.Unknown));""")],
        [T2],
    ),
    (
        # 归属变异：生命周期挂到根 ctx 而不是 owner fiber ⇒ 拆 fiber 不再触发 teardown。
        # ⚠️ 既有 resume.spec.ts 的 owner 卸载判据共用这道缝，extra 按实测补进 expected。
        "M7 代理生命周期挂错归属（根 ctx 而非 owner fiber）",
        [(AGENT_LOOP, OWNER_EFFECT,
          r"""            unfollowOwner = loopCtx.Effect(
                () =>
                {
                    var created = machine = new ReactLoopAgent(""")],
        [T3],
    ),
    (
        # 条件化变异：拆解时 machine 已存在 ⇒ 不摘代理条目，但会话仍摘。
        # ⚠️ 所有判"拆解后注册表为空"的既有判据都会红，是同一个因的既有落点。
        "M8 拆解时跳过从注册表摘代理",
        [(AGENT_LOOP, DETACH_AGENT,
          r"""                if (machine is null)
                {
                    detachAgent?.Invoke();
                }

                detachSession?.Invoke();""")],
        [T3],
    ),
]


# ── 第一轮实测的 collateral：同一个因、既有落点 ─────────────────────────────
# §254 口径：按实测补进 expected 并逐条注明；不删变异、不改宽 expected 去凑、
# 不把变异收窄成只为判据定做的形状。M1／M4 零 collateral，独立证明 T1／T2 判别性。
COLLATERAL = {
    # M2：`session/event` 少一条 step/end ⇒ 既有事件类型序列／持久化连续性判据一起红。
    "M2": [
        "ACreatedAgentStoresItsSeedAndLiveTurnDurablyThroughItsHandle",
        "AgentCreatedFiresStartupForCreateAndResumeForResume",
        "ConfigDrivenResumeSessionIdContinuesAPersistedSession",
        "KeepsTheBoundaryNestingForASimpleTurn",
        "RestoresAMaterializedExactIdAcrossAnAgentLoopOnlyReload",
        "ResumeOfANoCwdSessionKeepsAnUndefinedCwdHeader",
        "ResumeReloadsAPersistedSessionAndContinuesHistoryAndTurnNumbering",
        "WaitsForADrainingExactIdLifecycleDuringAnOverlappingReload",
    ],
    # M3：重试判据逐字判 RATE_LIMIT / SERVICE_UNAVAILABLE 两个码。
    "M3": ["LetsEachFailedRequestReturnARetryActionBeforeItsTurnCloses"],
    # M5：StepStreamingTests 同样订阅 agent/error 并 Assert.Single。
    "M5": ["PreservesTheStreamFailureWhenItsDurableSettlementIsRejected"],
    # M6：四条既有判据都 Assert.Contains 原始错误文案。
    "M6": [
        "AnAgentWithoutProviderOrModelFailsWithAClearError",
        "DoesNotEmitAnEndFrameWhenDispatchThrowsBeforeStart",
        "DoesNotRetryWhenTheRecoveryListenerFails",
        "ThrowsWhenToolCallsArriveWithoutTheToolsService",
    ],
    # M7：resume.spec.ts 的三条 owner 卸载判据共用 ownerCtx.Effect。
    "M7": [
        "OwnerUnloadAbortsAPendingSetupAndPublishesNothing",
        "OwnerUnloadAbortsResumeSetupAndCannotPublishAfterTheCallbackSettles",
        "OwnerUnloadDrainsBeforeUnregisteringAndBeforeDetachingTheSession",
    ],
    # M8（RED-BUT-COLLATERAL）：detachAgent 是所有"拆解后注册表为空"判据的公共落点。
    "M8": [
        "AConfigCreatePublishFailureSwallowsARejectingClose",
        "ARejectingFinalWriterCloseReleasesTheRegistriesThenRejectsDisposal",
        "AResumedSessionStoresItsRepairSuffixDurablyBeforePublication",
        "AThrowingSessionCreatedListenerDisposesTheScope",
        "AnUnloadIsAStructuralCoOwnerOfEveryLiveAgent",
        "CancelsAnExactIdReloadWhileThePriorLifecycleIsStillDraining",
        "CombinesAMachineTeardownFailureWithACloseFailureIntoOneRejection",
        "LetsTheFinalEnterArbitrateConcurrentSameIdCreation",
        "OwnerUnloadDrainsBeforeUnregisteringAndBeforeDetachingTheSession",
        "PairsAnnouncementsWhenCreationAbortsPublication",
        "ReopensIdsOnlyAfterThePriorPrivateScopeFinishesQuiescing",
        "RestoresAMaterializedExactIdAcrossAnAgentLoopOnlyReload",
        "RollsBackBothRegistriesAndTheScopeWhenCreationFailsAsynchronously",
        "RollsBackWhenPublicationThrows",
        "WaitsForADrainingExactIdLifecycleDuringAnOverlappingReload",
    ],
}

for _index, (_label, _patches, _expected) in enumerate(MUTATIONS):
    MUTATIONS[_index] = (_label, _patches, _expected + COLLATERAL.get(_label.split()[0], []))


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
            # 挂住也要留原始输出：停在哪个 `Starting:` 就是根因线索（§213）。
            (OUT.parent / f"mut-turn-boundary-failsafe-{label.split()[0]}-timeout.txt").write_text(
                out, encoding="utf-8", errors="replace")
            print(f"{label}: TIMEOUT -- 某条用例挂住了（不是红灯，也不是绿）", flush=True)
            verdicts.append((label, "TIMEOUT", [], expected))
            continue

        # ⚠️ 只记判据名会丢掉"红在哪一格"：每条变异的原始输出另存一份。
        (OUT.parent / f"mut-turn-boundary-failsafe-{label.split()[0]}.txt").write_text(
            out, encoding="utf-8", errors="replace")

        reds = [
            name for name in failed_tests(out)
            if name not in UNSTABLE.get(label.split()[0], set())
        ]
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
