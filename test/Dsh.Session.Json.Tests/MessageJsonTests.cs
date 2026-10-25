namespace Dsh.Session.Json.Tests;

using Dsh.Ai;
using Dsh.Session.Format;

/// <summary>消息家族：五个角色的键序、内容块、来源、附件引用，以及"报错而不是猜"的两条路。</summary>
/// <remarks>
/// <b>键序断言用的是渲染文本。</b> 这一层要钉的恰好是"上游工厂字面量写出来的顺序"，
/// 而 <see cref="SessionJsonObject.DeepEquals"/> 明确不看键序 —— 拿它断言等于不测。
/// </remarks>
public sealed class MessageJsonTests
{
    [Fact]
    public void UserMessageKeyOrderMatchesTheFactoryLiteral()
    {
        // createMessage({...input, id})，input 是 {content, source}，role 由外层追加 ⇒ content, source, role, id。
        Assert.Equal(
            "{\"content\":[{\"type\":\"text\",\"text\":\"hi\"}],\"source\":{\"kind\":\"user\"},"
            + "\"role\":\"user\",\"id\":\"mid\"}",
            Text(Bridge.UserMessage().Message));
    }

    [Fact]
    public void SystemMessageKeyOrderMatchesTheFactoryLiteral()
    {
        // 系统消息是 {role, content, source} —— 与 user/developer 的顺序不同。
        Assert.Equal(
            "{\"role\":\"system\",\"content\":[{\"type\":\"text\",\"text\":\"you are dsh\"}],"
            + "\"source\":{\"kind\":\"system-prompt\"},\"id\":\"smid\"}",
            Text(Bridge.SystemMessage().Message));
    }

    [Fact]
    public void ToolMessageKeyOrderMatchesTheFactoryLiteral()
    {
        // tool 是 {role, source, toolCallId, content, isError} —— 与 system 又不一样。
        Assert.Equal(
            "{\"role\":\"tool\",\"source\":{\"kind\":\"tool\",\"callId\":\"call-0\"},"
            + "\"toolCallId\":\"call-0\",\"content\":[{\"type\":\"text\",\"text\":\"done\"}],"
            + "\"isError\":false,\"id\":\"tmid\"}",
            Text(Bridge.ToolResult().Message));
    }

    [Fact]
    public void DeveloperMessageKeyOrderMatchesTheFactoryLiteral()
    {
        Assert.Equal(
            "{\"content\":[{\"type\":\"tool-removal\",\"toolName\":\"bash\"}],"
            + "\"source\":{\"kind\":\"user\"},\"role\":\"developer\",\"id\":\"dmid\"}",
            Text(Bridge.DeveloperMessage().Message));
    }

    [Fact]
    public void AssistantMessageKeyOrderMatchesTheFactoryLiteral()
    {
        var message = new AssistantMessage(
            new MessageId("amid"),
            [new TextBlock("x")],
            new ModelMessageSource("deepseek", "chat"));

        Assert.Equal(
            "{\"role\":\"assistant\",\"content\":[{\"type\":\"text\",\"text\":\"x\"}],"
            + "\"source\":{\"kind\":\"model\",\"provider\":\"deepseek\",\"model\":\"chat\"},"
            + "\"id\":\"amid\"}",
            Text(message));
    }

    [Fact]
    public void TextAndReasoningBlocksCarryTheText()
    {
        Assert.Equal("{\"type\":\"text\",\"text\":\"t\"}", Block(new TextBlock("t")));
        Assert.Equal("{\"type\":\"reasoning\",\"text\":\"r\"}", Block(new ReasoningBlock("r")));
    }

    [Fact]
    public void ToolCallBlockKeepsArgumentsRaw()
    {
        Assert.Equal(
            "{\"type\":\"tool-call\",\"id\":\"c0\",\"name\":\"bash\",\"arguments\":\"{\\\"a\\\":1}\"}",
            Block(new ToolCallBlock(new ToolCallId("c0"), "bash", "{\"a\":1}")));
    }

    [Fact]
    public void ToolAdditionBlockHasNoToolKey()
    {
        // 上游那个键是 `tool?: never` —— "不可能有值"在 C# 里就是没有这个字段。
        // 写出 "tool": null 会让 v4 的键集判据把整行拒掉。
        Assert.Equal("{\"type\":\"tool-addition\",\"toolName\":\"grep\"}", Block(new ToolAdditionBlock("grep")));
        Assert.Equal("{\"type\":\"tool-removal\",\"toolName\":\"bash\"}", Block(new ToolRemovalBlock("bash")));
    }

    [Fact]
    public void ImageBlockOmitsNameAndOriginalDimensionsWhenAbsent()
    {
        Assert.Equal(
            "{\"type\":\"image\",\"attachment\":{\"attachmentId\":\"sha256:abc\","
            + "\"mediaType\":\"image/png\",\"bytes\":1234,\"width\":640,\"height\":480}}",
            Block(new ImageBlock(Bridge.Image())));
    }

    [Fact]
    public void ImageBlockWritesNameBeforeOriginalDimensions()
    {
        Assert.Equal(
            "{\"type\":\"image\",\"attachment\":{\"attachmentId\":\"sha256:abc\","
            + "\"mediaType\":\"image/png\",\"bytes\":1234,\"width\":640,\"height\":480,"
            + "\"name\":\"cat.png\",\"originalDimensions\":{\"width\":1280,\"height\":960}}}",
            Block(new ImageBlock(Bridge.Image("cat.png", new ImageDimensions(1280, 960)))));
    }

    [Fact]
    public void OffloadedImageBlockWritesTheMarkerOnlyWhenTrue()
    {
        Assert.Equal(
            "{\"type\":\"image\",\"attachment\":{\"attachmentId\":\"sha256:abc\","
            + "\"mediaType\":\"image/png\",\"bytes\":1234,\"width\":640,\"height\":480}}",
            Block(new ImageBlock(Bridge.Image(), Offloaded: false)));

        Assert.Equal(
            "{\"type\":\"image\",\"attachment\":{\"attachmentId\":\"sha256:abc\","
            + "\"mediaType\":\"image/png\",\"bytes\":1234,\"width\":640,\"height\":480},"
            + "\"offloaded\":true}",
            Block(new ImageBlock(Bridge.Image(), Offloaded: true)));
    }

    [Fact]
    public void FileBlockCarriesNameAndBytes()
    {
        Assert.Equal(
            "{\"type\":\"file\",\"attachment\":{\"attachmentId\":\"sha256:f\",\"name\":\"a.txt\",\"bytes\":9}}",
            Block(new FileBlock(new FileAttachmentRef(new AttachmentId("sha256:f"), "a.txt", 9))));
    }

    [Fact]
    public void ModelSourceWritesReplayStateOnlyWhenPresent()
    {
        Assert.Equal(
            "{\"kind\":\"model\",\"provider\":\"deepseek\",\"model\":\"chat\"}",
            Source(new ModelMessageSource("deepseek", "chat")));

        // replayState 是 unknown：内部可以任意嵌套，形状由适配器自己决定。
        Assert.Equal(
            "{\"kind\":\"model\",\"provider\":\"deepseek\",\"model\":\"chat\","
            + "\"replayState\":{\"native\":\"stop\",\"blocks\":[{\"id\":1},null]}}",
            Source(new ModelMessageSource(
                "deepseek",
                "chat",
                new Dictionary<string, object?>
                {
                    ["native"] = "stop",
                    ["blocks"] = new object?[] { new Dictionary<string, object?> { ["id"] = 1 }, null },
                })));
    }

    [Fact]
    public void OtherSourceKindsWriteOnlyTheFieldsTheyHave()
    {
        Assert.Equal("{\"kind\":\"user\"}", Source(new UserMessageSource()));
        Assert.Equal("{\"kind\":\"system-prompt\"}", Source(new SystemPromptMessageSource()));
        Assert.Equal("{\"kind\":\"tool\",\"callId\":\"c0\"}", Source(new ToolMessageSource(new ToolCallId("c0"))));
    }

    [Fact]
    public void UnknownSourceKindIsRefused()
    {
        // 上游的 MessageSourceMap 可以被插件合并扩展（真实日志里就有 kind:'runtime-context'
        // 带 form/sections 的载荷）。本仓只有四个子类，所以第五种只能拒绝 —— 登记 C153。
        Assert.Throws<NotSupportedException>(() => Source(new PluginSource()));
    }

    [Fact]
    public void UnknownBlockTypeIsRefused()
    {
        Assert.Throws<NotSupportedException>(() => Block(new PluginBlock()));
    }

    private static string Text(Message message) => SessionJsonText.Render(MessageJson.Encode(message));

    private static string Block(ContentBlock block) =>
        SessionJsonText.Render(MessageJson.EncodeBlock(block));

    private static string Source(MessageSource source) =>
        SessionJsonText.Render(MessageJson.EncodeSource(source));

    private sealed record PluginSource : MessageSource
    {
        public override string Kind => "runtime-context";
    }

    private sealed record PluginBlock : ContentBlock
    {
        public override string Type => "plugin-block";
    }
}
