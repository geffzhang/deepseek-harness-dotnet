namespace Dsh.Acp.Tests;

using Dsh.Ai;

/// <summary>
/// ACP prompt 的图片持久化全链（上游
/// <c>packages/acp/acp/tests/content.spec.ts:88-108,110-205</c>；<c>Dsh.Acp</c> 第六格）。
/// </summary>
/// <remarks>
/// <para>
/// <b>选片与判重：</b> §434 尾主推荐量 <c>content.ts</c> 的图片持久化与
/// <c>assistantBlockToAcp</c>。扫全仓 <c>test/</c>／<c>src/</c> 后确认四个观察点
/// 在本仓<b>零引用</b>：九个 image-admission code 白名单、写前／写后取消、
/// 有序 <c>ImageAttachmentRef</c> 重建、<c>readImage</c>。本片收前三个
/// （<c>content.spec.ts</c> 第 3／4／5 条 <c>it</c> 加第 2 条的
/// <c>saveImages.not.toHaveBeenCalled()</c> 与第 6 条的 image-only 重建）；
/// <c>assistantBlockToAcp</c> 的 <c>readImage</c> 是独立一格，留后续片。
/// <c>decodeImage</c> 的 canonical base64 已由 §394 <c>SdkPromptContentTests</c>
/// 判过（<c>N017</c>），按 §198 不重复报数，此处只用它的拒绝后果当服务门的前置。
/// </para>
/// <para>
/// <b>⚠️ 不硬接真服务：</b> 本仓 <c>C068</c> 仍是 <c>gap</c>，附件存储没有生产
/// 消费者。夹具用两个<b>始终在场</b>的委托 + 显式布尔位表达服务缺席，
/// 于是「放开服务门」的变异会得到「委托被真的调用」（判据逐档断言调用次数），
/// 而不是空引用崩溃 —— 与 §433 <c>AcpImagePromptFacts</c> 同款改钉等价后果。
/// 输出用本仓真 <see cref="ImageBlock"/>／<see cref="ImageAttachmentRef"/>，
/// 不另造 DTO。
/// </para>
/// <para>
/// <b>⚠️ 取消信号的形状差：</b> 上游 <c>AbortController.abort(reason)</c> 会抛
/// 调用方给的那个 <c>Error</c>；C# <c>CancellationToken</c> 没有自定义 reason，
/// 只抛 <c>OperationCanceledException</c>。判据改钉等价后果：写前取消 ⇒ store
/// 零调用但目录查询已发生；写后取消 ⇒ store 恰好一次、内容没有重建。
/// </para>
/// <para>
/// <b>⚠️ 否定断言必配成功路径正对照：</b> 每个拒绝档都在<b>同一个夹具</b>上
/// 再发一条合法 prompt，确认真能走到 write 并重建，否则「整条链被废掉」也全绿。
/// </para>
/// </remarks>
public sealed class AcpImageAdmissionTests
{
    private static readonly AcpImagePromptBlock Inline = new("AQ==", "image/png");

    private static readonly AcpAdmissionRoute DefaultRoute = new("mock", "vision");

    private static ImageMediaType ToMediaType(string wire) => wire switch
    {
        "image/png" => ImageMediaType.Png,
        "image/jpeg" => ImageMediaType.Jpeg,
        "image/webp" => ImageMediaType.Webp,
        "image/gif" => ImageMediaType.Gif,
        _ => throw new ArgumentOutOfRangeException(nameof(wire), wire, "unknown raster media type"),
    };

    private static ImageAttachmentRef Ref(int index, string mediaType) =>
        new(new AttachmentId("sha256:" + index), ToMediaType(mediaType), 1, 1, 1);

    private static LlmModelInfo Vision(string provider, string model) => new()
    {
        Provider = provider,
        Id = model,
        Name = model,
        InputModalities = [ModelModality.Text, ModelModality.Image],
    };

    /// <summary>结构化 code 判定的「跨包」反例：不是 <c>AcpAttachmentException</c>。</summary>
    private sealed class ForeignCodedException(string message, string code)
        : Exception(message), IAcpCodedAttachmentError
    {
        public string Code { get; } = code;
    }

    private sealed class Rig
    {
        public bool StoreMounted = true;
        public bool LlmMounted = true;
        public int SaveCalls;
        public int ResolveCalls;
        public string? Provider;
        public string? Model;
        public IReadOnlyList<AcpSavedImage>? Batch;

        public Func<IReadOnlyList<AcpSavedImage>, CancellationToken, ValueTask<IReadOnlyList<ImageAttachmentRef>>>? SaveOverride;
        public Func<string, string, CancellationToken, ValueTask<LlmModelInfo?>>? ResolveOverride;

        public ValueTask<IReadOnlyList<ImageAttachmentRef>> Save(
            IReadOnlyList<AcpSavedImage> inputs, CancellationToken cancellationToken)
        {
            SaveCalls++;
            Batch = inputs;
            if (SaveOverride is not null)
            {
                return SaveOverride(inputs, cancellationToken);
            }

            var refs = new ImageAttachmentRef[inputs.Count];
            for (var i = 0; i < inputs.Count; i++)
            {
                refs[i] = Ref(i + 1, inputs[i].MediaType);
            }

            return new ValueTask<IReadOnlyList<ImageAttachmentRef>>(refs);
        }

        public ValueTask<LlmModelInfo?> Resolve(
            string provider, string model, CancellationToken cancellationToken)
        {
            ResolveCalls++;
            Provider = provider;
            Model = model;
            return ResolveOverride is not null
                ? ResolveOverride(provider, model, cancellationToken)
                : new ValueTask<LlmModelInfo?>(Vision(provider, model));
        }

        public AcpAdmissionServices Services => new(StoreMounted, Save, LlmMounted, Resolve);

        public Task<IReadOnlyList<ContentBlock>> Run(
            IReadOnlyList<AcpPromptBlock> prompt,
            AcpAdmissionRoute? route = null,
            CancellationToken cancellationToken = default,
            bool imageEnabled = true) =>
            AcpImageAdmission.AdmitAsync(
                prompt,
                imageEnabled,
                route ?? DefaultRoute,
                Services,
                cancellationToken).AsTask();
    }

    /// <summary>
    /// 一比一 <c>content.spec.ts:116-128,146-148</c>：store 缺席、route 无法解析、
    /// llm 缺席都在任何写入之前按 invalid 拒绝；成功档把精确 provider/model
    /// 传进目录，并把已解码批次交给 store。
    /// </summary>
    [Fact]
    public async Task RequiresMountedStoreAndResolvableRouteBeforeAnyWrite()
    {
        AcpPromptBlock[] prompt = [Inline];

        var noServices = await Assert.ThrowsAsync<AcpContentException>(
            () => AcpImageAdmission.AdmitAsync(prompt, true, DefaultRoute, null).AsTask());
        Assert.Contains("no attachment store", noServices.Message);
        Assert.Equal(AcpContentFailureKind.Invalid, noServices.Kind);

        // StoreMounted=false 时委托仍在场：放开门会真的调用它，所以零调用是判据。
        var noStore = new Rig { StoreMounted = false };
        var noStoreError = await Assert.ThrowsAsync<AcpContentException>(() => noStore.Run(prompt));
        Assert.Contains("no attachment store", noStoreError.Message);
        Assert.Equal(AcpContentFailureKind.Invalid, noStoreError.Kind);
        Assert.Equal(0, noStore.SaveCalls);
        Assert.Equal(0, noStore.ResolveCalls);

        var noRoute = new Rig();
        var noRouteError = await Assert.ThrowsAsync<AcpContentException>(
            () => AcpImageAdmission.AdmitAsync(
                prompt, true, null, noRoute.Services).AsTask());
        Assert.Contains("route could not be resolved", noRouteError.Message);
        Assert.Equal(AcpContentFailureKind.Invalid, noRouteError.Kind);
        Assert.Equal(0, noRoute.SaveCalls);

        // route 传 null 与 llm 缺席是两道独立的门，消息相同但落点不同。
        var noLlm = new Rig { LlmMounted = false };
        var noLlmError = await Assert.ThrowsAsync<AcpContentException>(() => noLlm.Run(prompt));
        Assert.Contains("route could not be resolved", noLlmError.Message);
        Assert.Equal(AcpContentFailureKind.Invalid, noLlmError.Kind);
        Assert.Equal(0, noLlm.ResolveCalls);
        Assert.Equal(0, noLlm.SaveCalls);

        // 正对照：精确路由参数、已解码批次、同序 durable 引用逐位相等。
        var ok = new Rig();
        var exact = new AcpAdmissionRoute("live", "vision-2");
        var content = await ok.Run(prompt, exact);
        Assert.Equal("live", ok.Provider);
        Assert.Equal("vision-2", ok.Model);
        Assert.Equal(1, ok.ResolveCalls);
        Assert.Equal(1, ok.SaveCalls);
        Assert.NotNull(ok.Batch);
        var saved = Assert.Single(ok.Batch!);
        Assert.Equal(new byte[] { 1 }, saved.Data);
        Assert.Equal("image/png", saved.MediaType);
        Assert.Equal(new ImageBlock(Ref(1, "image/png")), Assert.Single(content));
    }

    /// <summary>
    /// 一比一 <c>content.spec.ts:88-107</c> 的 <c>saveImages.not.toHaveBeenCalled()</c>：
    /// 第一遍 wire 校验失败时，附件与目录两个服务都<b>一次都没被碰过</b>。
    /// </summary>
    [Fact]
    public async Task WireRejectionHappensBeforeAnyServiceCall()
    {
        (AcpPromptBlock Block, string Message)[] cases =
        [
            (new AcpImagePromptBlock("AQ==", "image/tiff"), "mimeType"),
            (new AcpImagePromptBlock("not base64", "image/png"), "canonical base64"),
            (new AcpImagePromptBlock("AB==", "image/png"), "canonical base64"),
            (new AcpAudioPromptBlock("AQ==", "audio/wav"), "audio prompt"),
            (new AcpEmbeddedResourcePromptBlock("file:///tmp/a", "a"), "embedded resource"),
        ];

        foreach (var (block, message) in cases)
        {
            var rig = new Rig();
            var error = await Assert.ThrowsAsync<AcpContentException>(() => rig.Run([block]));
            Assert.Contains(message, error.Message);
            Assert.Equal(AcpContentFailureKind.Invalid, error.Kind);
            Assert.Equal(0, rig.SaveCalls);
            Assert.Equal(0, rig.ResolveCalls);

            // 正对照：同一个夹具再发一条合法图片，服务真被调用并重建。
            var admitted = await rig.Run([Inline]);
            Assert.Equal(new ImageBlock(Ref(1, "image/png")), Assert.Single(admitted));
            Assert.Equal(1, rig.SaveCalls);
            Assert.Equal(1, rig.ResolveCalls);
        }
    }

    /// <summary>
    /// 一比一 <c>content.spec.ts:130-144</c>：目录查询失败是 internal，
    /// 而「未知／明确为空／只有文本」三种模态声明都是 invalid 且点名模型。
    /// </summary>
    [Fact]
    public async Task CatalogFailuresAreInternalWhileMissingModalitiesAreInvalid()
    {
        var broken = new Rig
        {
            ResolveOverride = (_, _, _) => throw new InvalidOperationException("catalog down"),
        };
        var failure = await Assert.ThrowsAsync<AcpContentException>(() => broken.Run([Inline]));
        Assert.Contains("route could not be verified", failure.Message);
        Assert.Equal(AcpContentFailureKind.Internal, failure.Kind);
        Assert.Equal(0, broken.SaveCalls);

        LlmModelInfo[] missing =
        [
            new() { Provider = "mock", Id = "vision", Name = "vision" },
            new() { Provider = "mock", Id = "vision", Name = "vision", InputModalities = [] },
            new() { Provider = "mock", Id = "vision", Name = "vision", InputModalities = [ModelModality.Text] },
        ];

        foreach (var info in missing)
        {
            var rig = new Rig
            {
                ResolveOverride = (_, _, _) => new ValueTask<LlmModelInfo?>(info),
            };
            var error = await Assert.ThrowsAsync<AcpContentException>(() => rig.Run([Inline]));
            Assert.Contains("does not declare image input", error.Message);
            Assert.Contains("vision", error.Message);
            Assert.Equal(AcpContentFailureKind.Invalid, error.Kind);
            Assert.Equal(0, rig.SaveCalls);

            // 正对照：同一夹具换成明确含 Image 的目录，真写并重建。
            rig.ResolveOverride = null;
            var admitted = await rig.Run([Inline]);
            Assert.Equal(new ImageBlock(Ref(1, "image/png")), Assert.Single(admitted));
            Assert.Equal(1, rig.SaveCalls);
        }
    }

    /// <summary>
    /// 一比一 <c>content.spec.ts:151-166</c> ＋ 上游 <c>error.ts</c> 的九个
    /// <c>IMAGE_ADMISSION_ERROR_CODES</c>：策略失败原样透传消息并归 invalid，
    /// 耐久写故障归 internal 且换成固定消息；分类按 <c>code</c> 而非异常类型。
    /// </summary>
    [Fact]
    public async Task NinePolicyCodesStayInvalidWhileWriteFaultsBecomeInternal()
    {
        string[] policyCodes =
        [
            "TOO_MANY_IMAGES",
            "IMAGES_TOO_LARGE",
            "UNSUPPORTED_IMAGE_TYPE",
            "INVALID_IMAGE_BASE64",
            "INVALID_IMAGE",
            "IMAGE_TYPE_MISMATCH",
            "IMAGE_TOO_LARGE",
            "IMAGE_TOO_MANY_PIXELS",
            "IMAGE_DIMENSION_TOO_LARGE",
        ];

        foreach (var code in policyCodes)
        {
            var rig = new Rig
            {
                SaveOverride = (_, _) => throw new AcpAttachmentException("too many", code),
            };
            var error = await Assert.ThrowsAsync<AcpContentException>(() => rig.Run([Inline]));
            Assert.Equal("too many", error.Message);
            Assert.Equal(AcpContentFailureKind.Invalid, error.Kind);
            Assert.Equal(1, rig.SaveCalls);

            // 正对照：同一夹具换成写故障 code，落到 internal 的固定消息。
            rig.SaveOverride = (_, _) => throw new AcpAttachmentException(
                "disk failed", "ATTACHMENT_WRITE_FAILED");
            var fault = await Assert.ThrowsAsync<AcpContentException>(() => rig.Run([Inline]));
            Assert.Equal("unable to persist the prompt image batch", fault.Message);
            Assert.Equal(AcpContentFailureKind.Internal, fault.Kind);
        }

        Exception[] durableFaults =
        [
            new AcpAttachmentException("disk failed", "ATTACHMENT_WRITE_FAILED"),
            new AcpAttachmentException("corrupt object", "ATTACHMENT_CORRUPT"),
            new Exception("unknown store failure"),
        ];

        foreach (var cause in durableFaults)
        {
            var rig = new Rig { SaveOverride = (_, _) => throw cause };
            var error = await Assert.ThrowsAsync<AcpContentException>(() => rig.Run([Inline]));
            Assert.Equal("unable to persist the prompt image batch", error.Message);
            Assert.Equal(AcpContentFailureKind.Internal, error.Kind);
        }

        // 上游 isImageAdmissionError 是结构化判定（'code' in error），不按原型链：
        // 换一个完全无关的异常类型，只要带同一个 code，分类必须不变。
        var foreign = new Rig
        {
            SaveOverride = (_, _) => throw new ForeignCodedException("too many", "TOO_MANY_IMAGES"),
        };
        var structural = await Assert.ThrowsAsync<AcpContentException>(() => foreign.Run([Inline]));
        Assert.Equal("too many", structural.Message);
        Assert.Equal(AcpContentFailureKind.Invalid, structural.Kind);

        foreign.SaveOverride = (_, _) => throw new ForeignCodedException(
            "disk failed", "ATTACHMENT_CORRUPT");
        var structuralFault = await Assert.ThrowsAsync<AcpContentException>(() => foreign.Run([Inline]));
        Assert.Equal("unable to persist the prompt image batch", structuralFault.Message);
        Assert.Equal(AcpContentFailureKind.Internal, structuralFault.Kind);
    }

    /// <summary>
    /// 一比一 <c>content.spec.ts:168-186</c>：写前取消不碰 store，写后取消
    /// store 恰好一次且不再重建内容；两侧都配不取消的成功路径正对照。
    /// </summary>
    [Fact]
    public async Task CancellationOnBothSidesNeverQueuesContent()
    {
        var before = new Rig();
        using var beforeCts = new CancellationTokenSource();
        beforeCts.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(
            () => before.Run([Inline], cancellationToken: beforeCts.Token));
        Assert.Equal(0, before.SaveCalls);
        Assert.Equal(1, before.ResolveCalls);
        Assert.Equal("mock", before.Provider);
        Assert.Equal("vision", before.Model);

        var after = new Rig();
        using var afterCts = new CancellationTokenSource();
        after.SaveOverride = (_, _) =>
        {
            afterCts.Cancel();
            return new ValueTask<IReadOnlyList<ImageAttachmentRef>>([Ref(1, "image/png")]);
        };
        await Assert.ThrowsAsync<OperationCanceledException>(
            () => after.Run([Inline], cancellationToken: afterCts.Token));
        Assert.Equal(1, after.SaveCalls);

        // 正对照：同一夹具不再取消，真重建一个 ImageBlock。
        after.SaveOverride = null;
        var admitted = await after.Run([Inline]);
        Assert.Equal(new ImageBlock(Ref(1, "image/png")), Assert.Single(admitted));
        Assert.Equal(2, after.SaveCalls);
    }

    /// <summary>
    /// 一比一 <c>content.spec.ts:190-194</c> 的 image-only 档，并把
    /// 「有序 <c>ImageAttachmentRef</c> 重建」按观察点逐位钉死：
    /// 图片处先 flush 文本、空文本不产生空块、refs 与输入批次同序。
    /// </summary>
    [Fact]
    public async Task RebuildsImagesAndTextInWireOrderWithoutEmptyBlocks()
    {
        var imageOnly = new Rig();
        var single = await imageOnly.Run([Inline]);
        Assert.Equal(new ImageBlock(Ref(1, "image/png")), Assert.Single(single));
        Assert.Equal(1, imageOnly.SaveCalls);

        var mixed = new Rig();
        AcpPromptBlock[] blocks =
        [
            new AcpTextPromptBlock("a"),
            new AcpImagePromptBlock("AQ==", "image/png"),
            new AcpTextPromptBlock("b"),
            new AcpImagePromptBlock("Ag==", "image/jpeg"),
            new AcpTextPromptBlock("c"),
        ];
        var content = await mixed.Run(blocks);
        Assert.Equal(5, content.Count);
        Assert.Equal("a", Assert.IsType<TextBlock>(content[0]).Text);
        Assert.Equal(new ImageBlock(Ref(1, "image/png")), content[1]);
        Assert.Equal("b", Assert.IsType<TextBlock>(content[2]).Text);
        Assert.Equal(new ImageBlock(Ref(2, "image/jpeg")), content[3]);
        Assert.Equal("c", Assert.IsType<TextBlock>(content[4]).Text);

        Assert.NotNull(mixed.Batch);
        var batch = mixed.Batch!;
        Assert.Equal(2, batch.Count);
        Assert.Equal(new byte[] { 1 }, batch[0].Data);
        Assert.Equal("image/png", batch[0].MediaType);
        Assert.Equal(new byte[] { 2 }, batch[1].Data);
        Assert.Equal("image/jpeg", batch[1].MediaType);
        Assert.Equal(1, mixed.SaveCalls);

        // 开头就是图片时，flushText 不得凭空造一个空 TextBlock。
        var leading = await new Rig().Run([Inline, new AcpTextPromptBlock("tail")]);
        Assert.Equal(2, leading.Count);
        Assert.IsType<ImageBlock>(leading[0]);
        Assert.Equal("tail", Assert.IsType<TextBlock>(leading[1]).Text);
    }
}
