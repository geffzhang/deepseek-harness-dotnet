r"""§281 的变异测试（上游 `packages/core/session/tests/plugin-records.spec.ts`
的 `describe('plugin records')` `:25`／`:105`／`:133`）。

⚠️ **骨架复用 §276 的 `mut_staged_pre_step_input.py`**（§277 首创、§278–§280／本片
沿用的第五次 `importlib` 复用）：加载后覆盖 `STEM`／`PRISTINE`／`LOCK`／`OUT`／
`SOURCES`／`TEST`／`RUNNER`／`FILES`／`TOTAL_FLOOR`／`MUTATIONS`／
`COLLATERAL`／`UNSTABLE`／`FLAKY`，再调 `main()`。骨架代码本身**一行没改**。

⚠️ **本片只在 `src/Dsh.Session` 一份 pristine（27 个 `.cs`）里**，改到六个源文件：
`SessionEventSnapshot.cs`／`JsonSerializable.cs`／`Session.cs`／`PluginRecords.cs`／
`SurfaceFold.cs`／`SessionForkSeed.cs`。只跑 `Dsh.Session.Tests.exe` ⇒
`extra` 来源被限定在该工程内。

判据名字：
  · T1 DETACH = ACommittedPluginRecordIsDetachedFromItsMutableInput            (`:25`)
  · T2 LOSSY  = APluginRecordRejectsNonLosslessJsonWithoutChangingTheLog       (`:105`)
  · T3 REPLAY = APluginRecordSurvivesSnapshotRestoreReopenAndFork              (`:133`)

⚠️ 第一轮 `COLLATERAL` 留空，按实测逐条点名补，不预判、不改宽 `expected` 去凑、
不删变异；`expected` 的绿／红一律按实测收。第一轮 `RED=7 GREEN=1`：
M3 全绿／M6 的 T3 没有落差 ⇒ 按 §253 **换落点**、不补夹具；
M1／M7 的 missed 按生产路径收窄 expected；其余五条按实测点名补 collateral。
⚠️ **四层自愈沿用 §261–§280**：BASELINE／变异轮 `TIMEOUT`／RESTORE 各有一次
自愈重跑并另存首次真实输出；`FLAKY` 已知偶发族 ＋ `c294_names(out)` 按症状族识别。
**构建失败只看退出码**并另存原始输出；不打 `if (false)`；片段不引入新 `using`。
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
base.STEM = "mut-plugin-record-replay"
base.PRISTINE = TEMP / (base.STEM + "-pristine")
base.LOCK = TEMP / (base.STEM + ".lock")
base.OUT = TEMP / (base.STEM + "-run.txt")
base.SOURCES = {"Dsh.Session": REPO / "src" / "Dsh.Session"}
base.TEST = REPO / "test" / "Dsh.Session.Tests" / "Dsh.Session.Tests.csproj"
base.RUNNER = REPO / "test" / "Dsh.Session.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.Session.Tests.exe"
base.TOTAL_FLOOR = 338
base.UNSTABLE = {}
base.FLAKY = set(base.FLAKY) | {
    "AThrowingStepEndObserverCannotInterruptErrorFinalization",
    "CancelWithoutKeepInboxClearsTheQueueAndDropsTheLatch",
}

SNAPSHOT = "SessionEventSnapshot.cs"
JSON = "JsonSerializable.cs"
SESSION = "Session.cs"
RECORDS = "PluginRecords.cs"
FOLD = "SurfaceFold.cs"
FORK = "SessionForkSeed.cs"
base.FILES = {
    SNAPSHOT: base.SOURCES["Dsh.Session"] / SNAPSHOT,
    JSON: base.SOURCES["Dsh.Session"] / JSON,
    SESSION: base.SOURCES["Dsh.Session"] / SESSION,
    RECORDS: base.SOURCES["Dsh.Session"] / RECORDS,
    FOLD: base.SOURCES["Dsh.Session"] / FOLD,
    FORK: base.SOURCES["Dsh.Session"] / FORK,
}

T1 = "ACommittedPluginRecordIsDetachedFromItsMutableInput"
T2 = "APluginRecordRejectsNonLosslessJsonWithoutChangingTheLog"
T3 = "APluginRecordSurvivesSnapshotRestoreReopenAndFork"

# ── 片段（缩进带全，避免子串命中） ────────────────────────────────────────

# `Capture` 的 Unknown 臂：无类型载荷在这里校验 + 深拷贝（唯一）。
CAPTURE_UNKNOWN = r"""                Data = JsonSerializable.Capture(unknown.Data, subject, "data"),"""

# `Copy` 的 double 有限性闸门（唯一；float 那行是另一条）。
DOUBLE_GATE = r"""                case double number when !double.IsFinite(number) || IsNegativeZero(number):
                    return false;"""

# `AppendCore` 里「校验 → 脱钩 → 提交」的两行接缝（唯一）。
# ⚠️ 第一轮 M3 改的是 `JsonSerializable.Capture` 末尾的 `throw NotSerializable(...)`，
#    全绿得有理：`AppendCore` 先过 `SessionEventValidation.ValidateEventData` →
#    `JsonSerializable.Validate`（`SessionEventValidation.cs:88`），NaN 在那里就抛了，
#    `Capture` 根本走不到。按 §253 换落点，钉「被拒的记录不改变日志」这半格。
VALIDATE_ORDER = r"""            var subject = $"session event \"{evt.Type}\" at seq {evt.Seq}";
            SessionEventValidation.ValidateEventData(evt, subject);"""

# `AppendRecord` 的 ignorable 标记（唯一）。
IGNORABLE = r"""        return AppendCore(new UnknownSessionEvent(type, data) { Ignorable = true }).Seq;"""

# seed 循环里「借来的种子要脱钩」（唯一）。
SEED_CAPTURE = r"""                    : SessionEventSnapshot.Capture(seed[index], $"seed event at index {index}");"""

# `PluginRecords.Of` 的返回载荷（唯一）。
OF_DATA = r"""        return new PluginRecord(evt.Type, evt.Seq, evt.Time, (evt as UnknownSessionEvent)?.Data);"""

# `PlanEvent` 的「没有表面操作就不进表面」分支（唯一）。
NO_SURFACE_OP = r"""        if (surfaceOp is not { } op)
        {
            return null;
        }"""

# fork 前缀逐条复制（唯一）。
FORK_COPY = r"""            prefix.Add(events[index]);"""

MUTATIONS = [
    (
        # ① 无类型载荷不再脱钩 ⇒ T1 的「改原字典后日志仍旧值」破。
        #    ⚠️ 第一轮实测 T2／T3 绿得有理：拒绝门在 `AppendCore` 的
        #    `ValidateEventData`（另一道独立闸门），而 T3 的重放路径里
        #    源 events 写完没人再改 ⇒ **这一刻没有落差**。按实测收 expected，
        #    不补夹具去凑、不删变异。
        "M1 插件载荷不脱钩也不校验",
        [(SNAPSHOT, CAPTURE_UNKNOWN,
          r"""                Data = unknown.Data,""")],
        [T1],
    ),
    (
        # ② 只删 double 的有限性闸门 ⇒ NaN／∞／负零被当成合法标量。
        "M2 放行非有限 double",
        [(JSON, DOUBLE_GATE,
          r"""                case double number when !double.IsFinite(number) || IsNegativeZero(number):
                    Assign(step, current, ref result);
                    continue;""")],
        [T2],
    ),
    (
        # ③ 按 §253 换落点：第一轮改 `Capture` 的抛错全绿（那行不在 NaN 的路上），
        #    改为在 `AppendCore` 的校验抛错时把候选留在日志里 ⇒ 「被拒的记录
        #    不改变日志／seq」这半格破。合法 append 完全不走 catch，判别性窄。
        "M3 有损载荷被拒时仍留在日志里",
        [(SESSION, VALIDATE_ORDER,
          r"""            var subject = $"session event \"{evt.Type}\" at seq {evt.Seq}";
            try
            {
                SessionEventValidation.ValidateEventData(evt, subject);
            }
            catch (InvalidOperationException)
            {
                _log.Add(evt);
                throw;
            }""")],
        [T2],
    ),
    (
        # ④ 记录丢掉 ignorable 标记 ⇒ `Of` 返回 null，三条都读不回。
        "M4 插件记录丢掉 ignorable 标记",
        [(SESSION, IGNORABLE,
          r"""        return AppendCore(new UnknownSessionEvent(type, data)).Seq;""")],
        [T1, T2, T3],
    ),
    (
        # ⑤ `Of` 的载荷置空 ⇒ 三条逐字段读回全破。
        "M5 读回的载荷置空",
        [(RECORDS, OF_DATA,
          r"""        return new PluginRecord(evt.Type, evt.Seq, evt.Time, null);""")],
        [T1, T2, T3],
    ),
    (
        # ⑥ 按 §253 换落点：第一轮「seed 循环不脱钩」只打中两条既有 seed
        #    判据、T3 绿得有理（源 events 已脱钩且没人再改 ⇒ 没有落差）。
        #    改为 snapshot 重放把插件记录的载荷读丢 ⇒ `restored`／`child`
        #    的 `[2]` 读不回 `data.count`，非 Unknown 事件仍走原 `Capture`。
        "M6 重放 seed 把插件记录载荷读丢",
        [(SESSION, SEED_CAPTURE,
          r"""                    : seed[index] is UnknownSessionEvent unknown
                        ? unknown with { Data = null }
                        : SessionEventSnapshot.Capture(seed[index], $"seed event at index {index}");""")],
        [T3],
    ),
    (
        # ⑦ 让插件记录进表面 ⇒ T1 的 `Surface.Nodes` 恰好一条破。
        #    ⚠️ 第一轮 T3 绿得有理：`UnknownSessionEvent` 不是消息事件，
        #    `DeriveMessages()` 的文本逐字没变，上游 `:133` 也只判派生历史。
        "M7 插件记录折进表面",
        [(FOLD, NO_SURFACE_OP,
          r"""        if (surfaceOp is not { } op)
        {
            if (evt is UnknownSessionEvent)
            {
                return new SurfacePlan.Append(evt.Seq);
            }

            return null;
        }""")],
        [T1],
    ),
    (
        # ⑧ fork 前缀跳过无类型事件 ⇒ child 的 [2] 不再是那条记录。
        "M8 fork 前缀跳过插件记录",
        [(FORK, FORK_COPY,
          r"""            if (events[index] is not UnknownSessionEvent)
            {
                prefix.Add(events[index]);
            }""")],
        [T3],
    ),
]

# ── 第一轮实测的 collateral（逐条点名，不预判） ────────────────────────────
# ⚠️ M1／M6／M7 的 missed 不是「漏判」：按代码路径确认为绿得有理 ⇒ 收窄
#    expected（M1 → [T1]、M7 → [T1]）或按 §253 换落点（M6）。
# ⚠️ M3 全绿 ⇒ 换落点；M6 的 T3 没落差 ⇒ 换落点。两者换后首轮无 observed
#    extra，第二轮按实测再补。
COLLATERAL = {
    # `JsonSerializable.Copy` 的 double 有限性闸门是同一处：既有直接用例也在判它。
    "M2": ["RejectsValuesJsonCannotCarry"],
    # `Ignorable` 标记被抹 ⇒ 既有写入／读回两条同因落点。
    "M4": [
        "Append_WritesAnIgnorableEventAndReturnsItsSeq",
        "Of_ReadsBackOnlyAnIgnorableEventInThePluginNamespace",
    ],
    # `PluginRecords.Of` 的返回载荷被置空 ⇒ 既有读回用例同因。
    "M5": ["Of_ReadsBackOnlyAnIgnorableEventInThePluginNamespace"],
    # 插件记录进表面 ⇒ 既有「不进表面与派生历史」用例同因。
    "M7": ["PluginRecords_StayOutOfTheSurfaceAndTheDerivedHistory"],
    # fork 前缀逐条复制被跳过 ⇒ 既有 bracket 标记用例同因。
    "M8": ["Fork_MarksABracketInheritedFromAStillRunningParent"],
}

for _index, (_label, _patches, _expected) in enumerate(MUTATIONS):
    MUTATIONS[_index] = (_label, _patches, _expected + COLLATERAL.get(_label.split()[0], []))

base.MUTATIONS = MUTATIONS
base.COLLATERAL = COLLATERAL


if __name__ == "__main__":
    if base.CHECK_ONLY:
        sys.exit(base.check_fragments())
    sys.exit(base.main())
