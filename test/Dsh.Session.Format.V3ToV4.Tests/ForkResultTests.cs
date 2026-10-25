namespace Dsh.Session.Format.V3ToV4.Tests;

using Dsh.Session.Format;
using Dsh.Session.Format.V3ToV4;
using Xunit;

/// <summary>fork 生成的"未开始结果"的身份与文案（上游 <c>fork.spec.ts</c>）。</summary>
/// <remarks>
/// <para>
/// <b>上游那五条里有两条要真的 <c>buildForkSeed</c> 与 <c>ToolResultPruner</c>，那两个子系统
/// 还没移植（fork 与压缩批次）。</b> 这里保留的是**判据本身**：一条 <c>it.each</c> 六个变异
/// 的矩阵（id 序号、error 名、callId、isError、引用、内容），加上"不完整字段"与
/// "非对象来源"。矩阵的价值在于每一条都只动一个字段——所以基线必须是一条**真的合法**的
/// fork 结果，而不是按断言反推出来的形状；它由"基线两条校验都过"自己证。
/// </para>
/// <para>
/// 上游那些 <c>restore(...)</c> 断言走的是会话格式目录（<c>N013</c>）；这里换成
/// <see cref="ReleasedV4SessionFormatCodec.AssertV4RowAdmission"/>——它正是目录读入侧
/// 逐行跑的那道准入，也是写出侧同一道。
/// </para>
/// </remarks>
public sealed class ForkResultTests
{
    /// <summary>一条合法的 fork 追加结果（<c>surfaceOp: 'append'</c>，后缀等于自己的 <c>seq</c>）。</summary>
    private static SessionFormatEvent Result() => V4.Event(
        "tool/result",
        3,
        4,
        V4.Obj(
            ("turn", V4.Num(1)),
            ("step", V4.Num(1)),
            ("message", V4.Obj(
                ("id", V4.Str("forked-tool-result-read-one-3")),
                ("role", V4.Str("tool")),
                ("source", V4.Obj(("kind", V4.Str("tool")), ("callId", V4.Str("read-one")))),
                ("toolCallId", V4.Str("read-one")),
                ("content", V4.Arr(V4.Obj(
                    ("type", V4.Str("text")),
                    ("text", V4.Str("The parent session may have executed it after the fork point."))))),
                ("isError", V4.Bool(true)))),
            ("error", V4.Obj(
                ("name", V4.Str("ToolNotStartedError")),
                ("code", V4.Str("TOOL_NOT_STARTED"))))),
        V4.Append());

    [Fact]
    public void IgnoresNonObjectForkResultDataAndValidatesNonObjectSources()
    {
        // data 不是对象：这条校验不认领，直接放过去（它只给 fork 造出来的那批补身份）。
        V4ForkResult.AssertV4ForkResult(V4.Obj(("type", V4.Str("tool/result")), ("data", V4.Null)));

        var malformed = V4.Event(
            "tool/result",
            0,
            V4.Obj(
                ("error", V4.Obj(("code", V4.Str("TOOL_NOT_STARTED")), ("name", V4.Str("ToolNotStartedError")))),
                ("message", V4.Obj(
                    ("id", V4.Str("forked-tool-result-undefined-0")),
                    ("role", V4.Str("tool")),
                    ("toolCallId", V4.Str("call-1")),
                    ("isError", V4.Bool(true)),
                    ("source", V4.Null),
                    ("content", V4.Arr(V4.Obj(("type", V4.Str("text")), ("text", V4.Str("not started")))))))),
            V4.Append());
        var error = Assert.Throws<SessionFormatException>(() => V4ForkResult.AssertV4ForkResult(malformed));
        Assert.Equal("invalid V4 not-started fork result", error.Message);
    }

    [Fact]
    public void AcceptsTheLegalBaseline()
    {
        V4ForkResult.AssertV4ForkResult(Result());
        ReleasedV4SessionFormatCodec.AssertV4RowAdmission(Result());
    }

    [Theory]
    [InlineData("ID sequence")]
    [InlineData("error name")]
    [InlineData("call ID")]
    [InlineData("error result")]
    [InlineData("source references")]
    [InlineData("content")]
    public void RejectsMalformedForkResults(string field)
    {
        var message = (SessionJsonObject)((SessionJsonObject)Result().Data!).Get("message")!;
        var error = (SessionJsonObject)((SessionJsonObject)Result().Data!).Get("error")!;
        var mutated = field switch
        {
            "ID sequence" => Result().WithData(((SessionJsonObject)Result().Data!)
                .With("message", message.With("id", V4.Str("forked-tool-result-read-one-0")))),
            "error name" => Result().WithData(((SessionJsonObject)Result().Data!)
                .With("error", error.With("name", V4.Str("OtherError")))),
            "call ID" => Result().WithData(((SessionJsonObject)Result().Data!)
                .With("message", message.With("toolCallId", V4.Str("different")))),
            "error result" => Result().WithData(((SessionJsonObject)Result().Data!)
                .With("message", message.With("isError", V4.Bool(false)))),
            "source references" => Result().With("sourceEventSeqs", V4.Arr(V4.Num(2))),
            "content" => Result().WithData(((SessionJsonObject)Result().Data!)
                .With("message", message.With("content", V4.Arr()))),
            _ => throw new ArgumentOutOfRangeException(nameof(field), field, "unknown mutation"),
        };

        Assert.ThrowsAny<Exception>(() => V4ForkResult.AssertV4ForkResult(mutated));
        Assert.ThrowsAny<Exception>(() => ReleasedV4SessionFormatCodec.AssertV4RowAdmission(mutated));
    }

    [Fact]
    public void RejectsIncompletePersistedResultFieldsThroughV4Restoration()
    {
        var message = (SessionJsonObject)((SessionJsonObject)Result().Data!).Get("message")!;
        var variants = new[]
        {
            V4.Null,
            ((SessionJsonObject)Result().Data!).With("message", message.With("source", V4.Null)),
        };
        foreach (var invalid in variants)
        {
            var mutated = Result().WithData(invalid);
            Assert.ThrowsAny<Exception>(() => ReleasedV4SessionFormatCodec.AssertV4RowAdmission(mutated));
        }
    }
}
