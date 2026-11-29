namespace Dsh.Session.Json.Tests;

using Dsh.Ai;
using Dsh.Session.Format;

/// <summary>
/// `working-directory` 消息来源的线格式（上游 <c>source: { kind: 'working-directory' }</c>）。
/// </summary>
/// <remarks>
/// <b>写侧和读侧是两份实现，必须各自判。</b> 写侧漏了这一支，通知要在
/// <c>Session.append</c> 编码那一刻就抛；读侧漏了这一支，日志回读后来源退化成
/// <see cref="OpaqueMessageSource"/>，字节还在但「这是目录切换通知」这个判别丢了。
///</remarks>
public sealed class WorkingDirectorySourceTests
{
    [Fact]
    public void EncodesOnlyTheKindWithNoForm()
    {
        var source = WorkingDirectoryMessageSource.Instance;

        Assert.Equal("{\"kind\":\"working-directory\"}", SessionJsonText.Render(MessageJson.EncodeSource(source)));
        Assert.Equal("working-directory", source.Kind);
        Assert.Null(MessageSources.FormOf(source));
    }

    [Fact]
    public void DecodesAndRoundTripsByteForByte()
    {
        const string Row = "{\"kind\":\"working-directory\"}";

        var read = MessageReader.ReadSource(
            (SessionJsonObject)SessionJsonText.Parse("{\"source\":" + Row + "}"),
            "test");

        Assert.IsType<WorkingDirectoryMessageSource>(read);
        Assert.Equal(Row, SessionJsonText.Render(MessageJson.EncodeSource(read)));
    }

    [Fact]
    public void NoticeFactoryUsesThatSource()
    {
        var message = WorkingDirectoryMessageSource.Notice("moved");

        Assert.IsType<WorkingDirectoryMessageSource>(message.Source);
        Assert.Equal(
            "{\"kind\":\"working-directory\"}",
            SessionJsonText.Render(MessageJson.EncodeSource(message.Source)));
    }

    [Fact]
    public void RejectsAFormOnThatKind()
    {
        var row = "{\"kind\":\"working-directory\",\"form\":\"notice\",\"summary\":\"moved\"}";

        Assert.Throws<SessionFormatException>(() => MessageReader.ReadSource(
            (SessionJsonObject)SessionJsonText.Parse("{\"source\":" + row + "}"),
            "test"));
    }
}
