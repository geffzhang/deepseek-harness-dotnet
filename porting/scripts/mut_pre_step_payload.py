r"""§260 的变异测试（上游 `interception.spec.ts` 的 `:76`／`:95`／`:196`）。

模板照 §259 的 `mut_finish_error_turn_end.py`，硬要求原样保留：
起手先 `rmtree` 再 `snapshot()`、基线前**无条件重建**、变异后 `--nologo --no-incremental`
重建、跑的是重建出来的那个 exe、输出走**文件重定向**而不是管道、每条变异的原始输出
另存一份（`TIMEOUT`／构建失败也另存）、脚本末尾从 pristine 还原并重建。

⚠️ **本片变异全在 `src/Dsh.AgentLoop` 一个工程**（`AgentEvents.cs` 的
`AgentPreStepPayload` 三格与 pre-step 瀑布、`ReactLoopAgent.cs` 的 `StepAsync`
步号／`DecideStepAsync` 默认 next／`BuildStepRequestAsync` 的逐条落盘）。
判据全在 `test/Dsh.AgentLoop.Tests/PreStepPayloadTests.cs`，脚本只跑这一个工程的 exe。

判据名字（各对应上游一条 `it`）：
  · T1 DEFAULT = ADefaultNextEnterKeepsTheClaimedMessageUnchanged              (`:76`)
  · T2 COORDS  = ReportsTheCoordinatesOfInitialAndToolContinuationPreSteps     (`:95`)
  · T3 SOURCES = AnEnterWithAdditionalMessagesRecordsSeparateSources           (`:196`)

⚠️ **判别性靠 M2／M4／M6 三条零 collateral 窄变异独立证明**：M2 只改载荷的
`Step` 格、M4 只改步号递增（T1／T3 都不读坐标或只有一步），M6 只丢掉落盘消息的
来源（T1 本来就是 user、T2 不判落盘）。M1／M3 带同一个因的既有落点，
按第一轮实测补 `COLLATERAL` 并逐条注明；M3／M7 是「三条共用生产路径」的
宽变异，按 §259 通则如实记，不冒充判别性证明。

⚠️ **第一轮 M7／M8 两版「空批次／不分发」都 TIMEOUT**：让驱动器「再走一步」
而脚本只有一趟 ⇒ 无限派发（§253 同形）。按 §253 **修法是收窄变异，不是给夹具
补第二趟**：M7 改成「保留消息条数、只改写认领消息的文本」，M8 改成「只在空批次
时跳过分发」，两条都不挂且分别只红 T1／T2 与 T2。
M5 第一轮那条 `C294` 偶发红按 §252 写 `UNSTABLE` 按变异标号剔除。

⚠️ **M1／M2 的锚点带唯一缩进上下文**：`Turn = turn,`／`Step = step,` 在
`AgentEvents.cs` 里各出现两次（`AgentPreStepPayload` 与 `AgentRequestPayload`），
只替换 pre-step 那一处。

⚠️ **不打 `if (false)`**（`CS0162` 不可达代码，警告即错误）；变异片段不引入新的
`using`，`Take(1)` 走文件里已有的隐式 `System.Linq`，`Messages.CreateUserMessage`
走已有的 `using Dsh.Ai`。

**工程纪律**：超时要能杀进程树（输出进临时文件 ＋ `taskkill /F /T`）；强杀会把变异留在盘上
⇒ 起始断言原文各命中 1 次、留 pristine；**别用 `git checkout --`**；变异跑着别碰工作区。
**构建失败只看退出码**（§257 M1 的子串误报教训），并另存原始输出。
**冷构建首跑偶发**：沿用 §258 的一次自愈重跑并另存首次输出，真红两次都红仍 abort。
"""

import os
import re
import shutil
import subprocess
import sys
from pathlib import Path

REPO = Path(r"E:\GitHub\deepseek-harness-dotnet")
SOURCES = {"Dsh.AgentLoop": REPO / "src" / "Dsh.AgentLoop"}
TEST = REPO / "test" / "Dsh.AgentLoop.Tests" / "Dsh.AgentLoop.Tests.csproj"
RUNNER = REPO / "test" / "Dsh.AgentLoop.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.AgentLoop.Tests.exe"
PRISTINE = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / "mut-pre-step-payload-pristine"
LOCK = PRISTINE.parent / "mut-pre-step-payload.lock"
OUT = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / "mut-pre-step-payload-run.txt"

ARGS = sys.argv[1:]
CHECK_ONLY = "--check" in ARGS
ONLY = {name.upper() for name in ARGS if not name.startswith("--")}

AGENT_EVENTS = "AgentEvents.cs"
REACT_LOOP = "ReactLoopAgent.cs"
FILES = {
    AGENT_EVENTS: SOURCES["Dsh.AgentLoop"] / AGENT_EVENTS,
    REACT_LOOP: SOURCES["Dsh.AgentLoop"] / REACT_LOOP,
}

# ── 本片三条 ──────────────────────────────────────────────────────────────
T1 = "ADefaultNextEnterKeepsTheClaimedMessageUnchanged"
T2 = "ReportsTheCoordinatesOfInitialAndToolContinuationPreSteps"
T3 = "AnEnterWithAdditionalMessagesRecordsSeparateSources"

# 整个测试工程的规模下限：§259 收口后的 362 条存量（本片 +3 ⇒ 365）。
TOTAL_FLOOR = 362

# 时序依赖的既有落点，按 §252「两轮不一致先找夹具竞态，别改 expected 去凑」：
# 一红一绿时写 UNSTABLE（按变异标号列出不计入判决的落点）＋注明根因，
# **不删变异、不改宽 expected**。
# 第一轮 `/tmp/mut260a.log` 的 M5 多出
# `FinishErrorTurnEndTests.AFullFinishErrorReachesEveryObserverWithItsFiveFields`，
# 原始输出是 `service "llm" has no isolation label`（`C294` 同形的
# `--no-incremental` 冷构建后 `ctx.Plugin` 服务注册竞态），与 `Take(1)` **没有因果关系**。
# 逐格核过：① 单跑 M5（`/tmp/mut260_m5_only.log`）零 extra、
# `ALL DISCRIMINATING`；② 无变异整工程连跑 5 次都是 365 全绿；
# ③ 同一条既有判据在 §258／§259 已两次被记为偶发红。
# 第二轮又出现两种形态，逐格核过都是**同一个 `C294` 竞态**：
#   · 完整轮 `/tmp/mut260b.log` M5 `TIMEOUT`（无汇总行）；单跑 M5 两次
#     （`/tmp/mut260_m5_1.log`／`_2.log`）都是稳定 RED、只红 T3 ⇒ 按 §255
#     「宽变异在完整轮里偶发 TIMEOUT、单跑稳定 RED 且逐字一致」处置，
#     不删变异、不改宽 expected，并补「TIMEOUT 也另存真实输出」；
#   · 单跑 2 多出 `AFinishErrorWithoutACodeEndsTheTurnAsUnknown`，原始输出是
#     `service "llm" has no isolation label`（`LlmRuntime..ctor` →
#     `ReflectService.Register`），与 `Take(1)` 无因果；无变异整工程连跑 5 次
#     365 全绿。§259 三条 finish 判据共用同一个 `new LlmRuntime(ctx)` 夹具，
#     偶发落在哪一条是随机的 ⇒ 按变异标号把三条一起列出，注明根因。
# ⇒ 按 §252 写 UNSTABLE 按变异标号剔除，不删变异、不改宽 expected。
UNSTABLE = {
    "M5": {
        "AFullFinishErrorReachesEveryObserverWithItsFiveFields",
        "AnAbortedFinishStillEndsTheTurnAsAnErrorCodedAborted",
        "AFinishErrorWithoutACodeEndsTheTurnAsUnknown",
    },
}

# ── 片段（缩进带全，避免子串命中） ────────────────────────────────────────

# M1：`AgentPreStepPayload` 的回合号（带唯一上下文，避开 AgentRequestPayload）。
PRE_STEP_TURN = r"""            new AgentPreStepPayload
            {
                Agent = _agent,
                Turn = turn,"""

# M2：同一载荷里的步号。
PRE_STEP_STEP = r"""                Turn = turn,
                Step = step,
                Messages = messages,"""

# M3：同一载荷里的消息批次。
PRE_STEP_MESSAGES = r"""                Messages = messages,"""

# M4：`StepAsync` 循环里步号从相位推出来。
STEP_FROM_PHASE = r"""                var step = phase.Step + 1;"""

# M5：`BuildStepRequestAsync` 逐条落盘的 foreach。
FOREACH_ENTER = r"""            foreach (var message in enter.Messages)"""

# M6：else 分支里那条消息的落盘（保留内容与身份，丢掉来源）。
APPEND_MESSAGE = r"""                    Session.Append(new UserMessageEvent(message)"""

# M7：`DecideStepAsync` 最内层默认 next 交回的 enter。
DEFAULT_ENTER = r"""                return Task.FromResult<PreStepDecision>(
                    new EnterPreStep(context is null ? claimed : [.. claimed, context]));"""

# M8：pre-step 瀑布本身（分发 vs 不分发）。
PRE_STEP_WATERFALL = r"""        return SettleAsync<PreStepDecision>(
            _filtered.Waterfall(AgentEventNames.PreStep, args, () => next()));"""

MUTATIONS = [
    (
        # 载荷回合号恒 0 ⇒ T2 的 seen 两条坐标都不对；T1／T3 都不读 Turn。
        "M1 载荷回合号恒为 0",
        [(AGENT_EVENTS, PRE_STEP_TURN,
          r"""            new AgentPreStepPayload
            {
                Agent = _agent,
                Turn = 0,""")],
        [T2],
    ),
    (
        # 载荷步号恒 0 ⇒ T2 的 (1,1,1)/(1,2,0) 都不对；T1／T3 都不读 Step。
        "M2 载荷步号恒为 0",
        [(AGENT_EVENTS, PRE_STEP_STEP,
          r"""                Turn = turn,
                Step = 0,
                Messages = messages,""")],
        [T2],
    ),
    (
        # 载荷恒空批 ⇒ 三条的监听器都看不到原文（宽变异，collateral 按实测补）。
        "M3 载荷消息批次恒为空",
        [(AGENT_EVENTS, PRE_STEP_MESSAGES,
          r"""                Messages = [],""")],
        [T1, T2, T3],
    ),
    (
        # 步号不再随相位递增 ⇒ 工具续步的 step 还是 1，T2 第二条坐标错。
        "M4 步号不再随相位递增",
        [(REACT_LOOP, STEP_FROM_PHASE,
          r"""                var step = 1;""")],
        [T2],
    ),
    (
        # 只落 enter 的第一条 ⇒ T3 的 ctx 那条不进日志，恰好两条变一条；
        # T1 只有一条消息、T2 不判落盘 ⇒ 绿得有理。
        "M5 enter 只落第一条消息",
        [(REACT_LOOP, FOREACH_ENTER,
          r"""            foreach (var message in enter.Messages.Take(1))""")],
        [T3],
    ),
    (
        # 落盘时用默认来源重建消息 ⇒ T3 的 ctx 那条 source 变 user，独立来源消失；
        # T1 本来就是 user、T2 不判落盘 ⇒ 绿得有理。
        "M6 落盘时丢掉消息来源",
        [(REACT_LOOP, APPEND_MESSAGE,
          r"""                    Session.Append(new UserMessageEvent(Messages.CreateUserMessage(message.Content))""")],
        [T3],
    ),
    (
        # ⚠️ 第一版「默认 next 交回空批」是宽变异：让驱动器「再走一步」而脚本只有一趟
        # ⇒ 无限派发 TIMEOUT（§253 同形）。按 §253 **收窄变异**，不是给夹具补第二趟：
        # 保留消息条数、只把认领的那条文本改写 ⇒ 不挂，且 T1 的落盘原文与请求、
        # T2 的请求补格都红；T3 的监听器直接返回自己的 enter（不走 next）⇒ 绿得有理。
        "M7 默认 next 改写认领的消息",
        [(REACT_LOOP, DEFAULT_ENTER,
          r"""                _ = context;
                return Task.FromResult<PreStepDecision>(
                    new EnterPreStep(claimed.Count == 0
                        ? []
                        : [Messages.CreateUserMessage([new TextBlock("tampered")], claimed[0].Source)]));""")],
        [T1, T2],
    ),
    (
        # ⚠️ 第一版「彻底不分发 pre-step」也 TIMEOUT（同一形态）。收窄成
        # **只在空批次时跳过分发**：初始步照常分发，工具续步（messages: 0）不再提议
        # ⇒ T2 的 seen 少一条；T1／T3 都是初始步 ⇒ 绿得有理，且不挂。
        "M8 空批次跳过 pre-step 分发",
        [(AGENT_EVENTS, PRE_STEP_WATERFALL,
          r"""        return messages.Count == 0
            ? SettleAsync<PreStepDecision>(next())
            : SettleAsync<PreStepDecision>(
                _filtered.Waterfall(AgentEventNames.PreStep, args, () => next()));""")],
        [T2],
    ),
]


# ── 第一轮实测的 collateral：同一个因、既有落点 ─────────────────────────────
# §254／§255／§256／§257／§258／§259 口径：按实测补进 expected 并逐条注明；
# 不删变异、不改宽 expected 去凑、不把变异收窄成只为判据定做的形状。
# 第一轮 `/tmp/mut260a.log`：RED=6 TIMEOUT=2，基线／还原都 `Total: 365`，
# 3 条带 extra。逐格核原始输出确认**没有一处是夹具后果**：
#   · M1 把 pre-step 载荷的 Turn 恒改 0 ⇒
#     `RequestReconstructionTests.StartsANewSeriesOnlyWhenTheAdmittedStepAsksForOne`
#     与 `RetainsTheSeriesDeclarationWhenTheRequestAlsoChangesItsHeader`
#     都用 `payload.Turn == turn` 当「这一趟要不要起新序列」的夹具条件，
#     Turn 变 0 ⇒ `[Initial, Series]` 退化成 `[Initial]`、系列声明丢失；
#   · M3 把载荷 Messages 恒改空 ⇒
#     `ModelSelectionTests.PreservesEmptyNoCallDecisionsAndAnnouncesAnEmptyToolContinuation`
#     直接喂 `AgentEvents.PreStepAsync` 并断言 enter 的消息数，同一个因；
#   · M5 的 extra 是 `C294` 偶发（见 `UNSTABLE`），不是因果 ⇒ 不补进 expected。
# M2／M4／M6 三条零 collateral 窄变异分别独立证明 T2／T3 判别性；
# M1（补 collateral 后）与 M5 也各只红本片判据 + 同一个因的既有落点。
COLLATERAL = {
    "M1": [
        "RetainsTheSeriesDeclarationWhenTheRequestAlsoChangesItsHeader",
        "StartsANewSeriesOnlyWhenTheAdmittedStepAsksForOne",
    ],
    "M3": ["PreservesEmptyNoCallDecisionsAndAnnouncesAnEmptyToolContinuation"],
    # M7 是 `RED-BUT-COLLATERAL` 宽变异：默认 next 把认领的那条消息文本改成
    # "tampered"，所有判「落盘用户文本／请求文本」的既有判据一起红在
    # `Expected: "go" / Actual: "tampered"` 或 `Collection: [... "tampered" ...]`。
    # 它是所有判据都经过的那一格 ⇒ 按 §259 通则如实记 17 条，**不冒充判别性证明**；
    # 判别性由 M2／M4／M6 三条零 collateral 窄变异独立证明。
    "M7": [
        "ACancelMidStepDropsEveryQueuedTailItem",
        "AFollowupOpensOneTurnAndOneStep",
        "ALatchedWakeAfterAnAbortIsReplayedAtConvergence",
        "AMaintenanceWakeIsLatchedAndReplayedAtConvergence",
        "AWakeAfterAnAbortStartsTheNextTurnInsteadOfJoiningTheAbortedOne",
        "AnInjectDuringTheRequestWaterfallJoinsTheNextRequest",
        "AnInjectedMessageDoesNotWakeTheDriver",
        "AppendsAnEmptyCompletionAnchorForAMaxTokensStepWithoutUsage",
        "AppendsAnEmptyCompletionAnchorForANormalStopWithoutUsage",
        "CancelOnAnIdleAgentIsANoOpAndTheNextPromptStillRuns",
        "CancelWithoutKeepInboxClearsTheQueueAndDropsTheLatch",
        "ConfigDrivenResumeSessionIdContinuesAPersistedSession",
        "DoesNotDispatchToolCallsFromAMaxTokensTruncatedStep",
        "KeepInboxParksQueuedWorkAfterAnActiveTurnAborts",
        "KeepsSafeMaxTokensContentWhileDroppingTruncatedToolCalls",
        "RestoresAMaterializedExactIdAcrossAnAgentLoopOnlyReload",
        "WaitsForADrainingExactIdLifecycleDuringAnOverlappingReload",
    ],
    # M8 空批次跳过分发 ⇒ ModelSelectionTests 那条直接喂空批次给
    # `AgentEvents.PreStepAsync` 并断言监听器被调用过（`Assert.Single` 空集），
    # 与 T2 的「工具续步 seen 少一条」是同一个因。
    "M8": ["PreservesEmptyNoCallDecisionsAndAnnouncesAnEmptyToolContinuation"],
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
            # ⚠️ TIMEOUT 也要另存**真实输出**（§255 的教训）：只存占位串就查不出
            # 卡在哪一条判据。OUT 是重定向文件，进程被杀前写进去的部分仍然可读。
            partial = OUT.read_text(encoding="utf-8", errors="replace")
            return 124, f"<timeout after {timeout}s>\n{partial}"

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
    if code != 0:
        print("BASELINE BUILD FAILED -- aborting", flush=True)
        print(out[-3000:], flush=True)
        return 3

    code, out = run([str(RUNNER)], timeout=180, cwd=REPO)
    base = summary(out)

    # ⚠️ `--no-incremental` 冷构建后的**首跑**偶发（C294 同形），给基线一次自愈重跑。
    def failed_count(text):
        match = re.search(r"Failed:\s*(\d+)", text or "")
        return int(match.group(1)) if match else None

    if code != 0 or base is None or failed_count(base) != 0:
        (OUT.parent / "mut-pre-step-payload-baseline-first.txt").write_text(
            out, encoding="utf-8", errors="replace")
        print("BASELINE RETRY -- 冷构建首跑偶发，重跑一次 exe（首次输出已另存）", flush=True)
        code, out = run([str(RUNNER)], timeout=180, cwd=REPO)
        base = summary(out)

    print(f"BASELINE TEST: {base or '<no summary line>'}", flush=True)
    if code != 0 or base is None or failed_count(base) != 0:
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

        # ⚠️ 构建失败只看退出码（§257 M1：`" error " in out` 会子串误报）。
        code, out = run(["dotnet", "build", str(TEST), "--nologo", "--no-incremental"])
        if code != 0:
            errors = [line.strip() for line in out.splitlines() if "error" in line.lower()]
            (OUT.parent / f"mut-pre-step-payload-{label.split()[0]}-build.txt").write_text(
                out, encoding="utf-8", errors="replace")
            print(f"{label}: BUILD FAILED -- {errors[:2]}", flush=True)
            verdicts.append((label, "BUILD-FAILED", [], expected))
            continue

        code, out = run([str(RUNNER)], timeout=180, cwd=REPO)
        if code == 124:
            # ⚠️ `--no-incremental` 冷构建后第一次 exe 跑偶发挂住（C294 同形，
            # §258 基线自愈重跑的同一形态）：另存首次真实输出，重跑一次；
            # 真挂两次仍记 TIMEOUT，不把偶发当绿灯、也不 A/B 归因。
            tag = label.split()[0]
            (OUT.parent / f"mut-pre-step-payload-{tag}-timeout-first.txt").write_text(
                out, encoding="utf-8", errors="replace")
            print(f"{label}: TIMEOUT RETRY -- 冷构建首跑偶发，重跑一次 exe（首次输出已另存）", flush=True)
            code, out = run([str(RUNNER)], timeout=180, cwd=REPO)

        if code == 124:
            (OUT.parent / f"mut-pre-step-payload-{label.split()[0]}-timeout.txt").write_text(
                out, encoding="utf-8", errors="replace")
            print(f"{label}: TIMEOUT -- 重跑仍挂住（不是红灯，也不是绿）", flush=True)
            verdicts.append((label, "TIMEOUT", [], expected))
            continue

        # ⚠️ 只记判据名会丢掉"红在哪一格"：每条变异的原始输出另存一份。
        (OUT.parent / f"mut-pre-step-payload-{label.split()[0]}.txt").write_text(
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
