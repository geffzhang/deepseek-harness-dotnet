namespace Dsh.Session.Tests;

using System.Collections;

using Dsh.Ai;

/// <summary>
/// 插件记录的不可变落盘、有损数据拒绝与三条重放接缝
/// （上游 <c>packages/core/session/tests/plugin-records.spec.ts</c> 的
/// <c>describe('plugin records')</c> <c>:25</c>／<c>:105</c>／<c>:133</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>选片：按 §198 从零引用族里逐格判重。</b> `plugin-records.spec.ts` 共 8 条、
/// 一个 `describe`，`test/` 与账本里按文件名引用均为零。逐格对撞
/// `PluginRecordsTests.cs`（6 条）后：文法（`:83`）、写入并回 `seq`（`:25` 前半）、
/// 读回与「已知事件不算记录」（`:44`／`:75`）、不进表面（`:25` 后半）都已落过；
/// 剩下三条是**真缺口**：写入后修改原对象时日志里的值不变（`Object.isFrozen`
/// 的等价后果）、非无损 JSON 数据被拒且不改日志、记录穿过 snapshot restore／
/// storage reopen／fork 三条重放接缝仍可读回。三条同 `describe`、同写一条规则：
/// <b>插件记录是一次不可变、无损、不影响模型可见历史的落盘，且能穿过所有
/// 重放接缝被原样读回</b>。`:57`（嵌套对象脱钩）与 T1 是同一格的两层、
/// `:113`（发布给观察者 + 重入收容）与 `SessionStoreTests` 的重入判据过近 ⇒
/// 按 §198 判为既有同族，本片不取。
/// </para>
/// <para>
/// <b>⚠️ 不是既有同族判据的重复，逐一点名：</b>
/// ① `PluginRecordsTests.Append_WritesAnIgnorableEventAndReturnsItsSeq` 只写
/// 一个不可变字典并判 `seq`／`Ignorable`／`Type`，**从不修改原对象**；
/// `PluginRecords_StayOutOfTheSurfaceAndTheDerivedHistory` 是**空会话**上写一条记录，
/// 本片 T1 在 `openTurn` 之后（表面已有节点、派生历史非空）判不变；
/// ② `PluginRecordsTests.Append_RejectsATypeOutsideTheGrammar_WithoutChangingTheLog`
/// 拒的是**类型名**，本片 T2 拒的是**载荷值**（`JsonSerializable.Copy` 的有限性闸门），
/// 两条不同的 fail-closed 门；
/// ③ §275 `SessionPropertiesTests` 判任意日志重放后的派生历史逐位一致与
/// end-seed 幂等，但**从不放插件记录进日志**、也不判 `PluginRecords.Of` 的读回；
/// `SessionForkSeedTests.Build_KeepsAStableLogOnlyEventAfterAClosedTurn` 判一条
/// log-only 事件在 fork 前缀里保留，不判 `Type`／`Seq`／`Data` 逐字段、
/// 不判三种重放接缝同时成立。
/// <b>「装配器／文法判过 ≠ 脱钩／有损拒绝／重放保真判过」</b>。
/// </para>
/// <para>
/// <b>形状差（均为夹具写法等价物／等价后果，不新增差异号）：</b>
/// ① 上游 `Object.isFrozen(record)`／`Object.isFrozen(record.data)` 在 CLR 上
/// 没有等价物 ⇒ 改钉等价后果：**写入后修改调用方手上的可变字典，日志里仍是旧值**
/// （这正是深冻结要守的那一格）；
/// ② 上游 `:105` 抛 `'plugin record "..." carries non-JSON-serializable data'`，
/// 本仓统一走 `JsonSerializable.Validate`／`Capture` 的校验入口、文案是
/// `... data must be JSON-serializable ...` ⇒ 按「期望值只抄上游字面量」不抄
/// 本仓文案，改钉等价后果（抛 `InvalidOperationException` ＋ 日志零条 ＋ `seq == 0`），
/// 并补 `double.PositiveInfinity`／负零／合法有限值三个边界样本；
/// ③ 上游 `Session.fromRestore(..., 'shared-frozen')` ⇒
/// `Session.FromRestore(id, seed, header, SessionLogOffset.Zero,
/// SessionSeedEventState.SharedFrozen)`；`buildForkSeed` ⇒ `SessionForkSeed.Build`；
/// ④ 上游 `toEqual` 深比较 ⇒ 本仓逐字段压到内容块一级
/// （⚠️ **record 上 ≠ `Assert.Equal`**：容器字段按引用比），
/// `snapshotEvents()` ⇒ `SnapshotEvents()`，`deriveMessages()` ⇒ `DeriveMessages()`。
/// </para>
/// <para>
/// <b>⚠️ 判据补格（上游没断过的那一半）：</b>三条都补「日志条数恰好」、
/// `Session.Seq` 的逐字值、正对照（合法数据能写入／三种重放都真的跑过）；
/// T1 补 `Surface.Nodes` 恰好一条且指向 `user/message`、
/// `DeriveMessages()` 的文本逐字（防「裸夹具也绿」）；
/// T3 补 `SnapshotEvents()[2]` 是 `UnknownSessionEvent`、
/// `PluginRecords.Of` 逐字段 `Type`／`Seq`／`Time`／`Data`，
/// 以及三种重放副本的派生历史与源逐字一致。
/// </para>
/// </remarks>
public sealed class PluginRecordReplayTests
{
    private static SessionId Sid(string value) => new(value);

    private static UserMessage Message(string text) =>
        Messages.CreateUserMessage([new TextBlock(text)]);

    /// <summary>一个开着的用户回合，好让记录落在两条模型可见事件之间。</summary>
    /// <param name="session">目标会话。</param>
    private static void OpenTurn(Session session)
    {
        session.Append(new TurnStartEvent(1));
        session.Append(new UserMessageEvent(Message("hello"))
        {
            SurfaceOp = SurfaceOp.Append,
        });
    }

    /// <summary>把派生历史压成文本列表，避开 record 容器字段按引用比的假绿。</summary>
    private static List<string> Project(IReadOnlyList<Message> messages) =>
        [.. messages.Select(message => string.Concat(
            message.Content.OfType<TextBlock>().Select(block => block.Text)))];

    /// <summary>读回记录里那个可变字典的值（上游 `data.count`）。</summary>
    private static object? Count(PluginRecord record) =>
        Assert.IsAssignableFrom<IDictionary>(record.Data!)["count"];

    /// <summary>
    /// <c>:25</c>：写入后修改调用方手上的可变字典，日志里的记录仍是旧值，
    /// 且表面节点与派生历史一条都不变。
    /// </summary>
    [Fact]
    public void ACommittedPluginRecordIsDetachedFromItsMutableInput()
    {
        var session = Session.Create(Sid("record"));
        OpenTurn(session);
        var before = Project(session.DeriveMessages());

        var data = new Dictionary<string, object?> { ["count"] = 1 };
        var seq = PluginRecords.Append(session, "plugin:test/state", data);
        data["count"] = 2;

        // 上游：seq === 2、记录形状逐字、Object.isFrozen(record/data)、
        // deriveMessages() 与 surface.nodes 不变。
        Assert.Equal(2, seq.Value);
        var evt = session.SnapshotEvents()[(int)seq.Value];
        var unknown = Assert.IsType<UnknownSessionEvent>(evt);
        Assert.True(unknown.Ignorable);
        Assert.Equal("plugin:test/state", unknown.Type);
        var record = PluginRecords.Of(evt);
        Assert.NotNull(record);
        Assert.Equal("plugin:test/state", record.Type);
        Assert.Equal(seq, record.Seq);
        Assert.Equal(evt.Time, record.Time);
        Assert.Equal(1, Count(record));

        // 补格：日志恰好三条、表面恰好一条且指向 user/message、派生历史逐字、seq 逐字。
        Assert.Equal(3, session.SnapshotEvents().Count);
        var node = Assert.Single(session.Surface.Nodes);
        Assert.Equal(
            session.SnapshotEvents().OfType<UserMessageEvent>().Single().Seq,
            node);
        Assert.Equal(["hello"], Project(session.DeriveMessages()));
        Assert.Equal(before, Project(session.DeriveMessages()));
        Assert.Equal(3, session.Seq.Value);
    }

    /// <summary>
    /// <c>:105</c>：非无损 JSON 标量（NaN／∞／负零）被拒且不改日志，
    /// 合法有限值照常写入（正对照）。
    /// </summary>
    [Fact]
    public void APluginRecordRejectsNonLosslessJsonWithoutChangingTheLog()
    {
        var session = Session.Create(Sid("lossy"));

        // 上游：Number.NaN ⇒ 抛 'carries non-JSON-serializable data'、session.seq === 0。
        Assert.Throws<InvalidOperationException>(
            () => PluginRecords.Append(session, "plugin:test/number", double.NaN));
        Assert.Empty(session.SnapshotEvents());
        Assert.Equal(0, session.Seq.Value);

        // 补格：另外两种有损标量也被拒（同一有限性闸门），日志仍为零条。
        Assert.Throws<InvalidOperationException>(
            () => PluginRecords.Append(session, "plugin:test/infinite", double.PositiveInfinity));
        Assert.Throws<InvalidOperationException>(
            () => PluginRecords.Append(session, "plugin:test/negative-zero", -0.0));
        Assert.Empty(session.SnapshotEvents());
        Assert.Equal(0, session.Seq.Value);

        // 正对照：合法有限值能写入、读回逐字、日志恰好一条。
        var seq = PluginRecords.Append(session, "plugin:test/number", 1.5);
        Assert.Equal(0, seq.Value);
        var record = PluginRecords.Of(Assert.Single(session.SnapshotEvents()));
        Assert.NotNull(record);
        Assert.Equal(1.5, record.Data);
        Assert.Equal(1, session.Seq.Value);
    }

    /// <summary>
    /// <c>:133</c>：插件记录穿过 snapshot restore、storage reopen 与 fork
    /// 三条重放接缝，仍能被 <c>PluginRecords.Of</c> 逐字段读回，
    /// 且派生历史与源逐字一致。
    /// </summary>
    [Fact]
    public void APluginRecordSurvivesSnapshotRestoreReopenAndFork()
    {
        var source = Session.Create(Sid("source"));
        OpenTurn(source);
        var seq = PluginRecords.Append(
            source,
            "plugin:test/state",
            new Dictionary<string, object?> { ["count"] = 1 });
        var events = source.SnapshotEvents();
        var expected = Project(source.DeriveMessages());

        var restored = Session.Create(Sid("restored"), events);
        var reopened = Session.FromRestore(
            Sid("source"),
            events,
            source.Header,
            SessionLogOffset.Zero,
            SessionSeedEventState.SharedFrozen);
        var child = Session.Create(
            Sid("child"),
            SessionForkSeed.Build(events, new SessionSeq(2)));

        foreach (var copy in new[] { restored, reopened, child })
        {
            // 上游：pluginRecordOf(copy.snapshotEvents()[2]) 逐字段等于源记录，
            // copy.deriveMessages() 与源逐字一致。
            var slot = copy.SnapshotEvents()[2];
            Assert.IsType<UnknownSessionEvent>(slot);
            var record = PluginRecords.Of(slot);
            Assert.NotNull(record);
            Assert.Equal("plugin:test/state", record.Type);
            Assert.Equal(2, record.Seq.Value);
            Assert.Equal(events[2].Time, record.Time);
            Assert.Equal(1, Count(record));
            Assert.Equal(expected, Project(copy.DeriveMessages()));

            // 补格：三种重放副本都真的带过这条记录（不是「什么都没跑」）。
            Assert.True(copy.SnapshotEvents().Count >= 3);
        }

        // 补格：源会话自己的记录也逐字段对得上，四条 seq 一致。
        Assert.Equal(seq, new SessionSeq(2));
        Assert.Equal(3, events.Count);
    }
}
