namespace Dsh.Acp.Tests;

using Dsh.Ai;

/// <summary>
/// 已提交助手块 → ACP wire 内容的投影（上游
/// <c>packages/acp/acp/tests/content.spec.ts:208-231</c>；<c>Dsh.Acp</c> 第七格）。
/// </summary>
/// <remarks>
/// <para>
/// <b>选片与判重：</b> §435 尾主推荐量 <c>content.ts::assistantBlockToAcp</c>。
/// 扫全仓 <c>test/</c>／<c>src/</c> 后确认 <c>readImage</c> 投影零引用；
/// 上游 <c>StoredImageAttachment { ref, data }</c> 的 <c>mimeType</c> 取自
/// **读回的** <c>stored.ref.mediaType</c>，不是入参 <c>block.attachment</c>。
/// §432 <c>AcpUpdates.AssistantUpdates</c> 虽内联了 text／reasoning 过滤，
/// 但那是 <c>AcpSessionUpdate</c> 输出面且 <b>reasoning 方向相反</b>
/// （非空 reasoning 发 thought chunk，这里一律 undefined）⇒ 按 §198 属独立观察点，
/// 同一条过滤规则不虚增报数。canonical base64 的**解码**已由 §394 判过
/// （<c>N017</c>），本片是编码方向、不重复报数。
/// </para>
/// <para>
/// <b>⚠️ 不硬接真服务：</b> <c>C068</c> 仍是 <c>gap</c>，附件存储无生产消费者。
/// 夹具用显式布尔位＋始终在场的 <c>ReadImage</c> 委托，于是「放开门」的变异
/// 得到「委托真的被调用」而不是空引用崩溃（与 §433／§435 同款改钉等价后果）。
/// 输出复用 §434 的 <see cref="AcpPromptBlock"/> 联合，不另造 DTO。
/// </para>
/// <para>
/// <b>⚠️ 形状差按 §198 改钉等价后果：</b> 上游 <c>ErrorOptions { cause }</c>
/// 是 <c>InnerException</c>；<c>Uint8Array</c> 是 <c>byte[]</c>；
/// <c>readImage(ref, signal?)</c> 的 <c>signal</c> 在本入口<b>不传</b>，本仓一致。
/// </para>
/// <para>
/// <b>⚠️ 否定断言必配成功路径正对照：</b> 每个拒绝档都在<b>同一个夹具</b>上
/// 换成成功委托再发一次 image，确认真能读回并投影，否则「整条链被废掉」也全绿。
/// </para>
/// </remarks>
public sealed class AcpAssistantContentTests
{
    private static ImageAttachmentRef Png(string id = "sha256:a") =>
        new(new AttachmentId(id), ImageMediaType.Png, 1, 1, 1);

    private sealed class Rig
    {
        public bool StoreMounted = true;
        public int ReadCalls;
        public ImageAttachmentRef? LastRef;

        public Func<ImageAttachmentRef, ValueTask<AcpStoredImage>>? Override;

        public ValueTask<AcpStoredImage> Read(ImageAttachmentRef reference)
        {
            ReadCalls++;
            LastRef = reference;
            return Override is not null
                ? Override(reference)
                : new ValueTask<AcpStoredImage>(
                    new AcpStoredImage(reference, new byte[] { 1 }));
        }

        public AcpDeliveryServices Services => new(StoreMounted, Read);

        public Task<AcpPromptBlock?> Run(
            ContentBlock block,
            AcpDeliveryServices? services = null) =>
            AcpAssistantContent.AssistantBlockToAcpAsync(
                block, services ?? Services).AsTask();
    }

    /// <summary>
    /// 一比一 <c>content.spec.ts:210-214</c>：只有非空可见文本成为 wire text，
    /// reasoning／file／tool-call 一律不投影；空白文本不是空串（不按 Trim 语义）。
    /// 这些档<b>一次都不碰附件服务</b>，末尾配 image 成功档作正对照。
    /// </summary>
    [Fact]
    public async Task ProjectsOnlyNonEmptyVisibleTextAndNeverTouchesTheStore()
    {
        var rig = new Rig();

        Assert.Null(await rig.Run(new TextBlock("")));
        Assert.Equal(
            new AcpTextPromptBlock("hello"),
            await rig.Run(new TextBlock("hello")));
        Assert.Equal(
            new AcpTextPromptBlock(" "),
            await rig.Run(new TextBlock(" ")));
        Assert.Null(await rig.Run(new ReasoningBlock("private")));
        Assert.Null(await rig.Run(new FileBlock(
            new FileAttachmentRef(new AttachmentId("sha256:f"), "a.txt", 1))));
        Assert.Null(await rig.Run(new ToolCallBlock(
            new ToolCallId("call-1"), "tool", "{}")));
        Assert.Equal(0, rig.ReadCalls);

        // 正对照：同一夹具换成 image 块，服务真被读、真投影。
        Assert.Equal(
            new AcpImagePromptBlock("AQ==", "image/png"),
            await rig.Run(new ImageBlock(Png())));
        Assert.Equal(1, rig.ReadCalls);
        Assert.Equal(Png(), rig.LastRef);
    }

    /// <summary>
    /// 一比一 <c>content.spec.ts:216-218</c>：store 缺席（服务整体缺席／布尔位缺席
    /// 两档）都按 internal 拒绝，逐字消息且不碰 <c>readImage</c>。
    /// </summary>
    [Fact]
    public async Task RequiresAMountedStoreBeforeReadingAssistantImages()
    {
        var absent = await Assert.ThrowsAsync<AcpContentException>(
            () => AcpAssistantContent.AssistantBlockToAcpAsync(
                new ImageBlock(Png()), null).AsTask());
        Assert.Equal(AcpContentFailureKind.Internal, absent.Kind);
        Assert.Equal(
            "cannot deliver assistant image: no attachment store is mounted",
            absent.Message);

        var rig = new Rig { StoreMounted = false };
        var error = await Assert.ThrowsAsync<AcpContentException>(
            () => rig.Run(new ImageBlock(Png())));
        Assert.Equal(AcpContentFailureKind.Internal, error.Kind);
        Assert.Equal(
            "cannot deliver assistant image: no attachment store is mounted",
            error.Message);
        Assert.Equal(0, rig.ReadCalls);

        // 正对照：同一夹具把 store 挂上，真读回并投影。
        rig.StoreMounted = true;
        Assert.Equal(
            new AcpImagePromptBlock("AQ==", "image/png"),
            await rig.Run(new ImageBlock(Png())));
        Assert.Equal(1, rig.ReadCalls);
    }

    /// <summary>
    /// 一比一 <c>content.spec.ts:219-222</c>：读回失败（结构化附件错误／普通异常
    /// 两档）都是 internal 且换成本仓固定的协议消息；<c>ErrorOptions { cause }</c>
    /// 落到 <c>InnerException</c>，传给 store 的 durable 引用逐值等于入参块。
    /// </summary>
    [Fact]
    public async Task ReadFailuresBecomeInternalWithTheExactProtocolMessage()
    {
        Exception[] causes =
        [
            new AcpAttachmentException("gone", "ATTACHMENT_NOT_FOUND"),
            new Exception("disk vanished"),
        ];

        foreach (var cause in causes)
        {
            var rig = new Rig { Override = _ => throw cause };
            var error = await Assert.ThrowsAsync<AcpContentException>(
                () => rig.Run(new ImageBlock(Png("sha256:input"))));
            Assert.Equal(AcpContentFailureKind.Internal, error.Kind);
            Assert.Equal(
                "cannot deliver assistant image: the attachment is unavailable or corrupt",
                error.Message);
            Assert.Same(cause, error.InnerException);
            Assert.Equal(1, rig.ReadCalls);
            Assert.Equal(Png("sha256:input"), rig.LastRef);

            // 正对照：同一夹具换成成功委托，真投影 wire image。
            rig.Override = null;
            Assert.Equal(
                new AcpImagePromptBlock("AQ==", "image/png"),
                await rig.Run(new ImageBlock(Png("sha256:input"))));
            Assert.Equal(2, rig.ReadCalls);
        }
    }

    /// <summary>
    /// 一比一 <c>content.spec.ts:223-230</c>：成功档 <c>data</c> 取自**读回的字节**、
    /// <c>mimeType</c> 取自**读回的 ref**（上游 <c>stored.ref.mediaType</c>），
    /// 与入参块的 ref 故意不同；四个光栅媒体字面量逐位。
    /// </summary>
    [Fact]
    public async Task DeliversVerifiedBytesAndTheReadBackMediaType()
    {
        // 入参 ref 是 gif / bytes=999；读回 ref 是 jpeg / bytes=1，字节是 [2]。
        // 任一处误用入参块都会当场打红。
        var inputRef = new ImageAttachmentRef(
            new AttachmentId("sha256:input"), ImageMediaType.Gif, 999, 9, 9);
        var readBack = new ImageAttachmentRef(
            new AttachmentId("sha256:read"), ImageMediaType.Jpeg, 1, 1, 1);

        var rig = new Rig
        {
            Override = _ => new ValueTask<AcpStoredImage>(
                new AcpStoredImage(readBack, new byte[] { 2 })),
        };
        Assert.Equal(
            new AcpImagePromptBlock("Ag==", "image/jpeg"),
            await rig.Run(new ImageBlock(inputRef)));
        Assert.Equal(1, rig.ReadCalls);
        Assert.Equal(inputRef, rig.LastRef);

        (ImageMediaType Media, string Wire)[] mediaTypes =
        [
            (ImageMediaType.Png, "image/png"),
            (ImageMediaType.Jpeg, "image/jpeg"),
            (ImageMediaType.Webp, "image/webp"),
            (ImageMediaType.Gif, "image/gif"),
        ];

        foreach (var (media, wire) in mediaTypes)
        {
            var variant = new Rig
            {
                Override = _ => new ValueTask<AcpStoredImage>(
                    new AcpStoredImage(
                        new ImageAttachmentRef(
                            new AttachmentId("sha256:x"), media, 1, 1, 1),
                        new byte[] { 1 })),
            };
            Assert.Equal(
                new AcpImagePromptBlock("AQ==", wire),
                await variant.Run(new ImageBlock(inputRef)));
            Assert.Equal(inputRef, variant.LastRef);
        }
    }
}
