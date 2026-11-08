# -*- coding: utf-8 -*-
r"""§311 的变异测试（上游 `packages/core/agent-loop/tests/contract-regressions.spec.ts`
的 `describe('discriminated SessionEvent narrows without casts')` `:750`）。

⚠️ **骨架复用 §276 的 `mut_staged_pre_step_input.py`**（§277 首创、§278–§310 沿用，
本片是第三十五次 `importlib` 复用）：加载后覆盖 `STEM`／`PRISTINE`／`LOCK`／`OUT`／
`SOURCES`／`TEST`／`RUNNER`／`FILES`／`TOTAL_FLOOR`／`MUTATIONS`／
`COLLATERAL`／`UNSTABLE`／`FLAKY`，再调 `main()`。骨架代码本身**一行没改**。

⚠️ **本片跑 `Dsh.Session.Tests.exe`**（判据落在 `test/Dsh.Session.Tests/`），
跨两份 pristine：`src/Dsh.AgentLoop`（30 个 `.cs`）与
`src/Dsh.Session`（27 个 `.cs`），共 57 个文件；8 条变异全落在 `Dsh.Session`。
`extra` 来源限定在 `Dsh.Session.Tests`。

判据名字（新建 `SessionEventNarrowingTests.cs`）：
  · T1 NARROW = AnAppendedToolCallNarrowsBackToItsNamedPayloadWithoutCasts
  · T2 COVER  = EveryConcreteEventTypeHitsANamedSwitchArmInsteadOfTheDefault
  · T3 DEFAULT= AnUnregisteredEventTypeIsRejectedByTheDefaultArm

⚠️ **本片推翻 `:750` 连写多次的「编译期窄化 ⇒ 运行时不可判」**：
上游 `default: throw new Error('wrong narrow')` 的守门员，在本仓是
`SessionEventSnapshot.Capture` 的 `_ => throw ... has no snapshot rule`。
既有守卫判据只比「反射类型集合 vs 两份登记表」（注释自承「抓的是两边都没改」），
<b>从不跑那个 switch</b> ⇒ 本片用 `RuntimeHelpers.GetUninitializedObject`
对每一种具体事件直接调 `Capture`，只问「有没有落到 default」。

⚠️ 第一轮 `COLLATERAL` 留空，按实测逐条点名补，不预判、
不改宽 `expected` 去凑、不补夹具、不删变异。
⚠️ 按 §298 教训 `UNSTABLE` 在 `COLLATERAL` 之后**按标号做差集**。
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
base.STEM = "mut-session-event-narrowing"
base.PRISTINE = TEMP / (base.STEM + "-pristine")
base.LOCK = TEMP / (base.STEM + ".lock")
base.OUT = TEMP / (base.STEM + "-run.txt")
base.SOURCES = {
    "Dsh.AgentLoop": REPO / "src" / "Dsh.AgentLoop",
    "Dsh.Session": REPO / "src" / "Dsh.Session",
}
base.TEST = REPO / "test" / "Dsh.Session.Tests" / "Dsh.Session.Tests.csproj"
base.RUNNER = REPO / "test" / "Dsh.Session.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.Session.Tests.exe"
base.TOTAL_FLOOR = 350
base.FLAKY = set(base.FLAKY)

SNAPSHOT = "SessionEventSnapshot.cs"
SESSION = "Session.cs"
EVENTS = "SessionEvents.cs"
base.FILES = {
    SNAPSHOT: base.SOURCES["Dsh.Session"] / SNAPSHOT,
    SESSION: base.SOURCES["Dsh.Session"] / SESSION,
    EVENTS: base.SOURCES["Dsh.Session"] / EVENTS,
}

T1 = "AnAppendedToolCallNarrowsBackToItsNamedPayloadWithoutCasts"
T2 = "EveryConcreteEventTypeHitsANamedSwitchArmInsteadOfTheDefault"
T3 = "AnUnregisteredEventTypeIsRejectedByTheDefaultArm"

# ── 片段（缩进带全，避免子串命中） ────────────────────────────────────────

# `Capture` 的 immutable 兜底臂：所有「没有可变面」的事件在这里直接返回。
IMMUTABLE_ARM = r"""            _ when ImmutableSurfaceTypes.Contains(evt.GetType()) => evt,"""

# `Capture` 的 default 守门员（上游 `default: throw new Error('wrong narrow')`）。
DEFAULT_ARM = r"""            _ => throw new InvalidOperationException(
                $"{subject}: event type \"{evt.GetType().Name}\" has no snapshot rule; "
                + "either detach its mutable fields or register it as having none"),
        };"""

# immutable 登记表里的 `ToolCallEvent`（整段锚定，避免与别处同名命中）。
IMMUTABLE_TOOL_CALL = r"""        typeof(StepEndEvent),
        typeof(ToolCallEvent),
        typeof(RequestContextEvent),"""

# `Session.Append<T>`：返回进日志后的那一份。
APPEND_RETURN = r"""        return (T)AppendCore(candidate);"""

# `AppendCore` 无条件覆写序号与时刻。
SEQ = r"""                Seq = new SessionSeq(_log.Count),"""
TIME = r"""                Time = SessionHeaderRules.Now(),"""

# 上游 `'tool/call'` 字面量对应的本仓常量（判据只抄字面量，不抄常量）。
TOOL_CALL_CONST = r"""    public const string ToolCall = "tool/call";"""

# `Capture` 里 `UserMessageEvent` 的具名臂（整段删掉 ⇒ 它落到 default）。
USER_MESSAGE_ARM = r"""            UserMessageEvent user => user with
            {
                Message = (UserMessage)user.Message.Detach(),
                SourceEventSeqs = CopySeqList(user.SourceEventSeqs),
            },"""

MUTATIONS = [
    (
        # ① immutable 兜底恒不命中 ⇒ 11 种无可变面事件全落 default，
        #    T1 的 `ToolCallEvent` append 抛、T2 逐类型全红（最窄：只碰判据本身）。
        "M1 immutable 兜底臂恒不命中",
        [(SNAPSHOT, IMMUTABLE_ARM,
          r"""            _ when false => evt,""")],
        [T1, T2, T3],
    ),
    (
        # ② default 守门员改成放行 ⇒ 未登记类型不再被拒，只有 T3 红。
        #    **最窄证据**：上游 `default: throw new Error('wrong narrow')` 的等价物。
        "M2 default 臂不再拒绝未登记类型",
        [(SNAPSHOT, DEFAULT_ARM,
          r"""            _ => evt,
        };""")],
        [T3],
    ),
    (
        # ③ 登记表删掉 `ToolCallEvent` ⇒ 它落 default，T1／T2 红。
        "M3 immutable 登记表漏登记 ToolCallEvent",
        [(SNAPSHOT, IMMUTABLE_TOOL_CALL,
          r"""        typeof(StepEndEvent),
        typeof(RequestContextEvent),""")],
        [T1, T2, T3],
    ),
    (
        # ④ `Append<T>` 直接返回候选 ⇒ 日志一条都没有，T1 的 `Assert.Same` 红。
        "M4 Append 返回候选而不是日志里的那一份",
        [(SESSION, APPEND_RETURN,
          r"""        return candidate;""")],
        [T1, T3],
    ),
    (
        # ⑤ 序号不再由日志长度赋值 ⇒ T1 的 `Seq == 0` 红（最窄）。
        "M5 append 序号写成固定值",
        [(SESSION, SEQ,
          r"""                Seq = new SessionSeq(99),""")],
        [T1, T3],
    ),
    (
        # ⑥ 时刻不再覆写 ⇒ T1 的 `Time > 0` 红（最窄）。
        "M6 append 时刻写成零",
        [(SESSION, TIME,
          r"""                Time = 0,""")],
        [T1],
    ),
    (
        # ⑦ 判别值常量写错 ⇒ T1 的上游字面量断言红；宽变异（全仓都会跟着变）。
        "M7 tool/call 判别值写错",
        [(EVENTS, TOOL_CALL_CONST,
          r"""    public const string ToolCall = "tool/callX";""")],
        [T1],
    ),
    (
        # ⑧ 删掉 `UserMessageEvent` 具名臂 ⇒ 它落 default，T2 逐类型红。
        #    **最窄的 switch 臂证据**：登记表一个字没改，既有守卫判据不会红。
        "M8 Capture 漏掉 UserMessageEvent 具名臂",
        [(SNAPSHOT, USER_MESSAGE_ARM,
          r"""            /* arm removed */""")],
        [T2],
    ),
]

# ── 实测的 collateral（逐条点名，不预判） ──────────────────────────────────
# 第一轮 `mut311a.log`：`RED=8 GREEN=0 OTHER=0`、**8 条 `missed=[]`**、
# 8 组同因 `extra` 共 **269** 条（逐变异行与 VERDICT TABLE 两处 `extra`
# 由 `ast.literal_eval` 解析后逐位对撞一致；写文件再跑，不用 heredoc）。
# ⚠️ M1／M3／M4／M5 的 `extra` 含本片 **T3** —— 它们破坏了 T3 里
# `session.Append(new ToolCallEvent(...))` 的成功路径正对照 ⇒ 按 §303 先例
# 把 T3 **补进这四组的 `expected`**（不是塞进 COLLATERAL），其余 **265** 条
# 全部进 `COLLATERAL`（M1 66／M2 0／M3 2／M4 72／M5 86／M6 1／M7 3／M8 35）。
# ⚠️ 零 `missed` ⇒ 8 条 expected 一条都不收窄；四组扩展是「补正对照」，
# 不是放宽。8 条全红，没有 §309 那种「删了绿要换落点」的情形。
# ⚠️ M2（default 臂放行）／M6（时刻写零）／M7（判别值写错）**零或极少
# collateral**，是最窄的三个方向；M2 直接对应上游
# `default: throw new Error('wrong narrow')`，M8（删具名臂）是 switch 臂
# 的最窄证据（登记表一个字没改，既有守卫判据不会红）。
# M1／M4／M5 是打穿全仓的宽变异，标 `RED-BUT-COLLATERAL`，
# 不冒充窄判别性证据。
# ⚠️ `UNSTABLE` 从第一轮起按标号与 `COLLATERAL` 做差集。
COLLATERAL = {
    'M1': [
        'ABareSessionDispatchesSubjectLess',
        'ACommittedPluginRecordIsDetachedFromItsMutableInput',
        'ADerivedSnapshotAndItsSourcePayloadSurviveProjectionTeardownVerbatim',
        'ADetachRequestedDuringTheAppend_WaitsForTheAppendToUnwind',
        'ADetachRequestedWhileAnnouncing_IsNotTakenDuringTheAppend',
        'ADeveloperHeaderBindingSurvivesChangeReplaceRestoreAndFork',
        'ADisposedProjectionOwnerDeregistersAndLeavesDerivedHistoryAligned',
        'APluginRecordSurvivesSnapshotRestoreReopenAndFork',
        'AScopedSessionDispatchesItsEventsInThatScope',
        'ASeedIsDetachedFromTheCallersListsToo',
        'AllowsAnOrdinaryFlushWithNoListeners',
        'AppendRefusesAHeaderReferenceThatIsNotAnEarlierRequestHeader',
        'Append_AssignsSeqAndTime_AndIsTheSeqEqualsLengthContract',
        'Append_ContainsAReentrantObserverAppendWithoutReorderingLaterObservers',
        'Append_ContainsObserverFailuresAfterTheCommitPoint',
        'Append_DefersDetachThroughResolveCommitAndObserverPublication',
        'Append_ResolvesTheEventDispatchBeforeCommit',
        'Append_VetoesTheCandidateWhenInternalDispatchThrows',
        'Build_AnswersADispatchedCallWithAnUnknownOutcome',
        'Build_AnswersARequestedCallThatWasCutBeforeItsToolCallEvent',
        'Build_ClosesAnEmptyOpenTurn_OutsideTheInheritedPrefix',
        'Build_ClosesOnlyTheTurn_WhenTheCutLandsOnAClosedStepBoundary',
        'Build_CopiesThePrefixInclusively_AndMarksTheCut',
        'Build_DerivesTheCompactedSurface_WhenTheCutLandsAfterTheReplacement',
        'Build_DerivesTheOriginalMessage_WhenTheCutLandsBeforeTheReplacement',
        'Build_KeepsAStableLogOnlyEventAfterAClosedTurn',
        'Build_LeavesAClosedTurnUntouched',
        'Build_LeavesAFailedAttemptOutOfTheDerivedHistory',
        'Build_RejectsABoundaryBeyondTheLog',
        'Create_PairsAPartialCreatedAnnouncementWithDisposalDuringRollback',
        'Create_PublishesThroughTheOwnedEntry_NotThroughAMutableHook',
        'Create_RejectsDuplicateIds_AndSupportsSeeding',
        'DeriveMessagesReturnsAFreshArrayPerCall',
        'DeriveMessages_WalksTheSurface_NotTheRawLog',
        'DerivedMessagesRebuildOnASurfaceReplaceAndStillMatchScratch',
        'DerivedMessagesStayEqualToAScratchReplayAsTheLogGrows',
        'DetachedSession_PublishesNothing',
        'EverySessionMadeFromADisposedProjectionRejectsAllFiveReads',
        'ExplicitlyEmptySeed_GetsAResumeMarker_AndIsNotAFreshSession',
        'Fork_AcceptsEveryTurnEndReasonAsAnExplicitBoundary',
        'Fork_DefaultsToTheLatestBoundary_AndDetachesTheSeed',
        'Fork_ForksAnEmptyLiveSessionAsAnEmptyChildWithLineage',
        'Fork_FromAnEarlierTurnBoundary_EvenWhenTheSourceHasAnOpenTail',
        'Fork_IncludesLogOnlyEventsAppendedAfterAClosedTurn',
        'Fork_MarksABracketInheritedFromAStillRunningParent',
        'Fork_RejectsADuplicateChildId',
        'Fork_RejectsADuplicateChildIdBeforeValidatingTheBoundary',
        'Fork_RejectsInvalidBoundariesBeforeCreatingAChild',
        'InheritedCount_MustIdentifyTheFinalInheritedMarker',
        'NonMessageEventsNeverAffectDerivedHistoryAtAnyInterleaving',
        'ObserversAreResolvedBeforeThePush_AndInvokedAfterIt',
        'OwnEventsAndIsOwnSeq_SplitAtTheInheritedCount',
        'PropagatesARejectingFlushListener',
        'ReentrantAppendFromAnObserver_IsRejected_ButDoesNotFailTheOuterCommit',
        'ReplayFromSeedReproducesTheDerivedHistoryIdentically',
        'ReplayingALogThatAlreadyEndsInEndSeedAddsNoFurtherMarker',
        'RequestContext_AdvancesAcrossAppends_AndSkipsUnrelatedEvents',
        'RequestContext_FoldsABatchAppendedBetweenTwoReads',
        'RequestContext_FoldsTheWholeSeedOnFirstRead_TakingTheLastRecord',
        'RequestContext_KeepsTheLatestRouteMetadata',
        'Seed_RejectsANonContiguousSeq',
        'SeededConstructorSeed_MustEqualItsInheritedPrefix',
        'SeededReplay_ReproducesTheHistoryAndAppendsOneMarker',
        'SnapshotEvents_ReusesTheFullSnapshot_AndPreviousOnesStayStable',
        'SnapshotEvents_SlicesHalfOpenRanges',
        'TheSameBindingCheckAppliesToImportedEventsAndFullLogFolds',
    ],
    'M2': [
    ],
    'M3': [
        'Build_AnswersADispatchedCallWithAnUnknownOutcome',
        'EveryEventTypeIsEitherDetachedOrExplicitlyDeclaredImmutable',
    ],
    'M4': [
        'ABareSessionDispatchesSubjectLess',
        'ACommittedPluginRecordIsDetachedFromItsMutableInput',
        'ADerivedSnapshotAndItsSourcePayloadSurviveProjectionTeardownVerbatim',
        'ADetachRequestedDuringTheAppend_WaitsForTheAppendToUnwind',
        'ADetachRequestedWhileAnnouncing_IsNotTakenDuringTheAppend',
        'ADeveloperHeaderBindingSurvivesChangeReplaceRestoreAndFork',
        'ADisposedProjectionOwnerDeregistersAndLeavesDerivedHistoryAligned',
        'APluginRecordSurvivesSnapshotRestoreReopenAndFork',
        'AScopedSessionDispatchesItsEventsInThatScope',
        'ATreeDeeperThanTheOldDepthLimitIsAppendedAndDetached',
        'AllowsAnOrdinaryFlushWithNoListeners',
        'AppendRefusesAHeaderReferenceThatIsNotAnEarlierRequestHeader',
        'Append_AssignsSeqAndTime_AndIsTheSeqEqualsLengthContract',
        'Append_ContainsAReentrantObserverAppendWithoutReorderingLaterObservers',
        'Append_ContainsObserverFailuresAfterTheCommitPoint',
        'Append_DefersDetachThroughResolveCommitAndObserverPublication',
        'Append_ResolvesTheEventDispatchBeforeCommit',
        'Append_VetoesTheCandidateWhenInternalDispatchThrows',
        'Build_AnswersADispatchedCallWithAnUnknownOutcome',
        'Build_AnswersARequestedCallThatWasCutBeforeItsToolCallEvent',
        'Build_ClosesAnEmptyOpenTurn_OutsideTheInheritedPrefix',
        'Build_ClosesOnlyTheTurn_WhenTheCutLandsOnAClosedStepBoundary',
        'Build_CopiesThePrefixInclusively_AndMarksTheCut',
        'Build_DerivesTheCompactedSurface_WhenTheCutLandsAfterTheReplacement',
        'Build_DerivesTheOriginalMessage_WhenTheCutLandsBeforeTheReplacement',
        'Build_KeepsAStableLogOnlyEventAfterAClosedTurn',
        'Build_LeavesAClosedTurnUntouched',
        'Build_LeavesAFailedAttemptOutOfTheDerivedHistory',
        'Create_PairsAPartialCreatedAnnouncementWithDisposalDuringRollback',
        'Create_PublishesThroughTheOwnedEntry_NotThroughAMutableHook',
        'DeriveEventMessage_ProjectsWithoutTouchingTheLog',
        'DeriveMessagesReturnsAFreshArrayPerCall',
        'DeriveMessages_DropsAnEmptyAssistantMessage',
        'DeriveMessages_RebuildsAfterAReplacement',
        'DeriveMessages_ReturnsAFreshArrayEachCall',
        'DeriveMessages_WalksTheSurface_NotTheRawLog',
        'DerivedMessagesRebuildOnASurfaceReplaceAndStillMatchScratch',
        'DerivedMessagesStayEqualToAScratchReplayAsTheLogGrows',
        'DetachedSession_PublishesNothing',
        'EverySessionMadeFromADisposedProjectionRejectsAllFiveReads',
        'ExplicitlyEmptySeed_GetsAResumeMarker_AndIsNotAFreshSession',
        'Fork_AcceptsEveryTurnEndReasonAsAnExplicitBoundary',
        'Fork_DefaultsToTheLatestBoundary_AndDetachesTheSeed',
        'Fork_FromAnEarlierTurnBoundary_EvenWhenTheSourceHasAnOpenTail',
        'Fork_IncludesLogOnlyEventsAppendedAfterAClosedTurn',
        'Fork_RejectsInvalidBoundariesBeforeCreatingAChild',
        'MutatingTheCallersContentListAfterAppendDoesNotChangeTheLog',
        'MutatingTheCallersMetaTreeAfterAppendDoesNotChangeTheLog',
        'MutatingTheCallersReplayEnvelopeAfterAppendDoesNotChangeTheLog',
        'MutatingTheCallersSnapshotSectionsAfterAppendDoesNotChangeTheLog',
        'MutatingTheCallersStreamListAfterAppendDoesNotChangeTheLog',
        'MutatingTheCallersStreamRecordsAfterAppendDoesNotChangeTheLog',
        'MutatingTheCallersToolSchemaAfterAppendDoesNotChangeTheLog',
        'NonMessageEventsNeverAffectDerivedHistoryAtAnyInterleaving',
        'ObserversAreResolvedBeforeThePush_AndInvokedAfterIt',
        'OwnEventsAndIsOwnSeq_SplitAtTheInheritedCount',
        'PropagatesARejectingFlushListener',
        'ReentrantAppendFromAnObserver_IsRejected_ButDoesNotFailTheOuterCommit',
        'ReplayFromSeedReproducesTheDerivedHistoryIdentically',
        'ReplayingALogThatAlreadyEndsInEndSeedAddsNoFurtherMarker',
        'RequestContext_AdvancesAcrossAppends_AndSkipsUnrelatedEvents',
        'RequestContext_FoldsABatchAppendedBetweenTwoReads',
        'RequestContext_KeepsTheLatestRouteMetadata',
        'RequestHeader_FoldsIncrementally',
        'SeededReplay_ReproducesTheHistoryAndAppendsOneMarker',
        'SnapshotEvents_ReusesTheFullSnapshot_AndPreviousOnesStayStable',
        'SnapshotEvents_SlicesHalfOpenRanges',
        'TheLoggedTreeKeepsTheCallersKeyOrder',
        'TheSameBindingCheckAppliesToImportedEventsAndFullLogFolds',
        'TheSameSubtreeAppearingTwiceIsNotACycle',
        'ToolHistory_ConsumesOnlyUnseenEvents',
        'TwoAppendsArrivingTogetherBothLandInTheLog',
    ],
    'M5': [
        'ABareSessionDispatchesSubjectLess',
        'ACommittedPluginRecordIsDetachedFromItsMutableInput',
        'ADerivedSnapshotAndItsSourcePayloadSurviveProjectionTeardownVerbatim',
        'ADetachRequestedDuringTheAppend_WaitsForTheAppendToUnwind',
        'ADetachRequestedWhileAnnouncing_IsNotTakenDuringTheAppend',
        'ADeveloperHeaderBindingSurvivesChangeReplaceRestoreAndFork',
        'ADisposedProjectionOwnerDeregistersAndLeavesDerivedHistoryAligned',
        'APluginRecordRejectsNonLosslessJsonWithoutChangingTheLog',
        'APluginRecordSurvivesSnapshotRestoreReopenAndFork',
        'AScopedSessionDispatchesItsEventsInThatScope',
        'ASeedIsDetachedFromTheCallersListsToo',
        'ASnapshotTakenDuringAnAppendNeverDisagreesWithItself',
        'ATreeDeeperThanTheOldDepthLimitIsAppendedAndDetached',
        'AllowsAnOrdinaryFlushWithNoListeners',
        'AppendRefusesAHeaderReferenceThatIsNotAnEarlierRequestHeader',
        'Append_AssignsSeqAndTime_AndIsTheSeqEqualsLengthContract',
        'Append_ContainsAReentrantObserverAppendWithoutReorderingLaterObservers',
        'Append_ContainsObserverFailuresAfterTheCommitPoint',
        'Append_DefersDetachThroughResolveCommitAndObserverPublication',
        'Append_ResolvesTheEventDispatchBeforeCommit',
        'Append_VetoesTheCandidateWhenInternalDispatchThrows',
        'Append_WritesAnIgnorableEventAndReturnsItsSeq',
        'Build_AnswersADispatchedCallWithAnUnknownOutcome',
        'Build_AnswersARequestedCallThatWasCutBeforeItsToolCallEvent',
        'Build_ClosesAnEmptyOpenTurn_OutsideTheInheritedPrefix',
        'Build_ClosesOnlyTheTurn_WhenTheCutLandsOnAClosedStepBoundary',
        'Build_CopiesThePrefixInclusively_AndMarksTheCut',
        'Build_DerivesTheCompactedSurface_WhenTheCutLandsAfterTheReplacement',
        'Build_DerivesTheOriginalMessage_WhenTheCutLandsBeforeTheReplacement',
        'Build_KeepsAStableLogOnlyEventAfterAClosedTurn',
        'Build_LeavesAClosedTurnUntouched',
        'Build_LeavesAFailedAttemptOutOfTheDerivedHistory',
        'Build_RejectsABoundaryBeyondTheLog',
        'Create_PairsAPartialCreatedAnnouncementWithDisposalDuringRollback',
        'Create_PublishesThroughTheOwnedEntry_NotThroughAMutableHook',
        'Create_RejectsDuplicateIds_AndSupportsSeeding',
        'DeriveEventMessage_ProjectsWithoutTouchingTheLog',
        'DeriveMessagesReturnsAFreshArrayPerCall',
        'DeriveMessages_DropsAnEmptyAssistantMessage',
        'DeriveMessages_RebuildsAfterAReplacement',
        'DeriveMessages_ReturnsAFreshArrayEachCall',
        'DeriveMessages_WalksTheSurface_NotTheRawLog',
        'DerivedMessagesRebuildOnASurfaceReplaceAndStillMatchScratch',
        'DerivedMessagesStayEqualToAScratchReplayAsTheLogGrows',
        'Detach_HappensWhenTheCreatingFiberIsDisposed',
        'DetachedSession_PublishesNothing',
        'EverySessionMadeFromADisposedProjectionRejectsAllFiveReads',
        'ExplicitlyEmptySeed_GetsAResumeMarker_AndIsNotAFreshSession',
        'Fork_AcceptsEveryTurnEndReasonAsAnExplicitBoundary',
        'Fork_DefaultsToTheLatestBoundary_AndDetachesTheSeed',
        'Fork_ForksAnEmptyLiveSessionAsAnEmptyChildWithLineage',
        'Fork_FromAnEarlierTurnBoundary_EvenWhenTheSourceHasAnOpenTail',
        'Fork_IncludesLogOnlyEventsAppendedAfterAClosedTurn',
        'Fork_MarksABracketInheritedFromAStillRunningParent',
        'Fork_RejectsADuplicateChildId',
        'Fork_RejectsADuplicateChildIdBeforeValidatingTheBoundary',
        'Fork_RejectsInvalidBoundariesBeforeCreatingAChild',
        'MutatingTheCallersContentListAfterAppendDoesNotChangeTheLog',
        'MutatingTheCallersMetaTreeAfterAppendDoesNotChangeTheLog',
        'MutatingTheCallersReplayEnvelopeAfterAppendDoesNotChangeTheLog',
        'MutatingTheCallersSnapshotSectionsAfterAppendDoesNotChangeTheLog',
        'MutatingTheCallersStreamListAfterAppendDoesNotChangeTheLog',
        'MutatingTheCallersStreamRecordsAfterAppendDoesNotChangeTheLog',
        'MutatingTheCallersToolSchemaAfterAppendDoesNotChangeTheLog',
        'NonMessageEventsNeverAffectDerivedHistoryAtAnyInterleaving',
        'ObserversAreResolvedBeforeThePush_AndInvokedAfterIt',
        'Of_ReadsBackOnlyAnIgnorableEventInThePluginNamespace',
        'OwnEventsAndIsOwnSeq_SplitAtTheInheritedCount',
        'PluginRecords_StayOutOfTheSurfaceAndTheDerivedHistory',
        'PropagatesARejectingFlushListener',
        'ReentrantAppendFromAnObserver_IsRejected_ButDoesNotFailTheOuterCommit',
        'ReplayFromSeedReproducesTheDerivedHistoryIdentically',
        'ReplayingALogThatAlreadyEndsInEndSeedAddsNoFurtherMarker',
        'RequestContext_AdvancesAcrossAppends_AndSkipsUnrelatedEvents',
        'RequestContext_FoldsABatchAppendedBetweenTwoReads',
        'RequestContext_FoldsTheWholeSeedOnFirstRead_TakingTheLastRecord',
        'RequestContext_KeepsTheLatestRouteMetadata',
        'RequestHeader_FoldsIncrementally',
        'SeededReplay_ReproducesTheHistoryAndAppendsOneMarker',
        'SnapshotEvents_ReusesTheFullSnapshot_AndPreviousOnesStayStable',
        'SnapshotEvents_SlicesHalfOpenRanges',
        'TheLoggedTreeKeepsTheCallersKeyOrder',
        'TheSameBindingCheckAppliesToImportedEventsAndFullLogFolds',
        'TheSameSubtreeAppearingTwiceIsNotACycle',
        'ToolHistory_ConsumesOnlyUnseenEvents',
        'TwoAppendsArrivingTogetherBothLandInTheLog',
    ],
    'M6': [
        'Append_AssignsSeqAndTime_AndIsTheSeqEqualsLengthContract',
    ],
    'M7': [
        'ContainsEveryCoreEventType',
        'EveryCoreEventCarriesItsWireType',
        'EveryCoreEventTypeIsInTheKnownVocabulary',
    ],
    'M8': [
        'ACommittedPluginRecordIsDetachedFromItsMutableInput',
        'ADerivedSnapshotAndItsSourcePayloadSurviveProjectionTeardownVerbatim',
        'ADisposedProjectionOwnerDeregistersAndLeavesDerivedHistoryAligned',
        'APluginRecordSurvivesSnapshotRestoreReopenAndFork',
        'ASeedIsDetachedFromTheCallersListsToo',
        'Build_DerivesTheCompactedSurface_WhenTheCutLandsAfterTheReplacement',
        'Build_DerivesTheOriginalMessage_WhenTheCutLandsBeforeTheReplacement',
        'Create_PairsAPartialCreatedAnnouncementWithDisposalDuringRollback',
        'Create_PublishesThroughTheOwnedEntry_NotThroughAMutableHook',
        'Create_RejectsDuplicateIds_AndSupportsSeeding',
        'DeriveEventMessage_ProjectsWithoutTouchingTheLog',
        'DeriveMessagesReturnsAFreshArrayPerCall',
        'DeriveMessages_RebuildsAfterAReplacement',
        'DeriveMessages_ReturnsAFreshArrayEachCall',
        'DeriveMessages_WalksTheSurface_NotTheRawLog',
        'DerivedMessagesRebuildOnASurfaceReplaceAndStillMatchScratch',
        'DerivedMessagesStayEqualToAScratchReplayAsTheLogGrows',
        'Detach_HappensWhenTheCreatingFiberIsDisposed',
        'EverySessionMadeFromADisposedProjectionRejectsAllFiveReads',
        'Fork_AcceptsEveryTurnEndReasonAsAnExplicitBoundary',
        'Fork_DefaultsToTheLatestBoundary_AndDetachesTheSeed',
        'Fork_FromAnEarlierTurnBoundary_EvenWhenTheSourceHasAnOpenTail',
        'Fork_IncludesLogOnlyEventsAppendedAfterAClosedTurn',
        'Fork_MarksABracketInheritedFromAStillRunningParent',
        'Fork_RejectsADuplicateChildId',
        'Fork_RejectsInvalidBoundariesBeforeCreatingAChild',
        'MutatingTheCallersContentListAfterAppendDoesNotChangeTheLog',
        'MutatingTheCallersSnapshotSectionsAfterAppendDoesNotChangeTheLog',
        'NonMessageEventsNeverAffectDerivedHistoryAtAnyInterleaving',
        'ReplayFromSeedReproducesTheDerivedHistoryIdentically',
        'ReplayingALogThatAlreadyEndsInEndSeedAddsNoFurtherMarker',
        'RequestContext_AdvancesAcrossAppends_AndSkipsUnrelatedEvents',
        'RequestContext_FoldsABatchAppendedBetweenTwoReads',
        'Seed_RejectsAnInvalidSurfaceTransition_WithTheIndexInTheMessage',
        'SeededReplay_ReproducesTheHistoryAndAppendsOneMarker',
    ],
}

_FLAKY_NAMES = set(base.FLAKY) | {
    "AThrowingStepEndObserverCannotInterruptErrorFinalization",
    "AThrowingTurnStoppingListenerEndsTheTurnWithAnErrorAndTheLoopSurvives",
    "AThrowingAgentErrorListenerDoesNotUnbalanceTheFailedTurn",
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
