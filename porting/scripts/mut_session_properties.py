r"""§275 的变异测试（上游 `packages/core/session/tests/properties.spec.ts` 的
`:115`／`:126`／`:136`，`describe('Session properties')` 里的三条）。

模板照 §272 的 `mut_derived_message_cache.py`，硬要求原样保留：
起手先 `rmtree` 再 `snapshot()`、基线前**无条件重建**、变异后 `--nologo --no-incremental`
重建、跑的是重建出来的那个 exe、输出走**文件重定向**而不是管道、每条变异的原始输出
另存一份（`TIMEOUT`／构建失败也另存）、脚本末尾从 pristine 还原并重建。

⚠️ **本片只在 `src/Dsh.Session` 一份 pristine（27 个 `.cs`）里**，改到三个源文件：
`Session.cs`（构造末尾的 end-seed 闸门、seed 循环、FirstLiveSeq）、
`SurfaceFold.cs`（append 节点与非 surface 事件的分支）、
`SessionSurfaceGuards.cs`（单事件投影）。只跑 `Dsh.Session.Tests.exe`
⇒ `extra` 来源被限定在该工程内。

判据名字（各对应上游一条 `it`）：
  · T1 REPLAY = ReplayFromSeedReproducesTheDerivedHistoryIdentically          (`:115`)
  · T2 IDEM   = ReplayingALogThatAlreadyEndsInEndSeedAddsNoFurtherMarker     (`:126`)
  · T3 NOISE  = NonMessageEventsNeverAffectDerivedHistoryAtAnyInterleaving   (`:136`)

⚠️⚠️ **本片最要紧的一条判据：先问「这一刻有没有落差」。**
T1／T3 都是「两边对称比较」（original vs replayed、clean vs withNoise）。
凡是对称地改 `DeriveMessages()`、或改 `SessionEventSnapshot.Capture`
（它同时被 `AppendCore` 与 seed 循环调用）⇒ **两边一起变、绿得有理**。
有落差的方向只有三类：
  ① **只有 replay 才走**：`Session.Create` 构造末尾 `:225-229` 的 end-seed 追加闸门
     与 `:139-169` 的 seed 循环（M1／M2／M3／M4／M7／M8）；
  ② **只有「含噪声」才走**：`SurfaceFold.ApplyPlan` 的 append 分支按相邻节点 seq
     是否连续决定要不要加节点（M5）—— clean 的消息序列连续、withNoise 不连续；
  ③ **只有逐事件投影 oracle 才走**：oracle 不经过 `Nodes` 折叠（M5 同时打中它）；
  ④ 非消息事件被折进表面且投影成消息（M6，两个 patch 合起来才有落差）。

⚠️ `COLLATERAL` 逐轮按实测点名补，不预判、不改宽 `expected` 去凑。
**判别性由 M1（零 collateral、只红 T2）独立钉住幂等闸门，
M5（唯一一条同因既有落点）独立钉住 T1 的 oracle 分岔与 T3 的噪声落差，
M2／M3／M7／M8 在「只有 replay 才走」的四条不同接缝上各自独立红。
M4／M6 是宽变异，标 `RED-BUT-COLLATERAL`，不冒充判别性证明。**

⚠️ **第二轮实测（/tmp/mut275b.log）**：M1–M5／M7／M8 七条全
`missed=[] extra=[]`；只剩 M6 的 11 条 `extra`。按堆栈逐条确认同因：
`Assert.Null` 拿到 `UserMessage`（单事件投影）、`Assert.Single` 拿到 2 条、
`Assert.Empty` 非空、派生条数 3→4／2→3、`Assert.Contains` 的替换区间文案变化，
全部来自「TurnStart 也进表面且投影成一条消息」；T1／T2 一起红也同因
（新建 `UserMessage` 的 id 每次不同 ⇒ `Project` 里那格逐位不等）。
⇒ 如实补 11 条，不改宽 `expected` 去躲、不删变异。

⚠️ **第一轮实测**：7 红 0 绿 1 `BUILD-FAILED`、七条 RED 全部 `missed=[]`。
· M6 第一版用条件表达式 `? new SurfacePlan.Append(evt.Seq) : null` ⇒
  `CS8604`（条件表达式把 `Append?` 推成可空、union 构造不收）⇒ 改成显式 `if`。
· M1 第一版恒真闸门把 `ExplicitlyEmptySeed_GetsAResumeMarker_...` 也打红
  （它的 `reopened` 长度只有 1）⇒ 按「判别性要窄到只碰一条路」收窄成
  「末尾是 marker **且**日志长度 > 1 才补」，空 seed 特例不受影响。
· 其余五条的 `extra` 全是同因既有判据（见 `COLLATERAL` 逐条注释），
  按实测补、不预判；M1／M6 因变异文本改过，第二轮照新日志重收。

⚠️ **四层自愈沿用 §261–§274**：BASELINE／变异轮 `TIMEOUT`／RESTORE 各有一次自愈
重跑并另存首次真实输出；`FLAKY` 已知偶发族 ＋ **`c294_names(out)` 按症状族**
识别两种固定串。`extra` 全为偶发才自愈重跑，
**重跑后仍有 extra 如实记、真红抹不掉**。

⚠️ 不打 `if (false)`（`CS0162` 不可达代码，警告即错误）；变异片段不引入新的 `using`
（M4 用完全限定名 `Dsh.Ai.Messages`／`Dsh.Ai.TextBlock`）。
**构建失败只看退出码**并另存原始输出。
"""

import os
import re
import shutil
import subprocess
import sys
from pathlib import Path

REPO = Path(r"E:\GitHub\deepseek-harness-dotnet")
SOURCES = {
    "Dsh.Session": REPO / "src" / "Dsh.Session",
}
TEST = REPO / "test" / "Dsh.Session.Tests" / "Dsh.Session.Tests.csproj"
RUNNER = REPO / "test" / "Dsh.Session.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.Session.Tests.exe"
STEM = "mut-session-properties"
PRISTINE = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / (STEM + "-pristine")
LOCK = PRISTINE.parent / (STEM + ".lock")
OUT = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / (STEM + "-run.txt")

ARGS = sys.argv[1:]
CHECK_ONLY = "--check" in ARGS
ONLY = {name.upper() for name in ARGS if not name.startswith("--")}

SESSION = "Session.cs"
FOLD = "SurfaceFold.cs"
GUARDS = "SessionSurfaceGuards.cs"
FILES = {
    SESSION: SOURCES["Dsh.Session"] / SESSION,
    FOLD: SOURCES["Dsh.Session"] / FOLD,
    GUARDS: SOURCES["Dsh.Session"] / GUARDS,
}

T1 = "ReplayFromSeedReproducesTheDerivedHistoryIdentically"
T2 = "ReplayingALogThatAlreadyEndsInEndSeedAddsNoFurtherMarker"
T3 = "NonMessageEventsNeverAffectDerivedHistoryAtAnyInterleaving"

# §272 收口后的 335 条存量（本片 +3 ⇒ 338）。
TOTAL_FLOOR = 335

UNSTABLE = {}

# ⚠️ 已知冷构建偶发落点（§261–§274 实测，跨工程沿用）；
# 真正的兜底是骨架里的 `c294_names(out)` **按症状族**识别。
FLAKY = {
    "SuppressesAConfiguredResumeFailureThatLandsAfterTeardown",
    "RendersACodedErrorThrownFromAPlugin",
    "ACompletedRecoveryWithoutAnActionLeavesTheFailedTurnTerminal",
    "WhenIdleResolvesForAWaiterWhoseAwaitedRunFails",
    "AFullFinishErrorReachesEveryObserverWithItsFiveFields",
    "AnAbortedFinishStillEndsTheTurnAsAnErrorCodedAborted",
    "AFinishErrorWithoutACodeEndsTheTurnAsUnknown",
    "RejectsADirectTurnInvocationWithoutADriverReservation",
    "ClosesAnEnteredTurnAsBlockedWhenItsNextStepIsRejected",
}

# ── 片段（缩进带全，避免子串命中） ────────────────────────────────────────

# 构造末尾的幂等闸门（唯一）。
IDEMPOTENT_GATE = r"""            && (_log.Count == 0 || _log[^1] is not SessionEndSeedEvent))"""

# 构造末尾追加的那条恢复标记（唯一）。
APPEND_MARKER = r"""            Append(new SessionEndSeedEvent());"""

# seed 循环把脱钩后的事件放进日志（唯一）。
ADD_SEED_EVENT = r"""                _log.Add(snapshot);"""

# 构造时记下的第一个 live 序号（唯一）。
FIRST_LIVE = r"""        FirstLiveSeq = new SessionLogOffset(_log.Count);"""

# append 计划落地（唯一）。
APPEND_NODE = r"""            case SurfacePlan.Append append:
                state.Nodes.Add(append.Seq);
                return null;"""

# 非 surface 事件的分支（唯一）。
NO_SURFACE_OP = r"""        if (surfaceOp is not { } op)
        {
            return null;
        }"""

# 单事件投影的兜底臂（带上一臂作唯一上下文）。
PROJECTION_FALLBACK = r"""            ToolResultEvent tool => tool.Message,
            _ => null,"""

MUTATIONS = [
    (
        # ① replay 独有：末尾已是 end-seed、且日志长度 > 1 时也追加 ⇒
        # 只有 T2 会看见多出来的那条。T1 只重放一次（原行为本来也追加一条）⇒ 绿；
        # T3 不 replay ⇒ 绿。⚠️ 第一版写成恒真会连
        # `ExplicitlyEmptySeed_GetsAResumeMarker_...` 的 `reopened`（长度 1）一起打红
        # ⇒ 收窄成下面这个「长度 > 1」的形式，空 seed 特例不受影响。
        "M1 长度大于一的重开仍补标记",
        [(SESSION, IDEMPOTENT_GATE,
          r"""            && (_log.Count == 0 || _log[^1] is not SessionEndSeedEvent || _log.Count > 1))""")],
        [T2],
    ),
    (
        # ① replay 独有：补出来的标记写成 Inherited ⇒ T1 的「未继承」补格红，
        # T2 的末条 Inherited 补格红；事件序列在 once／twice 两边仍逐位一致。
        "M2 恢复标记写成已继承",
        [(SESSION, APPEND_MARKER,
          r"""            Append(new SessionEndSeedEvent(Inherited: true));""")],
        [T1, T2],
    ),
    (
        # ① replay 独有：补出来的不是 end-seed ⇒ 「重放恰好长一条 log-only 边界」
        # 与「once 末尾确实是 end-seed」两条正对照一起红。
        "M3 恢复标记换成回合开始事件",
        [(SESSION, APPEND_MARKER,
          r"""            Append(new TurnStartEvent(1));""")],
        [T1, T2],
    ),
    (
        # ① replay 独有、且只改 seed 循环（不碰 AppendCore 用的 Capture）⇒
        # 重放后的用户消息内容被换掉，而 original 不变：这才是 `:119` 的落差。
        # ⚠️ 改 Capture 本身是对称的（AppendCore 也调它）⇒ 必然绿得有理。
        "M4 seed 循环改写用户消息内容",
        [(SESSION, ADD_SEED_EVENT,
          r"""                _log.Add(snapshot is UserMessageEvent user
                    ? user with { Message = Dsh.Ai.Messages.CreateUserMessage([new Dsh.Ai.TextBlock("corrupted")]) }
                    : snapshot);""")],
        [T1, T2],
    ),
    (
        # ② 噪声存在才有落差：只有与上一个表面节点 seq 连续的消息才进表面。
        # clean 的消息相邻 ⇒ 不丢；withNoise 中间夹着非消息事件 ⇒ 丢消息 ⇒ T3 红。
        # ③ oracle 不经过 Nodes ⇒ original 的逐事件投影仍完整 ⇒ T1 的 oracle 补格红。
        # T2 只比事件序列与派生（两边同样丢）⇒ 绿。
        "M5 只有序号连续的消息才进表面",
        [(FOLD, APPEND_NODE,
          r"""            case SurfacePlan.Append append:
                if (state.Nodes.Count == 0 || append.Seq.Value == state.Nodes[^1].Value + 1)
                {
                    state.Nodes.Add(append.Seq);
                }

                return null;""")],
        [T1, T3],
    ),
    (
        # ④ 两个 patch 合起来才有落差：让 turn/start 既进表面、又投影成一条消息。
        # 只改 PlanEvent 时 DeriveEventMessage 对它返回 null ⇒ 派生不变 ⇒ 绿得有理。
        # clean 没有 turn/start、withNoise 有 ⇒ 只有 T3 红；
        # T1 的 original／replayed 都有噪声、oracle 也走同一个 guards ⇒ 绿；
        # T2 只比事件序列 ⇒ 绿。
        "M6 回合开始事件既进表面又投影成消息",
        # ⚠️ 第一版 `? new SurfacePlan.Append(evt.Seq) : null` 报 `CS8604`
        # （条件表达式推成 `Append?`，union 构造不收可空）⇒ 改成显式 `if`。
        [(FOLD, NO_SURFACE_OP,
          r"""        if (surfaceOp is not { } op)
        {
            if (evt is TurnStartEvent)
            {
                return new SurfacePlan.Append(evt.Seq);
            }

            return null;
        }"""),
         (GUARDS, PROJECTION_FALLBACK,
          r"""            ToolResultEvent tool => tool.Message,
            TurnStartEvent => Messages.CreateUserMessage([new TextBlock("noise")]),
            _ => null,""")],
        [T3],
    ),
    (
        # ① replay 独有：一次重放补两条边界 ⇒ 「恰好 +1」与 marker 恰好一条都红。
        "M7 一次重放补两条恢复标记",
        [(SESSION, APPEND_MARKER,
          r"""            Append(new SessionEndSeedEvent());
            Append(new SessionEndSeedEvent());""")],
        [T1, T2],
    ),
    (
        # ① replay 独有：FirstLiveSeq 多算一格 ⇒ T1 的「继承切点等于原日志长度」红；
        # T2 不判 FirstLiveSeq（本仓它会随重开前移，是形状差）⇒ 绿；T3 ⇒ 绿。
        "M8 继承切点多算一格",
        [(SESSION, FIRST_LIVE,
          r"""        FirstLiveSeq = new SessionLogOffset(_log.Count + 1);""")],
        [T1],
    ),
]

# ── 第一轮实测的 collateral：同一个因、既有落点 ─────────────────────────────
# /tmp/mut275a.log：7 红 0 绿 1 BUILD-FAILED（M6 编译失败），七条 RED 全部 missed=[]。
# 逐条按堆栈确认同因（不是偶发），按实测点名，不预判：
# · `ExplicitlyEmptySeed_GetsAResumeMarker_AndIsNotAFreshSession`：
#   既有的空 seed 重开判据，判 `Assert.Single(reopened.SnapshotEvents())`、
#   `FirstLiveSeq` 与 marker 形状 ⇒ M2／M3／M7（改 marker 本身）／M8（改 FirstLiveSeq）同因。
# · `SeededReplay_ReproducesTheHistoryAndAppendsOneMarker`：
#   判 `seq + 1`、`FirstLiveSeq`、末条 `SessionEndSeedEvent { Inherited: false }`
#   ⇒ M2／M3／M7／M8 同因；M4 则因它逐字段比 seed 里的用户消息内容。
# · `ASeedIsDetachedFromTheCallersListsToo`／
#   `Build_DerivesTheCompactedSurface_WhenTheCutLandsAfterTheReplacement`／
#   `Build_DerivesTheOriginalMessage_WhenTheCutLandsBeforeTheReplacement`／
#   `Fork_FromAnEarlierTurnBoundary_EvenWhenTheSourceHasAnOpenTail`／
#   `DerivedMessagesStayEqualToAScratchReplayAsTheLogGrows`／
#   `DerivedMessagesRebuildOnASurfaceReplaceAndStillMatchScratch`：
#   全部走 `Session.Create(id, seed)` 并读 seed 里的用户消息内容（§272 的
#   scratch oracle 也是这条路径）⇒ M4 同因。
# · `DeriveMessages_WalksTheSurface_NotTheRawLog`：
#   固定交错里消息之间夹着 TurnStart／AssistantAttempt ⇒ M5 的「序号不连续就丢节点」
#   直接把它也打红 ⇒ 同因。
# · `Fork_MarksABracketInheritedFromAStillRunningParent`／
#   `FreshSession_HasNoSeedMarker_AndFirstLiveSeqIsZero`：
#   都判 `FirstLiveSeq` ⇒ M8 同因。
# ⚠️ M1 与 M6 的变异文本在第二轮改过（收窄／修编译），第一轮红单不作数，
#   `COLLATERAL` 里先留空，第二轮照新日志重收，不把旧名字搬过来。
COLLATERAL = {
    "M2": [
        "ExplicitlyEmptySeed_GetsAResumeMarker_AndIsNotAFreshSession",
        "SeededReplay_ReproducesTheHistoryAndAppendsOneMarker",
    ],
    "M3": [
        "ExplicitlyEmptySeed_GetsAResumeMarker_AndIsNotAFreshSession",
        "SeededReplay_ReproducesTheHistoryAndAppendsOneMarker",
    ],
    "M4": [
        "ASeedIsDetachedFromTheCallersListsToo",
        "Build_DerivesTheCompactedSurface_WhenTheCutLandsAfterTheReplacement",
        "Build_DerivesTheOriginalMessage_WhenTheCutLandsBeforeTheReplacement",
        "DerivedMessagesRebuildOnASurfaceReplaceAndStillMatchScratch",
        "DerivedMessagesStayEqualToAScratchReplayAsTheLogGrows",
        "Fork_FromAnEarlierTurnBoundary_EvenWhenTheSourceHasAnOpenTail",
        "SeededReplay_ReproducesTheHistoryAndAppendsOneMarker",
    ],
    "M5": ["DeriveMessages_WalksTheSurface_NotTheRawLog"],
    # 第二轮实测：M6 是宽变异（连本片 T1／T2 也一起红），11 条 extra 全同因：
    # TurnStartEvent 被折进表面并在单事件投影里变成一条新建的 UserMessage。
    # ⚠️ 其中两条是本片判据，如实列入、不删；M6 标 RED-BUT-COLLATERAL。
    "M6": [
        "Build_LeavesAFailedAttemptOutOfTheDerivedHistory",
        "DeriveEventMessageProjectsUserAsIsAndEmptyNodesAsNothing",
        "DeriveMessagesReturnsAFreshArrayPerCall",
        "DeriveMessages_WalksTheSurface_NotTheRawLog",
        "DerivedMessagesRebuildOnASurfaceReplaceAndStillMatchScratch",
        "DerivedMessagesStayEqualToAScratchReplayAsTheLogGrows",
        "FoldReportsWhichEndOfAReplacementRangeIsMissing",
        "Fork_FromAnEarlierTurnBoundary_EvenWhenTheSourceHasAnOpenTail",
        "ReplayFromSeedReproducesTheDerivedHistoryIdentically",
        "ReplayingALogThatAlreadyEndsInEndSeedAddsNoFurtherMarker",
        "ReportsTheSameInvalidReplacementFailuresAsTheCompleteFold",
    ],
    "M7": [
        "ExplicitlyEmptySeed_GetsAResumeMarker_AndIsNotAFreshSession",
        "SeededReplay_ReproducesTheHistoryAndAppendsOneMarker",
    ],
    "M8": [
        "ExplicitlyEmptySeed_GetsAResumeMarker_AndIsNotAFreshSession",
        "Fork_MarksABracketInheritedFromAStillRunningParent",
        "FreshSession_HasNoSeedMarker_AndFirstLiveSeqIsZero",
        "SeededReplay_ReproducesTheHistoryAndAppendsOneMarker",
    ],
}

for _index, (_label, _patches, _expected) in enumerate(MUTATIONS):
    MUTATIONS[_index] = (_label, _patches, _expected + COLLATERAL.get(_label.split()[0], []))


def run(cmd, timeout=900, cwd=None):
    with open(OUT, "wb") as sink:
        try:
            done = subprocess.run(
                cmd, cwd=str(cwd or REPO), stdout=sink,
                stderr=subprocess.STDOUT, timeout=timeout)
        except subprocess.TimeoutExpired:
            for image in ("Dsh.AgentLoop.Tests.exe", "testhost.exe"):
                subprocess.run(["taskkill", "/F", "/IM", image], capture_output=True)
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


def c294_names(output):
    """本次输出里以 `service "llm" has no isolation label` 开头的 `[FAIL]` 判据名。

    ⚠️ `C294` 冷构建服务注册竞态的落点是随机的，按名字维护 `FLAKY` 永远补不全
    （§261 三轮、§263 三轮分别落在不同判据上）。改成**按症状**识别：只要这条
    `[FAIL]` 的失败信息是这个固定串，就当偶发处理，自愈重跑一次。
    """
    names = set()
    pending = None
    for line in output.splitlines():
        stripped = line.strip()
        if stripped.endswith("[FAIL]"):
            pending = stripped.split()[0].split("(")[0].split(".")[-1]
        elif pending is not None and (
                'service "llm" has no isolation label' in stripped
                or 'non-concurrent collections must have exclusive access' in stripped):
            names.add(pending)
            pending = None
        elif pending is not None and (
            stripped.startswith("Stack Trace:") or stripped.startswith("Finished:")):
            pending = None
    return names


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

    code, out = run(["dotnet", "build", str(TEST), "--nologo", "--no-incremental"])
    if code != 0:
        print("BASELINE BUILD FAILED -- aborting", flush=True)
        print(out[-3000:], flush=True)
        return 3

    code, out = run([str(RUNNER)], timeout=180, cwd=REPO)
    base = summary(out)

    def failed_count(text):
        match = re.search(r"Failed:\s*(\d+)", text or "")
        return int(match.group(1)) if match else None

    if code != 0 or base is None or failed_count(base) != 0:
        (OUT.parent / (STEM + "-baseline-first.txt")).write_text(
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
        print(f"BASELINE TOO SMALL: Total={total} < floor {TOTAL_FLOOR}", flush=True)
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
        if code != 0:
            errors = [line.strip() for line in out.splitlines() if "error" in line.lower()]
            (OUT.parent / (STEM + "-" + label.split()[0] + "-build.txt")).write_text(
                out, encoding="utf-8", errors="replace")
            print(f"{label}: BUILD FAILED -- {errors[:2]}", flush=True)
            verdicts.append((label, "BUILD-FAILED", [], expected))
            continue

        code, out = run([str(RUNNER)], timeout=180, cwd=REPO)
        if code == 124:
            tag = label.split()[0]
            (OUT.parent / (STEM + "-" + tag + "-timeout-first.txt")).write_text(
                out, encoding="utf-8", errors="replace")
            print(f"{label}: TIMEOUT RETRY -- 重跑一次 exe（首次输出已另存）", flush=True)
            code, out = run([str(RUNNER)], timeout=180, cwd=REPO)

        if code == 124:
            (OUT.parent / (STEM + "-" + label.split()[0] + "-timeout.txt")).write_text(
                out, encoding="utf-8", errors="replace")
            print(f"{label}: TIMEOUT -- 重跑仍挂住", flush=True)
            verdicts.append((label, "TIMEOUT", [], expected))
            continue

        tag = label.split()[0]

        def observed():
            return [name for name in failed_tests(out)
                    if name not in UNSTABLE.get(tag, set())]

        reds = observed()
        extra = [name for name in reds if name not in expected]
        # ⚠️ 按症状识别 `C294`：名字集合补不全随机落点（§261／§263 教训）。
        symptoms = c294_names(out)
        flaky = {name for name in extra if name in FLAKY or name in symptoms}
        if extra and len(flaky) == len(extra):
            (OUT.parent / (STEM + "-" + tag + "-flaky-first.txt")).write_text(
                out, encoding="utf-8", errors="replace")
            print(f"{label}: FLAKY RETRY -- extra 全为偶发 {sorted(flaky)}"
                  f"（症状命中 {len(symptoms)} 条），重跑一次 exe", flush=True)
            code, out = run([str(RUNNER)], timeout=180, cwd=REPO)
            reds = observed()
            extra = [name for name in reds if name not in expected]

        (OUT.parent / (STEM + "-" + tag + ".txt")).write_text(
            out, encoding="utf-8", errors="replace")

        state = "RED" if code != 0 or reds else "GREEN"
        missed = [name for name in expected if name not in reds]
        print(f"{label}: {state} | failed={reds} | missed={missed} | extra={extra}", flush=True)
        verdicts.append((label, state, reds, expected))

    restore()
    code, out = run(["dotnet", "build", str(TEST), "--nologo", "--no-incremental"])
    print(f"RESTORE BUILD: {'ok' if code == 0 else 'FAILED'}", flush=True)
    if code != 0:
        print(out[-3000:], flush=True)
        print("RESTORE TEST: skipped", flush=True)
    else:
        code, out = run([str(RUNNER)], timeout=180, cwd=REPO)
        restored = summary(out)
        if code != 0 or restored is None or failed_count(restored) != 0:
            (OUT.parent / (STEM + "-restore-first.txt")).write_text(
                out, encoding="utf-8", errors="replace")
            print("RESTORE RETRY -- 冷构建首跑偶发，重跑一次 exe（首次输出已另存）", flush=True)
            code, out = run([str(RUNNER)], timeout=180, cwd=REPO)
            restored = summary(out)
        print(f"RESTORE TEST: {restored or '<no summary line>'}", flush=True)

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
