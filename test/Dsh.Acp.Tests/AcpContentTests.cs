namespace Dsh.Acp.Tests;

using Dsh.Ai;

/// <summary>
/// ACP <c>initialize</c> 的图片能力广告（上游
/// <c>packages/acp/acp/tests/content.spec.ts:66-86</c>；<c>Dsh.Acp</c> 第四格）。
/// </summary>
/// <remarks>
/// <para>
/// <b>选片与判重：</b> §432 尾主推荐量 <c>content.ts</c> 的
/// <c>decodeImage</c>／<c>supportsAcpImagePrompts</c>。只读探针逐格量完
/// <c>content.spec.ts</c> 7 条 <c>it</c>：<c>decodeImage</c> 的 canonical base64
/// <b>已由 §394 <c>SdkPromptContentTests.NonCanonicalBase64IsRejectedBeforeAnyStoreCall</c>
/// 判过</b>（<c>N017</c>），mimeType 白名单属上游 <c>AttachmentStore.validateImageBatch</c>、
/// 不在 SDK 准入层 ⇒ 按 §198 不重复报数。其余 6 条 <c>it</c> 要
/// <c>AttachmentError</c> 分类、取消信号、<c>saveImages</c>／<c>readImage</c>
/// 与 <c>resource_link</c> 重建 ⇒ 属独立大片。本片只收第 1 条 <c>it</c> 的
/// <b>9 档 capability 门</b>：它只依赖两个假服务与 provider/model 字符串，
/// 不需要任何真实附件服务或运输。
/// </para>
/// <para>
/// <b>⚠️ 属性组合 ≠ 固定单点：</b> 上游一条 <c>it</c> 里 9 档（服务缺席两档、
/// 路由缺席两档、白名单、模态三态、目录失败、成功档）逐档跑完并对比；
/// 只判成功档或第一档会全绿却漏掉整张门表。本片按观察点拆成 4 条，
/// 每条拒绝都配同一个夹具下的成功路径正对照。
/// </para>
/// <para>
/// <b>⚠️ 形状差（写明等价物、改钉等价后果、不新增号）：</b>
/// 上游 <c>ctx.get('attachments')</c>／<c>ctx.get('llm')</c> 用
/// <c>undefined</c> 表达缺席 → 本仓 <c>AcpImagePromptFacts</c> 的显式布尔位
/// （缺席时给占位值，后果是返回 false 而不是空引用崩溃）；上游异步
/// <c>resolveModelInfo</c> → 本仓同步委托，只钉「查询是否发生、参数是否精确、
/// 结果模态是否含 image」；上游 <c>IMAGE_MEDIA_TYPES</c> 四个 wire 字面量 →
/// 本仓封闭集合；上游 <c>info.inputModalities?.includes('image') === true</c> →
/// 本仓真类型 <c>LlmModelInfo.InputModalities</c> 的三态与
/// <c>ModelModalities.Contains</c>，不另造 DTO。
/// </para>
/// </remarks>
public sealed class AcpContentTests
{
    /// <summary>
    /// 一比一 <c>content.spec.ts:77-78</c>：附件存储或 LLM 服务缺席一律不广告。
    /// </summary>
    [Fact]
    public void AbsentStoreOrLlmNeverAdvertisesImageInput()
    {
        Assert.False(AcpContent.SupportsAcpImagePrompts(null, "p", "m"));
        Assert.False(AcpContent.SupportsAcpImagePrompts(Capable(storeMounted: false), "p", "m"));
        Assert.False(AcpContent.SupportsAcpImagePrompts(Capable(llmMounted: false), "p", "m"));

        // 正对照：两个服务都在场就真的广告。
        Assert.True(AcpContent.SupportsAcpImagePrompts(Capable(), "p", "m"));
    }

    /// <summary>
    /// 一比一 <c>content.spec.ts:79-80</c>：provider／model 任一缺席都不广告。
    /// </summary>
    [Fact]
    public void MissingProviderOrModelNeverAdvertises()
    {
        Assert.False(AcpContent.SupportsAcpImagePrompts(Capable(), null, "m"));
        Assert.False(AcpContent.SupportsAcpImagePrompts(Capable(), "p", null));
        Assert.False(AcpContent.SupportsAcpImagePrompts(Capable(), null, null));

        // 正对照：路由齐备就真的广告。
        Assert.True(AcpContent.SupportsAcpImagePrompts(Capable(), "p", "m"));
    }

    /// <summary>
    /// 一比一 <c>content.spec.ts:81-84</c>：媒体白名单与模型模态都必须明确；
    /// 目录查询失败也只当作「不能广告」。每档各配独立正对照。
    /// </summary>
    [Fact]
    public void MediaWhitelistAndModelModalitiesAreBothRequired()
    {
        (string Label, AcpImagePromptFacts Facts)[] cases =
        [
            ("empty media list", Capable(mediaTypes: [])),
            ("tiff only", Capable(mediaTypes: ["image/tiff"])),
            ("unknown modalities", Capable(resolve: (_, _) => UnknownModel())),
            ("text only", Capable(resolve: (_, _) => Model(ModelModality.Text))),
            ("explicitly empty modalities", Capable(resolve: (_, _) => Model())),
            ("catalog down", Capable(resolve: (_, _) => throw new InvalidOperationException("catalog down"))),
        ];

        foreach (var (label, facts) in cases)
        {
            Assert.False(AcpContent.SupportsAcpImagePrompts(facts, "p", "m"), label);
            // 正对照：同一夹具换成齐备事实仍能广告（整条能力判定没被废掉）。
            Assert.True(AcpContent.SupportsAcpImagePrompts(Capable(), "p", "m"));
        }
    }

    /// <summary>
    /// 上游 <c>content.ts::IMAGE_MEDIA_TYPES</c> 的四个光栅字面量逐档成立
    /// （<c>content.spec.ts:70,85</c> 只测了 <c>image/png</c> 与空数组），
    /// 并钉住 <c>resolveModelInfo(provider, model)</c> 的参数逐字与
    /// <c>some(...)</c> 的「混合列表有一个白名单成员即可」语义。
    /// </summary>
    [Fact]
    public void AllFourRasterMediaTypesAreRecognizedAndTheExactRouteIsResolved()
    {
        var calls = new List<(string? Provider, string? Model)>();
        Func<string?, string?, LlmModelInfo?> resolve = (provider, model) =>
        {
            calls.Add((provider, model));
            return Model(ModelModality.Text, ModelModality.Image);
        };

        foreach (var mediaType in new[] { "image/png", "image/jpeg", "image/webp", "image/gif" })
        {
            Assert.True(AcpContent.SupportsAcpImagePrompts(
                Capable(mediaTypes: [mediaType], resolve: resolve), "p", "m"));
        }

        Assert.Equal(4, calls.Count);
        Assert.All(calls, call =>
        {
            Assert.Equal("p", call.Provider);
            Assert.Equal("m", call.Model);
        });

        // 上游 `.some(...)`：非白名单项不否决整张声明。
        Assert.True(AcpContent.SupportsAcpImagePrompts(
            Capable(mediaTypes: ["image/tiff", "image/png"], resolve: resolve), "p", "m"));
        Assert.Equal(5, calls.Count);
    }

    /// <summary>上游 <c>admissionFixture()</c> 的本仓等价物：两个服务齐备、声明图片模态。</summary>
    private static AcpImagePromptFacts Capable(
        bool storeMounted = true,
        bool llmMounted = true,
        IReadOnlyList<string>? mediaTypes = null,
        Func<string?, string?, LlmModelInfo?>? resolve = null) =>
        new(
            storeMounted,
            mediaTypes ?? ["image/png"],
            llmMounted,
            resolve ?? ((_, _) => Model(ModelModality.Text, ModelModality.Image)));

    private static LlmModelInfo Model(params ModelModality[] modalities) =>
        new()
        {
            Provider = "mock",
            Id = "vision",
            Name = "vision",
            InputModalities = modalities,
        };

    /// <summary>上游 <c>unknownLlm</c> 的 <c>{}</c>：根本没有声明模态。</summary>
    private static LlmModelInfo UnknownModel() =>
        new()
        {
            Provider = "mock",
            Id = "vision",
            Name = "vision",
            InputModalities = null,
        };
}
