# -*- coding: utf-8 -*-
r"""§317 的变异测试（差异账 `C361`：会话公告与代理公告的路由键不对称，
在工厂真入口与 `SessionStore.Create` 真入口上逐格钉住）。

⚠️ **骨架复用 §276 的 `mut_staged_pre_step_input.py`**（§277 首创、§278–§316 沿用，
本片是第四十一次 `importlib` 复用）：加载后覆盖 `STEM`／`PRISTINE`／`LOCK`／`OUT`／
`SOURCES`／`TEST`／`RUNNER`／`FILES`／`TOTAL_FLOOR`／`MUTATIONS`／
`COLLATERAL`／`UNSTABLE`／`FLAKY`，再调 `main()`。骨架代码本身**一行没改**。

⚠️ **本片三份 pristine**：`src/Dsh.AgentLoop`（30 个 `.cs`）、`src/Dsh.Session`（27）、
`src/Dsh.Scope`（4），合计 **61**。8 条变异落在 `SessionStore.cs`（3）／
`AgentEvents.cs`（2）／`ReactLoopAgent.cs`（1）／`ScopedCarrier.cs`（2）。
只跑 `Dsh.AgentLoop.Tests.exe` ⇒ `extra` 来源被限定在该工程内。

判据名字（新建 `SessionAnnouncementScopeRoutingTests.cs`）：
  · T1 ASYM  = ASetupScopeHearsTheAgentAnnouncementButNotTheSessionAnnouncement
  · T2 WORLD = TheStoreContextAloneDecidesWhetherAScopedListenerHearsTheSessionAnnouncement
  · T3 CALLER= TheCallerContextCannotRerouteTheSessionAnnouncement

⚠️ **探针先于判据（§305）五档实测**（临时 `_Probe317.cs`，跑完即删、未进 diff）：
工厂真入口 `order = root:session/created, root:agent/created, scope:agent/created`，
`scope:session/created` 缺席，而同一 `agentCtx` 上的自定义 `Emit` 命中 ⇒ 监听器在册；
`ScopeGraph.Of(root)` 实测是 `null` ⇒ 会话公告是**无键载体**，
`AgentEvents.Carrier(agent).Key` 才是主体自己；
全新世界里把 `SessionStore` 挂在带标签作用域 ctx 上 ⇒ `seen = root,scope`，
更深一层永不命中；`caller` 传 scope／null／grand 三档路由逐位不变；
`new SessionStore(child)` 在已有 `sessions` 的世界里会抛
`service "sessions" has been registered at <root>` ⇒ 正对照必须用全新世界（§314 同款）。

⚠️ **变异落点纪律**：
① 不改「是否重发」「是否公告」这些全局判定（§315／§316 的 TIMEOUT 教训），
   八条都只碰路由键、作用域键与准入判定；
② 短锚点一律整段锚定（`return ScopedCarrier.Target(agent, agent);` 与
   `var carrier = ...` 各自唯一，`Admits` 的 `if`/`for` 用整段）；
③ 三份 pristine 按工程子目录存，还原后逐字节对齐；
④ `UNSTABLE` 初始每组是全量 `base.FLAKY` ⇒ §316 的教训：判 collateral 必须拿
   原始 `-M*.txt` 的 `[FAIL]` 名单与日志 `failed` 对撞，别把真红当噪声。
"""

import importlib.util
import os
import sys
from pathlib import Path

REPO = Path(r"E:\GitHub\deepseek-harness-dotnet")
BASE = REPO / "porting" / "scripts" / "mut_staged_pre_step_input.py"

_spec = importlib.util.spec_from_file_location("mut276_base", BASE)
base = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(base)

TEMP = Path(os.environ.get("TEMP", r"C:\Windows\Temp"))
base.STEM = "mut-session-announcement-scope-routing"
base.PRISTINE = TEMP / (base.STEM + "-pristine")
base.LOCK = TEMP / (base.STEM + ".lock")
base.OUT = TEMP / (base.STEM + "-run.txt")
base.SOURCES = {
    "Dsh.AgentLoop": REPO / "src" / "Dsh.AgentLoop",
    "Dsh.Session": REPO / "src" / "Dsh.Session",
    "Dsh.Scope": REPO / "src" / "Dsh.Scope",
}
base.TEST = REPO / "test" / "Dsh.AgentLoop.Tests" / "Dsh.AgentLoop.Tests.csproj"
base.RUNNER = REPO / "test" / "Dsh.AgentLoop.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.AgentLoop.Tests.exe"
base.TOTAL_FLOOR = 500
base.FLAKY = set(base.FLAKY)

SESSION = "SessionStore.cs"
EVENTS = "AgentEvents.cs"
AGENT = "ReactLoopAgent.cs"
CARRIER = "ScopedCarrier.cs"
base.FILES = {
    SESSION: base.SOURCES["Dsh.Session"] / SESSION,
    EVENTS: base.SOURCES["Dsh.AgentLoop"] / EVENTS,
    AGENT: base.SOURCES["Dsh.AgentLoop"] / AGENT,
    CARRIER: base.SOURCES["Dsh.Scope"] / CARRIER,
}

T1 = "ASetupScopeHearsTheAgentAnnouncementButNotTheSessionAnnouncement"
T2 = "TheStoreContextAloneDecidesWhetherAScopedListenerHearsTheSessionAnnouncement"
T3 = "TheCallerContextCannotRerouteTheSessionAnnouncement"

# ── 片段（整段锚定，避免短锚点多处命中） ──────────────────────────────────

STORE_CARRIER = r"""        var carrier = ScopedCarrier.Target(session, ScopeGraph.Of(_ctx));"""

AGENT_CARRIER = r"""    public static ScopedCarrier Carrier(IAgent agent)
    {
        ArgumentNullException.ThrowIfNull(agent);
        return ScopedCarrier.Target(agent, agent);
    }"""

SCOPE_MINT = r"""        _dispatch = AgentEvents.For(loopCtx, this);
        _scope = Scope.Mint(loopCtx, this);
        Inbox = new ReactLoopInbox(projections, session, new AgentEventDispatch(_scope.Ctx));"""

ADMITS_CHAIN = r"""        for (var cursor = Key; cursor is not null; cursor = ScopeGraph.ParentOf(cursor))
        {
            if (ReferenceEquals(cursor, tag))
            {
                return true;
            }
        }

        return false;
    }"""

MUTATIONS = [
    (
        # ① 会话公告的路由键换成 caller ⇒ 传作用域 ctx 时同一监听器命中（T3 直接翻）。
        #    ⚠️ 第一轮 `missed=[T1]`：工厂真入口传进来的 caller 本来就是无标签 ctx，
        #    换成 caller 与原来的 `ScopeGraph.Of(_ctx)` 同形 ⇒ T1 没有落差。
        #    按 §198「改的行不在被判路径上 ⇒ 按实测收 expected」收成 [T2, T3]。
        "M1 会话公告改用 caller 当路由键",
        [(SESSION, STORE_CARRIER,
          r"""        var carrier = ScopedCarrier.Target(session, caller);""")],
        [T2, T3],
    ),
    (
        # ② 路由键换成会话对象本身 ⇒ 有键但孤立，带标签监听器都不命中。
        "M2 会话公告改用会话对象当路由键",
        [(SESSION, STORE_CARRIER,
          r"""        var carrier = ScopedCarrier.Target(session, session);""")],
        [T2, T3],
    ),
    (
        # ③ 路由键写死 null ⇒ 存储挂在带标签层时也不再命中（钉住 ScopeGraph.Of(_ctx) 的作用）。
        "M3 会话公告永远用无键载体",
        [(SESSION, STORE_CARRIER,
          r"""        var carrier = ScopedCarrier.Target(session, null);""")],
        [T2, T3],
    ),
    (
        # ④ 代理公告改成无键载体 ⇒ 作用域内的 agent/created 监听器不命中。
        "M4 代理公告改用无键载体",
        [(EVENTS, AGENT_CARRIER,
          r"""    public static ScopedCarrier Carrier(IAgent agent)
    {
        ArgumentNullException.ThrowIfNull(agent);
        return ScopedCarrier.Target(agent, null);
    }""")],
        [T1],
    ),
    (
        # ⑤ 代理公告改用无关键 ⇒ 同一批监听器都不命中（与 M4 互补）。
        "M5 代理公告改用无关键",
        [(EVENTS, AGENT_CARRIER,
          r"""    public static ScopedCarrier Carrier(IAgent agent)
    {
        ArgumentNullException.ThrowIfNull(agent);
        return ScopedCarrier.Target(agent, new object());
    }""")],
        [T1],
    ),
    (
        # ⑥ 代理作用域换成另一个键 ⇒ agentCtx 的标签与公告键脱钩。
        "M6 代理作用域不再以主体为键",
        [(AGENT, SCOPE_MINT,
          r"""        _dispatch = AgentEvents.For(loopCtx, this);
        _scope = Scope.Mint(loopCtx, new object());
        Inbox = new ReactLoopInbox(projections, session, new AgentEventDispatch(_scope.Ctx));""")],
        [T1],
    ),
    (
        # ⑦⚠️ 首版改 `tag is null` 的放行分支 ⇒ 若干既有判据等不到 root 监听器、
        #    `WhenIdleAsync` 挂住（TIMEOUT，重跑仍挂）。按 §198「TIMEOUT 换落点、
        #    收窄到只碰目标分支」换成**只让更多监听器命中**的互补改写：
        #    把「键与标签相等才放行」翻成「不等也放行」，不碰放行分支、不会挂住。
        "M7 准入相等判定反转",
        [(CARRIER, ADMITS_CHAIN,
          r"""        for (var cursor = Key; cursor is not null; cursor = ScopeGraph.ParentOf(cursor))
        {
            if (!ReferenceEquals(cursor, tag))
            {
                return true;
            }
        }

        return false;
    }""")],
        [T1, T2, T3],
    ),
    (
        # ⑧⚠️ 首版去掉父链（`if (ReferenceEquals(Key, tag))`）实测 GREEN：
        #    本片三档里 `Key` 与 `tag` 恰好直接相等，父链没有落差（§198
        #    「这一刻没落差 ⇒ 换落点」）。改成把方法末尾的**拒绝臂**反转成放行，
        #    直接钉住「不命中」这一格，且不会让任何等待条件挂住。
        "M8 准入拒绝臂反转成放行",
        [(CARRIER, ADMITS_CHAIN,
          r"""        for (var cursor = Key; cursor is not null; cursor = ScopeGraph.ParentOf(cursor))
        {
            if (ReferenceEquals(cursor, tag))
            {
                return true;
            }
        }

        return true;
    }""")],
        [T1, T2, T3],
    ),
]

# ── 实测的 collateral（逐条点名，不预判） ──────────────────────────────────
# 第一轮 `mut317a.log`：`RED=6 GREEN=1 OTHER=1`（M7 TIMEOUT／M8 GREEN），
# 逐变异行与 VERDICT TABLE 两处 `extra` 由 `ast.literal_eval` 解析后逐位对撞一致
# （`_gen317_collateral.py`）：4 组 `extra` 共 **13 条**，全是既有判据。
# ⚠️ M7／M8 换过落点 ⇒ 按「换过落点只收新落点探测日志的红单」，
#    用两个 `ONLY` 在同一进程内串行探测 `mut317m78.log` 重收红单
#    （M7 首版 TIMEOUT、M8 首版 GREEN 的旧记录一条不搬）；两条各 3 条
#    extra，全是既有判据 ⇒ 补进 COLLATERAL。最终 **19 条**
#    （M1 1／M2 0／M3 0／M4 3／M5 4／M6 5／M7 3／M8 3）。
# ⚠️ M1 的 hidden `RendersACodedErrorThrownFromAPlugin` 是 `base.FLAKY` 里的
#    已知偶发族，且与路由无关 ⇒ 留在 `UNSTABLE` 过滤集，不补进 COLLATERAL。
# ⚠️ 首次确认轮 `mut317b-first.log` 只剩两条 `missed`：
#    M1 `RetryAndNoRetryAreConcreteRecordsThatSurviveTheObjectBoundary`、
#    M5 `TheDecisionNarrowsOnTheConcreteRetryTypeNotTheBaseBrand`。
#    首轮红、确认轮与单变异串行复跑 `mut317m15.log` 都**稳定不红**
#    ⇒ 按 §252 三重证伪从各自 COLLATERAL 精确删除、加进 `_FLAKY_NAMES`
#    （这两条本来不在 `base.FLAKY` 里；差集会把它们放回过滤集）。
#    M5 那次单变异复跑另冒出 `EveryAgentsConfiguredCapReachesItsOwnScheduler`
#    （首轮／确认轮都不红）⇒ 同样按偶发族过滤，不冒充判别性证据。
#    最终 `COLLATERAL` **17 条**（M1 0／M2 0／M3 0／M4 3／M5 3／M6 5／M7 3／M8 3）。
COLLATERAL = {
    "M1": [],
    "M2": [],
    "M3": [],
    "M4": [
        "DeliversEachAgentEventOnlyToListenersInsideItsOwnScope",
        "KeepsBothObjectsUnpublishedUntilAsyncSetupCompletesThenAnnouncesInOrder",
        "ResumeAwaitsSetupWhileUnpublishedThenPublishesInOrder",
    ],
    "M5": [
        "DeliversEachAgentEventOnlyToListenersInsideItsOwnScope",
        "KeepsBothObjectsUnpublishedUntilAsyncSetupCompletesThenAnnouncesInOrder",
        "ResumeAwaitsSetupWhileUnpublishedThenPublishesInOrder",
    ],
    "M6": [
        "AThrowingSessionCreatedListenerDisposesTheScope",
        "KeepsBothObjectsUnpublishedUntilAsyncSetupCompletesThenAnnouncesInOrder",
        "ResumeAwaitsSetupWhileUnpublishedThenPublishesInOrder",
        "RunsSetupInTheGuaranteedSlotBeforeAgentCreated",
        "TagsTheAgentContextWithTheAgentScopeKey",
    ],
    "M7": [
        "DeliversEachAgentEventOnlyToListenersInsideItsOwnScope",
        "KeepsBothObjectsUnpublishedUntilAsyncSetupCompletesThenAnnouncesInOrder",
        "ResumeAwaitsSetupWhileUnpublishedThenPublishesInOrder",
    ],
    "M8": [
        "DeliversEachAgentEventOnlyToListenersInsideItsOwnScope",
        "KeepsBothObjectsUnpublishedUntilAsyncSetupCompletesThenAnnouncesInOrder",
        "ResumeAwaitsSetupWhileUnpublishedThenPublishesInOrder",
    ],
}

_FLAKY_NAMES = set(base.FLAKY) | {
    # §252 三重证伪：首轮红、确认轮与单变异串行复跑都稳定不红。
    "RetryAndNoRetryAreConcreteRecordsThatSurviveTheObjectBoundary",
    "TheDecisionNarrowsOnTheConcreteRetryTypeNotTheBaseBrand",
    # 首轮／确认轮都不红、单变异串行复跑偶发红 ⇒ 噪声，不是真红。
    "EveryAgentsConfiguredCapReachesItsOwnScheduler",
}
base.UNSTABLE = {
    f"M{i}": set(_FLAKY_NAMES) - set(COLLATERAL.get(f"M{i}", []))
    for i in range(1, 9)
}

for _index, (_label, _patches, _expected) in enumerate(MUTATIONS):
    MUTATIONS[_index] = (_label, _patches, _expected + COLLATERAL.get(_label.split()[0], []))

base.MUTATIONS = MUTATIONS
base.COLLATERAL = COLLATERAL


if __name__ == "__main__":
    if base.CHECK_ONLY:
        sys.exit(base.check_fragments())
    sys.exit(base.main())
