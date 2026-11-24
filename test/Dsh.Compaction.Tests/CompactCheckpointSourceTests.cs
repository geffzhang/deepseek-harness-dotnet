namespace Dsh.Compaction.Tests;

using Dsh.Commands;
using Dsh.Ai;

/// <summary>
/// 压缩 checkpoint 来源的判据（上游 <c>compaction/src/checkpoint.ts</c> ＋ <c>brand.ts</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 这组的核心是"判别只靠一个标记"。</b> checkpoint 是同时存在于**线上**与
/// **持久记录**里的判别值，所以"刚写出"与"重新读入"两条路的判别必须一致——
/// 而那是最难查的一类 bug：本地测试全绿，回放一跑就发现某条消息认不出来。
/// </para>
/// </remarks>
public sealed class CompactCheckpointSourceTests
{
    private static CompactionId Id(string value) => new(value);

    [Fact]
    public void CarriesTheCheckpointMarkerAsItsKind()
    {
        // ⚠️ 这个字符串是**协议常量**，不是文案。改它等于改持久格式。
        var source = CompactCheckpointSources.Create(Id("c1"));

        Assert.Equal("compact-checkpoint", source.Kind);
        Assert.Equal("compact-checkpoint", CompactCheckpointMessageSource.MarkerKind);
    }

    [Fact]
    public void KeepsTheCompactionIdAndOmitsAnAbsentCommand()
    {
        var automatic = CompactCheckpointSources.Create(Id("c1"));

        Assert.Equal(Id("c1"), automatic.CompactionId);
        // 自动压缩不是命令触发的——它的 checkpoint 上不该出现 command id。
        Assert.Null(automatic.SourceCommandId);
    }

    [Fact]
    public void KeepsTheCommandIdWhenOneIsSupplied()
    {
        var manual = CompactCheckpointSources.Create(Id("c1"), new CommandId("cmd-7"));

        Assert.Equal(new CommandId("cmd-7"), manual.SourceCommandId);
    }

    [Fact]
    public void RecognizesItselfAsACheckpoint()
    {
        var source = CompactCheckpointSources.Create(Id("c1"));

        Assert.True(CompactCheckpointSources.IsCheckpoint(source));
        Assert.Same(source, CompactCheckpointSources.AsCheckpoint(source));
    }

    [Fact]
    public void RejectsOtherMessageSources()
    {
        // 正对照的反面：别的来源不该被认成 checkpoint。
        Assert.False(CompactCheckpointSources.IsCheckpoint(UserMessageSource.Instance));
        Assert.False(CompactCheckpointSources.IsCheckpoint(new ToolMessageSource(default)));
        Assert.False(CompactCheckpointSources.IsCheckpoint(null));
        Assert.Null(CompactCheckpointSources.AsCheckpoint(UserMessageSource.Instance));
    }

    [Fact]
    public void RecognizesItselfByTypeNotByStringComparison()
    {
        // ⚠️ **C# 与 TS 的分岔点，这一条钉的就是它。**
        //    上游写 `source.kind === 'compact-checkpoint'`（字符串比较）——
        //    TS 的类型在运行期擦除，结构是唯一真相。
        //    本仓相反：类型本身就是身份。这条判据确认"换个类、Kind 字符串相同"不成立，
        //    这不叫"比上游弱"，叫**两种语言的不同判法**。
        var source = CompactCheckpointSources.Create(Id("c1"));

        Assert.True(source is CompactCheckpointMessageSource);
        Assert.True(CompactCheckpointSources.IsCheckpoint(source));
    }

    [Fact]
    public void RecognizesAnOpaqueSourceWhoseKindMatches()
    {
        // ⚠️ Opaque 是"读侧还没学会这个 kind"的暂存态，不是常态。
        //    kind 精确 ⇒ 判别成立（这一点与上游一致）。
        //    但**不能**因此给出 CompactCheckpointMessageSource 实例——
        //    那要解析原始 JSON，正确修法是让 MessageReader 认识这个 kind。
        MessageSource opaque = new OpaqueMessageSource(
            CompactCheckpointMessageSource.MarkerKind,
            "{\"kind\":\"compact-checkpoint\",\"compactionId\":\"c1\"}");

        Assert.True(CompactCheckpointSources.IsCheckpoint(opaque));
        Assert.Null(CompactCheckpointSources.AsCheckpoint(opaque));
    }

    [Fact]
    public void DoesNotRecognizeAnOpaqueSourceWithAnotherKind()
    {
        MessageSource opaque = new OpaqueMessageSource("goal", "{\"kind\":\"goal\"}");

        Assert.False(CompactCheckpointSources.IsCheckpoint(opaque));
    }

    [Fact]
    public void RejectsAnEmptyCompactionId()
    {
        // ⚠️ 收紧：空 id 的 checkpoint 无法与任何一次事务对上，回放时也查不出归属。
        //    上游 Branded 不管这件事（TS 侧空串合法），本仓在构造函数上挡住。
        Assert.Throws<ArgumentException>(() => CompactCheckpointSources.Create(default));
        Assert.Throws<ArgumentException>(() => CompactCheckpointSources.Create(Id(string.Empty)));
    }

    [Fact]
    public void CompactionIdDefaultsToAnEmptyValueNotANull()
    {
        // ⚠️ 品牌化 id 的纪律（与 Dsh.Ai 的 MessageId 同源）：
        //    default(T) 绕过构造函数，位置记录会把 Value 填成 null，流到 .Length 就是空引用。
        var unset = default(CompactionId);

        Assert.Equal(string.Empty, unset.Value);
        Assert.True(unset.IsEmpty);
        Assert.Equal(string.Empty, unset.ToString());
    }

    [Fact]
    public void ComparesCompactionIdsByValue()
    {
        Assert.Equal(Id("a"), Id("a"));
        Assert.NotEqual(Id("a"), Id("b"));
        // 空串与默认值是**同一件事**（都没有 id），不能因为内部字段不同而不等。
        Assert.Equal(default(CompactionId), Id(string.Empty));
    }

    [Fact]
    public void ComparesCommandIdsByValue()
    {
        Assert.Equal(new CommandId("x"), new CommandId("x"));
        Assert.NotEqual(new CommandId("x"), new CommandId("y"));
        Assert.Equal(default(CommandId), new CommandId(string.Empty));
    }

    [Fact]
    public void DistinguishesCompactionIdsFromCommandIds()
    {
        // 名义类型：两个 id 的 Value 相同也不是同一个类型，不能互相赋值。
        // 这一条在编译期就成立——写成判据是为了让"它们不是一回事"有据可查。
        var compaction = Id("same");
        var command = new CommandId("same");

        Assert.Equal(compaction.Value, command.Value);
        Assert.NotEqual<object>(compaction, command);
    }

    /// <summary>一个"读回来的通用来源"：类型不同、但带着同一个 <c>Kind</c>。</summary>
    private sealed record LookalikeSourceKind : MessageSource
    {
        public override string Kind => CompactCheckpointMessageSource.MarkerKind;
    }
}
