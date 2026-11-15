namespace Dsh.Acp.Tests;

using Dsh.Ai;

/// <summary>
/// ACP prompt 的 wire 准入与文本重建（上游
/// <c>packages/acp/acp/tests/content.spec.ts:88-108,188-206</c>；<c>Dsh.Acp</c> 第五格）。
/// </summary>
/// <remarks>
/// <para>
/// <b>选片与判重：</b> §433 尾主推荐量 <c>content.ts</c> 余下 6 条 <c>it</c>。
/// 只读探针逐格量完 <c>admitAcpPrompt</c>：第一遍 wire 块校验（校验失败时服务门
/// 还没走到）与 <c>images.length === 0</c> 的第二遍文本重建都<b>零服务依赖</b>，
/// 不必硬接 <c>ctx.get('attachments')</c> 真服务；图片持久化、
/// <c>AttachmentError</c> 分类、取消信号与 <c>assistantBlockToAcp</c> 的
/// <c>readImage</c> 属后续片。<c>decodeImage</c> 的 canonical base64 已由
/// §394 <c>SdkPromptContentTests</c> 判过（<c>N017</c>），按 §198 不重复报数；
/// <c>imageMediaType</c> 的 mimeType 白名单是 ACP 侧独立观察点（与 §433
/// <c>supportsAcpImagePrompts</c> 的 <c>.some</c> 不是同一格）。
/// </para>
/// <para>
/// <b>⚠️ 改钉等价后果、不新增号：</b> 合法内联图片通过 wire 准入后，本仓在此
/// fail-loud（图片持久化未移植），因此「四个白名单 mimeType 都通过」被改钉成
/// 「不抛 <c>AcpContentException</c>、而是落到后续片的
/// <c>NotSupportedException</c>」，白名单漏掉任一成员都会当场打红。
/// 上游 <c>JSON.stringify</c> 在本仓是 <c>JsonSerializer.Serialize</c> ＋
/// <c>JavaScriptEncoder.UnsafeRelaxedJsonEscaping</c>（临时探针实测默认编码器会把
/// <c>"</c> 写成 <c>\\u0022</c>，与上游不等价）。
/// </para>
/// <para>
/// <b>⚠️ 否定断言必配成功路径正对照：</b> 每条拒绝档都配一个纯文本或
/// 合法能力的成功路径；否则「整条准入被废掉」也全绿。
/// </para>
/// </remarks>
public sealed class AcpPromptAdmissionTests
{
    /// <summary>
    /// 一比一 <c>content.spec.ts:102-106</c>：audio 与内嵌 resource 一律在重建前拒绝。
    /// </summary>
    [Fact]
    public void RejectsUnsupportedWireBlocksBeforeAnyReconstruction()
    {
        (AcpPromptBlock Block, string Message)[] cases =
        [
            (new AcpAudioPromptBlock("AQ==", "audio/wav"), "audio prompt"),
            (new AcpEmbeddedResourcePromptBlock("file:///tmp/a", "a"), "embedded resource"),
        ];

        foreach (var (block, message) in cases)
        {
            var error = Assert.Throws<AcpContentException>(
                () => AcpPromptAdmission.Admit([block], imageEnabled: true));
            Assert.Contains(message, error.Message);
            Assert.Equal(AcpContentFailureKind.Invalid, error.Kind);

            // 正对照：同一入口换成合法 text 块真能重建。
            Assert.Equal("visible", Assert.IsType<TextBlock>(
                Assert.Single(AcpPromptAdmission.Admit([new AcpTextPromptBlock("visible")], true))).Text);
        }
    }

    /// <summary>
    /// 一比一 <c>content.spec.ts:113-114</c>：未广告能力时内联图片被拒；
    /// 已广告时不再因 capability 被拒（落到后续片的图片持久化 fail-loud）。
    /// </summary>
    [Fact]
    public void RequiresAdvertisedCapabilityBeforeAnyInlineImage()
    {
        var inline = new AcpImagePromptBlock("AQ==", "image/png");

        var denied = Assert.Throws<AcpContentException>(
            () => AcpPromptAdmission.Admit([inline], imageEnabled: false));
        Assert.Contains("not advertised", denied.Message);
        Assert.Equal(AcpContentFailureKind.Invalid, denied.Kind);

        // 正对照一：能力已广告时，图片不再被准入层拒绝。
        Assert.Throws<NotSupportedException>(
            () => AcpPromptAdmission.Admit([inline], imageEnabled: true));

        // 正对照二：纯文本 prompt 与 imageEnabled 无关，始终能重建。
        Assert.Equal("visible", Assert.IsType<TextBlock>(
            Assert.Single(AcpPromptAdmission.Admit([new AcpTextPromptBlock("visible")], false))).Text);
    }

    /// <summary>
    /// 上游 <c>content.ts::IMAGE_MEDIA_TYPES</c> 的四个光栅字面量逐档通过白名单，
    /// <c>image/tiff</c>（<c>content.spec.ts:93</c>）与 <c>image/svg+xml</c> 被拒。
    /// </summary>
    [Fact]
    public void OnlyTheFourRasterMimeTypesPassTheWhitelist()
    {
        foreach (var mediaType in new[] { "image/png", "image/jpeg", "image/webp", "image/gif" })
        {
            var block = new AcpImagePromptBlock("AQ==", mediaType);
            // 白名单通过 ≠ 已可持久化：落到后续片的 fail-loud，而不是 AcpContentException。
            Assert.Throws<NotSupportedException>(
                () => AcpPromptAdmission.Admit([block], imageEnabled: true));
        }

        foreach (var mediaType in new[] { "image/tiff", "image/svg+xml" })
        {
            var block = new AcpImagePromptBlock("AQ==", mediaType);
            var error = Assert.Throws<AcpContentException>(
                () => AcpPromptAdmission.Admit([block], imageEnabled: true));
            Assert.Contains("mimeType", error.Message);
            Assert.Equal(AcpContentFailureKind.Invalid, error.Kind);

            // 正对照：同一入口换成合法文本真能重建。
            Assert.Equal("visible", Assert.IsType<TextBlock>(
                Assert.Single(AcpPromptAdmission.Admit([new AcpTextPromptBlock("visible")], true))).Text);
        }
    }

    /// <summary>
    /// 一比一 <c>content.spec.ts:195-202</c>：text 与 resource_link 按 wire 顺序
    /// 拼进同一个 TextBlock，且 <c>JSON.stringify</c> 的引号转义逐字一致。
    /// </summary>
    [Fact]
    public void RebuildsBaselineTextAndResourceLinksInWireOrder()
    {
        var content = AcpPromptAdmission.Admit(
            [
                new AcpTextPromptBlock("before"),
                new AcpResourceLinkPromptBlock("Guide", "https://example.test/guide"),
                new AcpTextPromptBlock("after"),
            ],
            imageEnabled: true);

        var text = Assert.IsType<TextBlock>(Assert.Single(content));
        Assert.Equal(
            "before\n[resource_link name=\"Guide\" uri=\"https://example.test/guide\"]\nafter",
            text.Text);

        // 上游 JSON.stringify 对引号输出 `\"`，不是默认 JsonSerializer 的 `\u0022`。
        var quoted = AcpPromptAdmission.Admit(
            [new AcpResourceLinkPromptBlock("a\"b", "https://example.test/x")],
            imageEnabled: true);
        Assert.Equal(
            "\n[resource_link name=\"a\\\"b\" uri=\"https://example.test/x\"]\n",
            Assert.IsType<TextBlock>(Assert.Single(quoted)).Text);

        // 位置也是判据：两个 resource_link 按 wire 顺序连在一起，空 text 不产生空块。
        var ordered = AcpPromptAdmission.Admit(
            [
                new AcpTextPromptBlock(""),
                new AcpResourceLinkPromptBlock("one", "https://example.test/1"),
                new AcpResourceLinkPromptBlock("two", "https://example.test/2"),
            ],
            imageEnabled: true);
        Assert.Equal(
            "\n[resource_link name=\"one\" uri=\"https://example.test/1\"]\n"
            + "\n[resource_link name=\"two\" uri=\"https://example.test/2\"]\n",
            Assert.IsType<TextBlock>(Assert.Single(ordered)).Text);
    }

    /// <summary>
    /// 一比一 <c>content.spec.ts:203-205</c>：重建后只有空白文本即为空 prompt。
    /// </summary>
    [Fact]
    public void RejectsWhitespaceOnlyPromptsAfterReconstruction()
    {
        foreach (var blank in new[] { " \n ", "" })
        {
            var error = Assert.Throws<AcpContentException>(
                () => AcpPromptAdmission.Admit([new AcpTextPromptBlock(blank)], imageEnabled: true));
            Assert.Contains("empty prompt", error.Message);
            Assert.Equal(AcpContentFailureKind.Invalid, error.Kind);
        }

        // 正对照：非空文本真能重建，且只产生一个 TextBlock。
        var content = AcpPromptAdmission.Admit([new AcpTextPromptBlock("visible")], true);
        Assert.Equal("visible", Assert.IsType<TextBlock>(Assert.Single(content)).Text);
    }
}
