namespace Dsh.Session.Tests;

using Dsh.Ai;

/// <summary>插件记录：类型文法、写入、读回，以及"它不进表面"这件事。</summary>
/// <remarks>
/// 上游没有专门给 <c>appendPluginRecord</c> / <c>pluginRecordOf</c> 的 spec——
/// 它们被实验性包的使用方间接覆盖。本文件把那段文法表单独钉住，
/// 因为它是**唯一**一个"用字符串表达类型"的地方：写错一个字符不会报错，
/// 只会让读一方把记录当成"不认识的必需事件"从而拒绝重建整个会话。
/// </remarks>
public sealed class PluginRecordsTests
{
    private static SessionId Sid(string value) => new(value);

    [Theory]
    [InlineData("plugin:a", true)]
    [InlineData("plugin:acme", true)]
    [InlineData("plugin:acme/state", true)]
    [InlineData("plugin:acme/internal/state-v2", true)]
    [InlineData("plugin:a.b_c-d", true)]
    [InlineData("plugin:0", true)]
    [InlineData("plugin:9/x", true)]
    [InlineData("plugin:", false)]
    [InlineData("plugin:Acme", false)]
    [InlineData("plugin:-acme", false)]
    [InlineData("plugin:.acme", false)]
    [InlineData("plugin:_acme", false)]
    [InlineData("plugin:acme/", false)]
    [InlineData("plugin:acme//state", false)]
    [InlineData("plugin:/acme", false)]
    [InlineData("plugin:acme/State", false)]
    [InlineData("plugin:acme state", false)]
    [InlineData("Plugin:acme", false)]
    [InlineData("acme", false)]
    [InlineData("llm/retry", false)]
    [InlineData("", false)]
    public void Grammar_AdmitsOnlyLowercaseSlashSeparatedSegments(string type, bool expected)
    {
        Assert.Equal(expected, PluginRecords.IsPluginRecordType(type));
    }

    [Fact]
    public void Append_WritesAnIgnorableEventAndReturnsItsSeq()
    {
        var session = Session.Create(Sid("plugin-append"));

        var seq = PluginRecords.Append(session, "plugin:acme/state", new Dictionary<string, object?> { ["n"] = 1 });

        Assert.Equal(0, seq.Value);
        var evt = Assert.IsType<UnknownSessionEvent>(Assert.Single(session.SnapshotEvents()));
        Assert.True(evt.Ignorable);
        Assert.Equal("plugin:acme/state", evt.Type);
        Assert.Equal(seq, evt.Seq);
    }

    [Fact]
    public void Append_RejectsATypeOutsideTheGrammar_WithoutChangingTheLog()
    {
        var session = Session.Create(Sid("plugin-bad-type"));

        var error = Assert.Throws<InvalidOperationException>(
            () => PluginRecords.Append(session, "acme/state", null));

        Assert.Equal(
            "plugin record type \"acme/state\" must be \"plugin:\" followed by lowercase slash-separated segments",
            error.Message);
        Assert.Empty(session.SnapshotEvents());
        Assert.Equal(0, session.Seq.Value);
    }

    [Fact]
    public void Of_ReadsBackOnlyAnIgnorableEventInThePluginNamespace()
    {
        var session = Session.Create(Sid("plugin-read"));
        PluginRecords.Append(session, "plugin:acme/state", "payload");

        var record = PluginRecords.Of(session.SnapshotEvents()[0]);

        Assert.NotNull(record);
        Assert.Equal("plugin:acme/state", record.Type);
        Assert.Equal(0, record.Seq.Value);
        Assert.Equal("payload", record.Data);
        Assert.Equal(session.SnapshotEvents()[0].Time, record.Time);
    }

    [Fact]
    public void Of_ReturnsNullForNonIgnorableAndForCoreEvents()
    {
        var marked = new UnknownSessionEvent("plugin:acme/state", 1) { Seq = new SessionSeq(0), Ignorable = true };
        Assert.NotNull(PluginRecords.Of(marked));

        var unmarked = new UnknownSessionEvent("plugin:acme/state", 1);
        Assert.Null(PluginRecords.Of(unmarked));

        var core = new TurnStartEvent(1) { Seq = new SessionSeq(0) };
        Assert.Null(PluginRecords.Of(core));
    }

    [Fact]
    public void PluginRecords_StayOutOfTheSurfaceAndTheDerivedHistory()
    {
        var session = Session.Create(Sid("plugin-surface"));
        PluginRecords.Append(session, "plugin:acme/state", null);

        Assert.Empty(session.Surface.Nodes);
        Assert.Empty(session.DeriveMessages());
        Assert.Single(session.SnapshotEvents());
    }
}
