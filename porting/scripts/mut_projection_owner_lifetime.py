r"""§291 的变异测试（上游 `packages/core/session/tests/message-projections.spec.ts`
的 `describe('plugin-owned message projections')` 尾部 `:62`）。

⚠️ **骨架复用 §276 的 `mut_staged_pre_step_input.py`**（§277 首创、§278–§290 沿用，
本片是第十五次 `importlib` 复用）：加载后覆盖 `STEM`／`PRISTINE`／`LOCK`／`OUT`／
`SOURCES`／`TEST`／`RUNNER`／`FILES`／`TOTAL_FLOOR`／`MUTATIONS`／
`COLLATERAL`／`UNSTABLE`／`FLAKY`，再调 `main()`。骨架代码本身**一行没改**。

⚠️ **本片只在 `src/Dsh.Session` 一份 pristine（27 个 `.cs`）里**，
改 `SessionStore.cs`／`SurfaceManager.cs`／`Session.cs`，
只跑 `Dsh.Session.Tests.exe` ⇒ `extra` 来源限定在该工程。

判据名字（新建 `ProjectionOwnerLifetimeTests.cs`，自带 §282 同形状 private 假接缝）：
  · T1 OWNER    = ADisposedProjectionOwnerDeregistersAndLeavesDerivedHistoryAligned
  · T2 FIVEREAD = EverySessionMadeFromADisposedProjectionRejectsAllFiveReads
  · T3 VERBATIM = ADerivedSnapshotAndItsSourcePayloadSurviveProjectionTeardownVerbatim

⚠️ 三条都走 `SessionStore.RegisterMessageProjection` → `Session.Create/Prepare/Fork`
→ `SurfaceManager.AssertProjections()` 这同一条入口链 ⇒ 同一处生产改动既打新判据、
也打同因既有落点（`SurfaceManagerTests` 两条单元判据等）。第一轮 `COLLATERAL` 留空，
按实测逐条点名补，不预判、不改宽 `expected` 去凑、不补夹具、不删变异。
⚠️ **四层自愈沿用 §261–§290**；**构建失败只看退出码**并另存原始输出；
不打 `if (false)`；片段不引入新 `using`。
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
base.STEM = "mut-projection-owner-lifetime"
base.PRISTINE = TEMP / (base.STEM + "-pristine")
base.LOCK = TEMP / (base.STEM + ".lock")
base.OUT = TEMP / (base.STEM + "-run.txt")
base.SOURCES = {
    "Dsh.Session": REPO / "src" / "Dsh.Session",
}
base.TEST = REPO / "test" / "Dsh.Session.Tests" / "Dsh.Session.Tests.csproj"
base.RUNNER = REPO / "test" / "Dsh.Session.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.Session.Tests.exe"
base.TOTAL_FLOOR = 347
base.UNSTABLE = {}
base.FLAKY = set(base.FLAKY)  # 骨架既有偶发族，跨工程沿用

STORE = "SessionStore.cs"
MANAGER = "SurfaceManager.cs"
SESSION = "Session.cs"
base.FILES = {
    STORE: base.SOURCES["Dsh.Session"] / STORE,
    MANAGER: base.SOURCES["Dsh.Session"] / MANAGER,
    SESSION: base.SOURCES["Dsh.Session"] / SESSION,
}

T1 = "ADisposedProjectionOwnerDeregistersAndLeavesDerivedHistoryAligned"
T2 = "EverySessionMadeFromADisposedProjectionRejectsAllFiveReads"
T3 = "ADerivedSnapshotAndItsSourcePayloadSurviveProjectionTeardownVerbatim"

# ── 片段（缩进带全，避免子串命中） ────────────────────────────────────────

# RegisterMessageProjection：同一类型只允许一个解释器。
DUPLICATE = r"""        if (_projections.Any(item => item.Type == projection.Type))
        {
            throw new InvalidOperationException(
                $"session message projection \"{projection.Type}\" is already registered");
        }"""

# Effect.Disposer：卸载时把定义从活列表里摘掉。
REMOVE = r"""                    _projections.Remove(projection);"""

# AssertProjections：对每个已用过的解释器查引用相等。
REQUIRE_LIVE = r"""            RequireLive(projection);"""

# Prepare 的恢复分支把 store 的活列表交给会话。
RESTORE_LIST = r"""                restored.EventState,
                _projections);"""

# SurfaceManager 构造：借来的活列表，不是快照。
LIVE_LIST = r"""        _projections = projections ?? [];"""

# ContentGeneration getter 的检查（三处 getter 靠多行上下文区分）。
CONTENT_GENERATION = r"""    public long ContentGeneration
    {
        get
        {
            AssertProjections();
            ProcessDeltaIfNeeded();
            return _state.ContentGeneration;
        }
    }"""

# Commit 的提交前校验（append 也走 AssertProjections）。
VALIDATE_NEXT = r"""        _surfaceManager.ValidateNext(evt);"""

# Session.DeriveEventMessage 的转发。
DERIVE_EVENT = r"""    public Message? DeriveEventMessage(SessionEvent evt) => _surfaceManager.DeriveEventMessage(evt);"""

MUTATIONS = [
    (
        # ① 查重删掉 ⇒ 第二次注册不再抛，T1 的 "already registered" 红。
        "M1 重复注册不再拒绝",
        [(STORE, DUPLICATE,
          r"""        _ = projection.Type;""")],
        [T1],
    ),
    (
        # ② 卸载不摘定义 ⇒ 列表不空、五个读全部照常，三条判据一起红（宽变异）。
        "M2 卸载不摘投影定义",
        [(STORE, REMOVE,
          r"""                    _ = projection;""")],
        [T1, T2, T3],
    ),
    (
        # ③ AssertProjections 不查引用相等 ⇒ 四个会话的五个读全部不抛，T2 红。
        "M3 失效检查不再逐个核对",
        [(MANAGER, REQUIRE_LIVE,
          r"""            _ = projection;""")],
        [T2],
    ),
    (
        # ④ restore 分支拿到的是空列表 ⇒ restored 会话不失效，T2 的 20 个读里
        #    restored 那五个不抛 ⇒ 红（窄到一条接缝）。
        "M4 恢复会话不共享活列表",
        [(STORE, RESTORE_LIST,
          r"""                restored.EventState,
                []);""")],
        [T2],
    ),
    (
        # ⑤ SurfaceManager 复制一份列表 ⇒ 所有会话都看不见卸载，T2 红。
        "M5 表面管理器复制投影列表",
        [(MANAGER, LIVE_LIST,
          r"""        _projections = [.. projections ?? []];""")],
        [T2],
    ),
    (
        # ⑥ ContentGeneration getter 不检查 ⇒ 四个会话各少一个抛，T2 红。
        "M6 内容代 getter 不检查失效",
        [(MANAGER, CONTENT_GENERATION,
          r"""    public long ContentGeneration
    {
        get
        {
            ProcessDeltaIfNeeded();
            return _state.ContentGeneration;
        }
    }""")],
        [T2],
    ),
    (
        # ⑦ Commit 跳过提交前校验 ⇒ append 不再失效，T2 红（宽变异）。
        "M7 提交前不再校验",
        [(SESSION, VALIDATE_NEXT,
          r"""        _ = evt;""")],
        [T2],
    ),
    (
        # ⑧ DeriveEventMessage 绕过 SurfaceManager ⇒ 又少一个抛，T2 红。
        "M8 单事件派生绕过表面管理器",
        [(SESSION, DERIVE_EVENT,
          r"""    public Message? DeriveEventMessage(SessionEvent evt) => SessionSurfaceGuards.DeriveEventMessage(evt);""")],
        [T2],
    ),
]

# ── 第一轮实测的 collateral（逐条点名，不预判） ────────────────────────────
# 首轮留空；按实测日志用 `ast.literal_eval` 自动生成。
COLLATERAL = {
    'M3': [
        'InvalidatesCachedMessagesWhenAUsedProjectionIsRemoved',
    ],
    'M4': [
        'ADisposedProjectionOwnerDeregistersAndLeavesDerivedHistoryAligned',
    ],
    'M5': [
        'InvalidatesAPendingPlanWhoseProjectionIsRemoved',
        'InvalidatesCachedMessagesWhenAUsedProjectionIsRemoved',
    ],
    'M6': [
        'InvalidatesCachedMessagesWhenAUsedProjectionIsRemoved',
    ],
    'M7': [
        'AppendRefusesAHeaderReferenceThatIsNotAnEarlierRequestHeader',
    ],
}

for _index, (_label, _patches, _expected) in enumerate(MUTATIONS):
    MUTATIONS[_index] = (_label, _patches, _expected + COLLATERAL.get(_label.split()[0], []))

base.MUTATIONS = MUTATIONS
base.COLLATERAL = COLLATERAL


if __name__ == "__main__":
    if base.CHECK_ONLY:
        sys.exit(base.check_fragments())
    sys.exit(base.main())
