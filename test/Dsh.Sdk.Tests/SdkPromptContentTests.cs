using System.Text.Json.Nodes;
using Dsh.Ai;
using Dsh.Sdk.Protocol;

namespace Dsh.Sdk.Tests;

/// <summary>
/// 上游 `server.ts:44-60` 的 `encodedImage` / `durablePromptContent`、
/// `attachment/admission.ts:15-27` 的 `decodeCanonicalBase64` / `admitEncodedImages`、
/// `admission.spec.ts` 的图片准入五条与 `server.spec.ts:327`/`:364`。
///
/// ⚠️ 全部走**帧层真入口** `JsonRpcLineTransport.OnRequest` → `SdkRequestDispatcher`
/// → `SdkInitializeHandler.SessionPromptAsync` → `SdkPromptContent.AdmitAsync`
/// → `ISdkImageStore.SaveImagesAsync`。被判的是 store 收到的批次与 wire 错误帧，
/// 不是把一个纯函数搬到测试里自测（§198「单元判据 ≠ 入口判据」）。
///
/// ⚠️ 每条判据都先成功 `initialize`（§393 的闸门）：成功路径正对照与档位前置同时成立。
/// store 在准入后返回有序 durable 引用，handler 把内联图片换成 ImageBlock 再投递，
/// 成功时 wire 带 `messageId`。错误期望只抄上游字面量整句，不引用生产常量。
/// </summary>
public sealed class SdkPromptContentTests
{
    private const string NonCanonicalMessage = "Image upload is not canonical base64.";
    private const string MissingStoreMessage = "SDK image prompt requires an attachment store";
    private const string NotInitializedMessage = "SDK server is not initialized";
    private const string StoreFailureMessage = "Image batch exceeds the configured image-count limit.";
    private const string ServerInfoJson =
        "{\"serverInfo\":{\"name\":\"deepseek-harness-sdk-runtime\",\"version\":\"0.0.1\"}}";

    /// <summary>上游 `admission.spec.ts` 的 delegation double：记录每次的完整批次。</summary>
    private sealed class RecordingImageStore : ISdkImageStore
    {
        public List<IReadOnlyList<SdkImageSaveInput>> Batches { get; } = [];

        public Exception? Failure { get; set; }

        public Task<IReadOnlyList<ImageAttachmentRef>> SaveImagesAsync(IReadOnlyList<SdkImageSaveInput> inputs)
        {
            Batches.Add(inputs);
            if (Failure is not null) throw Failure;
            return Task.FromResult(TestRefs(inputs));
        }
    }

    internal static IReadOnlyList<ImageAttachmentRef> TestRefs(IReadOnlyList<SdkImageSaveInput> inputs) =>
        inputs.Select((input, index) => new ImageAttachmentRef(
            new AttachmentId($"sha256:{index}"),
            input.MediaType switch
            {
                "image/jpeg" => ImageMediaType.Jpeg,
                "image/webp" => ImageMediaType.Webp,
                _ => ImageMediaType.Png,
            },
            input.Data.LongLength,
            Width: 0,
            Height: 0,
            Name: input.Name)).ToArray();

    private static JsonObject Baseline() =>
        new() { ["cwd"] = ".", ["provider"] = "mock", ["model"] = "mock" };

    private static void Wire(Pair pair, SdkInitializeHandler handler)
    {
        var dispatcher = new SdkRequestDispatcher(handler);
        pair.A.OnRequest((method, parameters) => dispatcher.HandleAsync(method, parameters));
        pair.Start();
    }

    private static async Task<Pair> ReadyAsync(SdkInitializeHandler handler)
    {
        var pair = Pair.Create();
        Wire(pair, handler);
        Assert.Equal(
            ServerInfoJson,
            (await pair.B.RequestAsync("initialize", Baseline()))?.ToJsonString());
        Assert.True(handler.Initialized);
        return pair;
    }

    private static JsonObject Prompt(params JsonNode?[] blocks)
    {
        var array = new JsonArray();
        foreach (var block in blocks) array.Add(block);
        return new JsonObject { ["sessionId"] = "s", ["contentBlocks"] = array };
    }

    private static JsonObject DurableFile(string id, string name, long bytes) =>
        new()
        {
            ["type"] = "file",
            ["attachment"] = new JsonObject
            {
                ["attachmentId"] = id,
                ["name"] = name,
                ["bytes"] = bytes,
            },
        };

    private static JsonObject DurableImage(string id) =>
        new()
        {
            ["type"] = "image",
            ["attachment"] = new JsonObject
            {
                ["attachmentId"] = id,
                ["mediaType"] = "image/png",
                ["bytes"] = 3,
                ["width"] = 1,
                ["height"] = 1,
            },
        };

    private static JsonObject InlineImage(string data, string mediaType = "image/png", string? name = null)
    {
        var block = new JsonObject { ["type"] = "image", ["data"] = data, ["mimeType"] = mediaType };
        if (name is not null) block["name"] = name;
        return block;
    }

    private static async Task<string> FailureAsync(Pair pair, JsonObject parameters)
    {
        var failure = await Assert.ThrowsAsync<JsonRpcResponseError>(
            () => pair.B.RequestAsync("session/prompt", parameters));
        Assert.Equal(-32603, failure.Code);
        return failure.Message;
    }

    [Fact]
    public async Task AnImageFreePromptNeverTouchesTheAttachmentStore()
    {
        var store = new RecordingImageStore();
        var pair = await ReadyAsync(new SdkInitializeHandler(new NoopRouteValidator(), new SdkSessionDirectoryStub("r"), new NoopWorkingDirectoryReader(), store));

        // ⚠️ 第二、三块都是**已经是 durable 引用**的附件（带 attachment、不带 data）：
        // 上游 `encodedImage` 判别只认带 data 的，把它们误判成内联就会去查 store。
        var delivered = (await pair.B.RequestAsync("session/prompt", Prompt(
            new JsonObject { ["type"] = "text", ["text"] = "hello" },
            DurableFile("file-1", "report.bin", 7),
            DurableImage("att-1"))))?.ToJsonString();

        Assert.Contains("messageId", delivered ?? "", StringComparison.Ordinal);
        Assert.Empty(store.Batches);
        pair.Close();
    }

    [Fact]
    public void T2530DurableImageAndFileBlocksBecomeTypedBlocks()
    {
        var projected = SdkPromptContent.ProjectBlocks(
            new JsonArray(DurableImage("att-1"), DurableFile("file-1", "report.bin", 7)), []);

        var image = Assert.IsType<ImageBlock>(projected[0]);
        Assert.Equal("att-1", image.Attachment.AttachmentId.Value);
        Assert.Equal(ImageMediaType.Png, image.Attachment.MediaType);
        var file = Assert.IsType<FileBlock>(projected[1]);
        Assert.Equal("file-1", file.Attachment.AttachmentId.Value);
        Assert.Equal("report.bin", file.Attachment.Name);
    }

    [Fact]
    public void T2531AnUnknownDurableMediaTypeIsRejectedByName()
    {
        var block = DurableImage("att-1");
        block["attachment"]!["mediaType"] = "image/tiff";

        Assert.Throws<ArgumentException>(() => SdkPromptContent.ProjectBlocks(new JsonArray(block), []));
    }

    [Fact]
    public async Task T2528InlineImagesBecomeOrderedImageBlocks()
    {
        var store = new RecordingImageStore();
        var blocks = new JsonArray(
            new JsonObject { ["type"] = "text", ["text"] = "before" },
            InlineImage("AQ==", "image/png", "first.png"),
            InlineImage("AAAA", "image/jpeg", "second.jpg"));

        var references = await SdkPromptContent.AdmitAsync(blocks, store);
        var projected = SdkPromptContent.ProjectBlocks(blocks, references);

        Assert.Equal(3, projected.Count);
        Assert.IsType<TextBlock>(projected[0]);
        Assert.Equal(references[0], Assert.IsType<ImageBlock>(projected[1]).Attachment);
        Assert.Equal(references[1], Assert.IsType<ImageBlock>(projected[2]).Attachment);
        Assert.Equal("first.png", references[0].Name);
        Assert.Equal("second.jpg", references[1].Name);
    }

    [Fact]
    public void T2529AMismatchedReferenceCountFailsLoud()
    {
        var blocks = new JsonArray(InlineImage("AQ=="));
        var references = new[] { new ImageAttachmentRef(new AttachmentId("sha256:0"), ImageMediaType.Png, 1, 0, 0) };

        Assert.Throws<InvalidOperationException>(() =>
            SdkPromptContent.ProjectBlocks(blocks, [.. references, .. references]));
        Assert.Throws<InvalidOperationException>(() =>
            SdkPromptContent.ProjectBlocks(blocks, []));
    }

    [Fact]
    public async Task InlineImagesAreDecodedIntoOneOrderedBatchWithCallerNames()
    {
        var store = new RecordingImageStore();
        var pair = await ReadyAsync(new SdkInitializeHandler(new NoopRouteValidator(), new SdkSessionDirectoryStub("r"), new NoopWorkingDirectoryReader(), store));

        var delivered = (await pair.B.RequestAsync("session/prompt", Prompt(
            new JsonObject { ["type"] = "text", ["text"] = "inspect" },
            InlineImage("AQ==", "image/png", "first.png"),
            InlineImage("AAAA", "image/jpeg"))))?.ToJsonString();

        Assert.Contains("messageId", delivered ?? "", StringComparison.Ordinal);
        var batch = Assert.Single(store.Batches);
        Assert.Equal(2, batch.Count);

        // 逐位钉解码字节（hex 字符串，避开「Assert.Equal(List,List) 只比引用」的坑）、
        // mediaType 与 name 的显式 present 位。
        Assert.Equal("01", Convert.ToHexString(batch[0].Data));
        Assert.Equal("image/png", batch[0].MediaType);
        Assert.Equal("first.png", batch[0].Name);
        Assert.True(batch[0].NamePresent);

        Assert.Equal("000000", Convert.ToHexString(batch[1].Data));
        Assert.Equal("image/jpeg", batch[1].MediaType);
        Assert.Null(batch[1].Name);
        Assert.False(batch[1].NamePresent);
        pair.Close();
    }

    [Fact]
    public async Task NonCanonicalBase64IsRejectedBeforeAnyStoreCall()
    {
        var store = new RecordingImageStore();
        var pair = await ReadyAsync(new SdkInitializeHandler(new NoopRouteValidator(), new SdkSessionDirectoryStub("r"), new NoopWorkingDirectoryReader(), store));

        // 上游 `admission.spec.ts` 的 `''` / `'AAA'` / `'!!!!'`，再加三档等价形状：
        // 缺填充、含非 base64 文本、带尾随空白（往返校验必须拒绝）。
        string[] malformed = ["", "AAA", "!!!!", "AQ=", "not base64!!", "AQ==\n"];
        foreach (var data in malformed)
        {
            Assert.Equal(NonCanonicalMessage, await FailureAsync(pair, Prompt(InlineImage(data))));
        }
        Assert.Empty(store.Batches);

        // 双向正对照：合法档仍会委托一次，不是「整条准入被废掉」。
        var delivered = (await pair.B.RequestAsync("session/prompt", Prompt(InlineImage("AQ=="))))?.ToJsonString();
        Assert.Contains("messageId", delivered ?? "", StringComparison.Ordinal);
        Assert.Single(store.Batches);
        pair.Close();
    }

    [Fact]
    public async Task AnInlineImageWithNoAttachmentStoreUsesTheUpstreamMessage()
    {
        // 未初始化档：闸门必须先于准入（§393 契约，不能被本片顶掉）。
        var cold = Pair.Create();
        Wire(cold, new SdkInitializeHandler(new NoopRouteValidator(), new SdkSessionDirectoryStub("r"), new NoopWorkingDirectoryReader()));
        Assert.Equal(
            NotInitializedMessage,
            await FailureAsync(cold, Prompt(InlineImage("AQ=="))));
        cold.Close();

        // 初始化档 + 无 store：上游 `server.spec.ts:364` 的逐字消息。
        var pair = await ReadyAsync(new SdkInitializeHandler(new NoopRouteValidator(), new SdkSessionDirectoryStub("r"), new NoopWorkingDirectoryReader()));
        Assert.Equal(
            MissingStoreMessage,
            await FailureAsync(pair, Prompt(InlineImage("AQ=="))));

        // 正对照：同一个无 store 的 handler，纯文本 prompt 不触发 store 检查。
        // ⚠️ 【§609】纯文本档现在**成功投递**（不再 fail-loud）——正对照要钉的是
        // "没去查 store"，所以断言换成"成功"而不是某条错误文案。
        var delivered = (await pair.B.RequestAsync("session/prompt", Prompt(
            new JsonObject { ["type"] = "text", ["text"] = "plain" })))?.ToJsonString();
        Assert.Contains("messageId", delivered ?? "", StringComparison.Ordinal);
        pair.Close();
    }

    [Fact]
    public async Task AStoreFailureIsPropagatedWithoutWrapping()
    {
        var store = new RecordingImageStore();
        var pair = await ReadyAsync(new SdkInitializeHandler(new NoopRouteValidator(), new SdkSessionDirectoryStub("r"), new NoopWorkingDirectoryReader(), store));
        store.Failure = new InvalidOperationException(StoreFailureMessage);

        Assert.Equal(
            StoreFailureMessage,
            await FailureAsync(pair, Prompt(InlineImage("AQ=="))));
        Assert.Single(store.Batches);

        // 正对照：关掉故障后同一批次照常走到 fail-loud，不是「整条链被废掉」。
        store.Failure = null;
        var delivered = (await pair.B.RequestAsync("session/prompt", Prompt(InlineImage("AQ=="))))?.ToJsonString();
        Assert.Contains("messageId", delivered ?? "", StringComparison.Ordinal);
        Assert.Equal(2, store.Batches.Count);
        pair.Close();
    }
}
