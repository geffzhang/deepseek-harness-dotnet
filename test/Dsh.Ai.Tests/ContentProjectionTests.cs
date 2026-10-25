namespace Dsh.Ai.Tests;

using Dsh.Ai;

/// <summary>内容块投影的行为测试（上游 <c>content.ts</c>，492 行）。</summary>
/// <remarks>
/// 这一层产出的是**模型读到的文本**，所以每条断言都是逐字比对：
/// 多一个空格、少一个句号，缓存命中率会掉而内容看起来"没问题"。
/// </remarks>
public sealed class ContentProjectionTests
{
    private static readonly AttachmentId Digest = new("sha256:0123456789abcdef0123456789abcdef");

    [Fact]
    public void FileHandleText_WhenPathIsUnavailable_ShouldForbidClaimingItWasRead()
    {
        var text = ContentProjections.FileHandleText(new FileAttachmentRef(Digest, "notes.md", 12), null);

        Assert.Equal(
            "[File \"notes.md\" (12 bytes, sha256:01234567) was uploaded, but the current execution environment"
            + " cannot access a readable path. Report that limitation if its contents are needed;"
            + " do not claim to have read it.]",
            text);
    }

    [Fact]
    public void FileHandleText_WhenPathIsAvailable_ShouldNameTheCopyAndTheReadOnlyRule()
    {
        var text = ContentProjections.FileHandleText(
            new FileAttachmentRef(Digest, "notes.md", 12), "/tmp/att/notes.md");

        Assert.Equal(
            "[File \"notes.md\" (12 bytes, sha256:01234567): verbatim read-only copy saved at \"/tmp/att/notes.md\"."
            + " Read that path with your file tools when its contents are needed;"
            + " copy it to a writable location before modifying it."
            + " When delegating file work, include this saved path in the delegation prompt;"
            + " only subagents sharing this execution environment can read it.]",
            text);
    }

    [Fact]
    public void FileHandleText_WhenNameCarriesAQuote_ShouldEscapeItAsJsonStringifyDoes()
    {
        var text = ContentProjections.FileHandleText(new FileAttachmentRef(Digest, "a\"b.md", 1), null);

        Assert.Contains("File \"a\\\"b.md\" (1 bytes", text, StringComparison.Ordinal);
    }

    [Fact]
    public void TextOnlyImageText_ShouldNameOnlyTheShortDigest()
    {
        var text = ContentProjections.TextOnlyImageText(
            new ImageAttachmentRef(Digest, ImageMediaType.Png, 100, 4, 3));

        Assert.Equal(
            "[image omitted because this model accepts text only; attachment sha256:01234567]",
            text);
    }

    [Fact]
    public void RequestImageHandleText_WhenNoAccessPath_ShouldDescribePossibleReEncoding()
    {
        var text = ContentProjections.RequestImageHandleText(
            new ImageAttachmentRef(Digest, ImageMediaType.Png, 100, 640, 480),
            new ImageDimensions(320, 240));

        Assert.Equal(
            "Image sha256:0123456789abcdef0123456789abcdef; request preview 320x240px."
            + " It may be resized or re-encoded; source dimensions, format, and byte size may differ.",
            text);
    }

    [Fact]
    public void RequestImageHandleText_WhenNamed_ShouldQuoteTheNameBeforeTheId()
    {
        var text = ContentProjections.RequestImageHandleText(
            new ImageAttachmentRef(Digest, ImageMediaType.Jpeg, 100, 640, 480, "shot.jpg"),
            new ImageDimensions(640, 480));

        Assert.StartsWith("Image \"shot.jpg\" (sha256:0123456789abcdef0123456789abcdef);", text, StringComparison.Ordinal);
    }

    [Fact]
    public void RequestImageHandleText_WhenAccessPathExists_ShouldAppendTheNormalizedCopySentence()
    {
        var text = ContentProjections.RequestImageHandleText(
            new ImageAttachmentRef(Digest, ImageMediaType.Webp, 100, 640, 480),
            new ImageDimensions(320, 240),
            new ImageAttachmentAccess("/w/att.webp"));

        Assert.Equal(
            "Image sha256:0123456789abcdef0123456789abcdef; request preview 320x240px."
            + " Normalized copy (read-only; may be resized or re-encoded): \"/w/att.webp\" (640x480px, image/webp)."
            + " Source dimensions, format, and byte size may differ."
            + " Copy to a writable path ending in .webp before editing.",
            text);
    }

    [Fact]
    public void OffloadedImageText_WhenNoAccessPath_ShouldAskTheUserToReattach()
    {
        var text = ContentProjections.OffloadedImageText(
            new ImageAttachmentRef(Digest, ImageMediaType.Gif, 100, 10, 10));

        Assert.Equal(
            "[image omitted to fit request image limits; sha256:0123456789abcdef0123456789abcdef."
            + " No local normalized image path is available; ask the user to attach it again if needed.]",
            text);
    }

    [Fact]
    public void ProjectFilesToText_ShouldKeepTheHandleInTheOriginalPosition()
    {
        var messages = new IRequestMessage[]
        {
            User(new TextBlock("before")),
            User(new FileBlock(new FileAttachmentRef(Digest, "a.bin", 3))),
            User(new TextBlock("after")),
        };

        var projected = ContentProjections.ProjectFilesToText(messages, static _ => "/x/a.bin");

        var blocks = projected[1].Content;
        // 换成"先过滤再追加"会让模型读到调换顺序的内容，而没有任何一层会报错。
        Assert.IsType<TextBlock>(Assert.Single(blocks));
        Assert.StartsWith("[File \"a.bin\" (3 bytes", ((TextBlock)blocks[0]).Text, StringComparison.Ordinal);
    }

    [Fact]
    public void ProjectFilesToText_WhenNoFileIsPresent_ShouldReturnTheSameList()
    {
        var messages = new IRequestMessage[] { User(new TextBlock("plain")) };

        Assert.Same(messages, ContentProjections.ProjectFilesToText(messages, static _ => null));
    }

    [Fact]
    public void ProjectFilesToText_ShouldReplaceEveryOccurrenceOfTheSameFile()
    {
        var file = new FileBlock(new FileAttachmentRef(Digest, "a.bin", 3));
        var messages = new IRequestMessage[] { User(file, file) };

        var projected = ContentProjections.ProjectFilesToText(messages, static _ => null);

        Assert.Equal(2, projected[0].Content.Count);
        Assert.All(projected[0].Content, block => Assert.IsType<TextBlock>(block));
    }

    [Fact]
    public void ProjectImagesForTextModel_ShouldReplaceEveryImage()
    {
        var messages = new IRequestMessage[]
        {
            User(
                new TextBlock("look"),
                new ImageBlock(new ImageAttachmentRef(Digest, ImageMediaType.Png, 1, 1, 1))),
        };

        var projected = ContentProjections.ProjectImagesForTextModel(messages);

        Assert.Equal(2, projected[0].Content.Count);
        Assert.StartsWith("[image omitted because this model accepts text only", ((TextBlock)projected[0].Content[1]).Text, StringComparison.Ordinal);
    }

    [Fact]
    public void ProjectOffloadedImages_ShouldOnlyReplaceMarkedOccurrences()
    {
        var image = new ImageAttachmentRef(Digest, ImageMediaType.Png, 1, 1, 1);
        var messages = new IRequestMessage[]
        {
            User(new ImageBlock(image), new ImageBlock(image, Offloaded: true)),
        };

        var projected = ContentProjections.ProjectOffloadedImages(messages, static _ => "[offloaded]");

        // 已卸载的集合是持久化的表面事实：只替换带标记的那些，顺序不变。
        Assert.IsType<ImageBlock>(projected[0].Content[0]);
        Assert.Equal("[offloaded]", Assert.IsType<TextBlock>(projected[0].Content[1]).Text);
    }

    [Fact]
    public void RequiredImageOffload_WhenRequestFitsTheBudget_ShouldBeZero()
    {
        var messages = new IRequestMessage[] { User(Image(100)) };
        var budget = new LlmImageRequestBudget(ImageRepresentation.Raw, MaxBytes: 200, MaxImages: 2);

        Assert.Equal(0, ContentProjections.RequiredImageOffload(messages, budget, static _ => 100));
    }

    [Fact]
    public void RequiredImageOffload_WhenTooManyImages_ShouldCountFromTheOldest()
    {
        var messages = new IRequestMessage[] { User(Image(10), Image(10), Image(10), Image(10)) };
        var budget = new LlmImageRequestBudget(ImageRepresentation.Raw, MaxImages: 2);

        // 每条路由点名的张数必须一致，卸载决策才能由中立组件记录。
        Assert.Equal(2, ContentProjections.RequiredImageOffload(messages, budget, static _ => 10));
    }

    [Fact]
    public void RequiredImageOffload_WhenBytesAreExceeded_ShouldRemoveUntilTheTargetIsReached()
    {
        var messages = new IRequestMessage[] { User(Image(60), Image(60), Image(60)) };
        var budget = new LlmImageRequestBudget(ImageRepresentation.Raw, MaxBytes: 100);

        // 总量 180，超出 80；按最旧优先移除 60 后仍超出（120 > 100），所以移除两张。
        Assert.Equal(2, ContentProjections.RequiredImageOffload(messages, budget, static _ => 60));
    }

    [Fact]
    public void RequiredImageOffload_WhenRepresentationIsBase64_ShouldAccountEncodedLength()
    {
        var messages = new IRequestMessage[] { User(Image(100)) };
        var budget = new LlmImageRequestBudget(ImageRepresentation.Base64, MaxBytes: 100);

        // 100 字节 base64 之后是 136 字节，超出 100 的预算。
        Assert.Equal(1, ContentProjections.RequiredImageOffload(messages, budget, static _ => 100));
    }

    [Fact]
    public void RequiredImageOffload_ShouldIgnoreAlreadyOffloadedOccurrences()
    {
        var messages = new IRequestMessage[] { User(new ImageBlock(Attachment, Offloaded: true)) };
        var budget = new LlmImageRequestBudget(ImageRepresentation.Raw, MaxImages: 0);

        Assert.Equal(0, ContentProjections.RequiredImageOffload(messages, budget, static _ => 10));
    }

    [Fact]
    public void RequiredImageOffload_WhenQuantumIsZero_ShouldThrowInsteadOfSilentlyOffloadingEverything()
    {
        var messages = new IRequestMessage[] { User(Image(10), Image(10)) };
        var budget = new LlmImageRequestBudget(ImageRepresentation.Raw, MaxImages: 1, CountQuantum: 0);

        // 上游在量子为 0 时会算出 NaN 进而"全部卸载"；那种行为既不可预测也不是谁想要的。
        Assert.Throws<ArgumentOutOfRangeException>(
            () => ContentProjections.RequiredImageOffload(messages, budget, static _ => 10));
    }

    [Fact]
    public void ProjectToolUpdates_WhenRouteDeclaresNoUpdateMode_ShouldDropDeveloperMessages()
    {
        var messages = new IRequestMessage[]
        {
            User(new TextBlock("hi")),
            Developer(new ToolAdditionBlock("read_file")),
        };

        var projected = ContentProjections.ProjectToolUpdates(messages, null, null);

        Assert.Single(projected.Messages);
        Assert.Null(projected.Tools);
    }

    [Fact]
    public void ProjectToolUpdates_WhenRouteDeclaresNoUpdateMode_ShouldStripDeferLoading()
    {
        ToolSchema[] tools = [Tool("read_file", DeferLoading: true), Tool("grep")];

        var projected = ContentProjections.ProjectToolUpdates([User(new TextBlock("hi"))], tools, null);

        // 不支持更新的路由需要**立刻可用**的工具，延迟标记对它没有通道可用。
        Assert.All(projected.Tools!, tool => Assert.False(tool.DeferLoading));
    }

    [Fact]
    public void ProjectToolUpdates_WhenHistoryIsMissing_ShouldKeepToolsAndDropDeveloperMessages()
    {
        ToolSchema[] tools = [Tool("read_file", DeferLoading: true)];
        var messages = new IRequestMessage[] { Developer(new ToolAdditionBlock("read_file")) };

        var projected = ContentProjections.ProjectToolUpdates(messages, tools, ToolUpdate.InHistory);

        // 只靠当前 schema 无法解析历史更新引用的定义。
        Assert.Empty(projected.Messages);
        Assert.Same(tools, projected.Tools);
    }

    [Fact]
    public void ProjectToolUpdates_WhenThePrefixOmitsAnUpdate_ShouldFallBackToPlainDeclarations()
    {
        var missing = new MessageId("m-missing");
        var history = new ToolHistory(
            [Tool("read_file")],
            [new ToolHistoryUpdate(missing, [Tool("grep")])]);
        ToolSchema[] tools = [Tool("read_file"), Tool("grep")];

        var projected = ContentProjections.ProjectToolUpdates(
            [User(new TextBlock("hi"))], tools, ToolUpdate.InHistory, history);

        // 辅助调用常取历史前缀；前缀里缺了激活某个历史声明所需的更新时，只能退回当前声明。
        Assert.Same(tools, projected.Tools);
    }

    [Fact]
    public void ProjectToolUpdates_WhenInHistory_ShouldKeepInactiveDeclarations()
    {
        var history = new ToolHistory([Tool("read_file"), Tool("grep")], []);
        ToolSchema[] tools = [Tool("read_file")];

        var projected = ContentProjections.ProjectToolUpdates(
            [User(new TextBlock("hi"))], tools, ToolUpdate.InHistory, history);

        // 移除块只把工具停用，不丢弃它们的历史定义。
        Assert.Equal(2, projected.Tools!.Count);
    }

    [Fact]
    public void ProjectToolUpdates_WhenAdditionOnly_ShouldOmitInactiveDeclarations()
    {
        var history = new ToolHistory([Tool("read_file"), Tool("grep")], []);
        ToolSchema[] tools = [Tool("read_file")];

        var projected = ContentProjections.ProjectToolUpdates(
            [User(new TextBlock("hi"))], tools, ToolUpdate.AdditionOnly, history);

        // 没有移除通道时，声明列表只能省掉不活动的工具。
        Assert.Equal(new[] { "read_file" }, projected.Tools!.Select(static tool => tool.Name).ToArray());
    }

    [Fact]
    public void ProjectToolUpdates_WhenAdditionOnly_ShouldDropRemovalBlocks()
    {
        var messageId = new MessageId("m1");
        var history = new ToolHistory([Tool("read_file")], [new ToolHistoryUpdate(messageId, [])]);
        var messages = new IRequestMessage[]
        {
            new DeveloperMessage(messageId, [new ToolRemovalBlock("read_file")], UserMessageSource.Instance),
        };

        var projected = ContentProjections.ProjectToolUpdates(
            messages, [Tool("read_file")], ToolUpdate.AdditionOnly, history);

        // 只支持新增的路由无法通过历史停用一个工具。
        Assert.Empty(projected.Messages);
    }

    [Fact]
    public void ProjectToolUpdates_WhenInHistory_ShouldKeepRemovalBlocksForOfferedTools()
    {
        var messageId = new MessageId("m1");
        var history = new ToolHistory([Tool("read_file")], [new ToolHistoryUpdate(messageId, [])]);
        var messages = new IRequestMessage[]
        {
            new DeveloperMessage(messageId, [new ToolRemovalBlock("read_file")], UserMessageSource.Instance),
        };

        var projected = ContentProjections.ProjectToolUpdates(
            messages, [Tool("read_file")], ToolUpdate.InHistory, history);

        Assert.Single(projected.Messages);
        Assert.IsType<ToolRemovalBlock>(projected.Messages[0].Content[0]);
    }

    [Fact]
    public void ProjectToolUpdates_ShouldSkipAdditionsForToolsThatAreAlreadyOffered()
    {
        var messageId = new MessageId("m1");
        var history = new ToolHistory([Tool("read_file")], [new ToolHistoryUpdate(messageId, [])]);
        var messages = new IRequestMessage[]
        {
            new DeveloperMessage(messageId, [new ToolAdditionBlock("read_file")], UserMessageSource.Instance),
        };

        var projected = ContentProjections.ProjectToolUpdates(
            messages, [Tool("read_file")], ToolUpdate.InHistory, history);

        // 已经可用的工具不需要"激活"；把这条块发给模型只会占它一段上下文。
        Assert.Empty(projected.Messages);
    }

    [Fact]
    public void ProjectToolUpdates_ShouldKeepAnAdditionForADeferredBaselineTool()
    {
        var messageId = new MessageId("m1");
        var deferred = Tool("grep", DeferLoading: true);
        var history = new ToolHistory([deferred], [new ToolHistoryUpdate(messageId, [])]);
        var messages = new IRequestMessage[]
        {
            new DeveloperMessage(messageId, [new ToolAdditionBlock("grep")], UserMessageSource.Instance),
        };

        var projected = ContentProjections.ProjectToolUpdates(
            messages, [deferred], ToolUpdate.InHistory, history);

        Assert.Single(projected.Messages);
    }

    [Fact]
    public void ProjectToolUpdates_ShouldDropDeveloperMessagesFromEarlierDeclarationSeries()
    {
        var current = new MessageId("m1");
        var stale = new MessageId("m-old");
        var history = new ToolHistory([Tool("read_file")], [new ToolHistoryUpdate(current, [])]);
        var messages = new IRequestMessage[]
        {
            new DeveloperMessage(stale, [new ToolAdditionBlock("read_file")], UserMessageSource.Instance),
            new DeveloperMessage(current, [new TextBlock("keep")], UserMessageSource.Instance),
        };

        var projected = ContentProjections.ProjectToolUpdates(
            messages, [Tool("read_file")], ToolUpdate.InHistory, history);

        // 更早的声明序列不管当前工具集；保留的那条必须正是当前序列里的那条。
        Assert.Equal("keep", ((TextBlock)Assert.Single(projected.Messages).Content[0]).Text);
    }

    [Fact]
    public void ProjectToolUpdates_WhenNothingChanges_ShouldReturnTheSameList()
    {
        var messageId = new MessageId("m1");
        var history = new ToolHistory([Tool("read_file")], [new ToolHistoryUpdate(messageId, [])]);
        var messages = new IRequestMessage[] { User(new TextBlock("hi")) };

        var projected = ContentProjections.ProjectToolUpdates(
            messages, [Tool("read_file")], ToolUpdate.InHistory, history);

        // 返回原引用是契约：调用方靠"列表换没换"决定要不要重建请求。
        Assert.Same(messages, projected.Messages);
    }

    private static readonly ImageAttachmentRef Attachment =
        new(Digest, ImageMediaType.Png, 1, 1, 1);

    private static ImageBlock Image(long bytes) =>
        new(new ImageAttachmentRef(Digest, ImageMediaType.Png, bytes, 1, 1));

    private static ToolSchema Tool(string name, bool DeferLoading = false) =>
        new(name, $"{name} tool", new Dictionary<string, object?>(), DeferLoading);

    private static UserMessage User(params ContentBlock[] blocks) =>
        new(new MessageId("u1"), blocks, UserMessageSource.Instance);

    private static DeveloperMessage Developer(params ContentBlock[] blocks) =>
        new(new MessageId("d1"), blocks, UserMessageSource.Instance);
}
