namespace Dsh.Acp;

using Dsh.Ai;

/// <summary>
/// 一次「能不能如实广告内联图片输入」的部署事实
/// （上游 <c>content.ts::supportsAcpImagePrompts</c> 的 <c>ctx.get('attachments')</c>
/// 与 <c>ctx.get('llm')</c> 的等价物）。
/// </summary>
/// <param name="StoreMounted">附件存储服务是否在场；缺席时一律不广告。</param>
/// <param name="StoreMediaTypes">存储声明支持的媒体类型（wire 字面量）。</param>
/// <param name="LlmMounted">LLM 服务是否在场；缺席时一律不广告。</param>
/// <param name="ResolveModelInfo">精确路由的模型目录查询入口。</param>
/// <remarks>
/// <para>
/// 上游用 <c>ctx.get(name)</c> 返回 <c>undefined</c> 表达「服务缺席」。本仓把两个
/// 「有没有」写成显式布尔位，媒体类型与查询委托始终非空（缺席时给占位值），
/// 于是「服务缺席」这一格的后果是 <b>返回 false</b> 而不是空引用崩溃 ——
/// 按 §198 改钉等价后果，判据能逐档断言而不靠异常。
/// </para>
/// <para>
/// ⚠️ 上游 <c>llm.resolveModelInfo(provider, model)</c> 是异步的；本片只判
/// 「查询是否发生、参数是否精确、结果模态是否含 image」，把查询收成同步委托。
/// 上游 <c>async</c> 只由这个查询引入，本片如实写明形状差、不冒充等价。
/// </para>
/// </remarks>
public sealed record AcpImagePromptFacts(
    bool StoreMounted,
    IReadOnlyList<string> StoreMediaTypes,
    bool LlmMounted,
    Func<string?, string?, LlmModelInfo?> ResolveModelInfo);

/// <summary>
/// ACP 富内容的 wire 准入辅助（上游 <c>packages/acp/acp/src/content.ts</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>本片只收 capability 广告这一格。</b> <c>content.spec.ts</c> 其余 6 条 <c>it</c>
/// 需要 <c>AttachmentError</c> 分类、取消信号、<c>saveImages</c>／<c>readImage</c>
/// 与 <c>resource_link</c> 重建，属后续片；<c>decodeImage</c> 的 canonical base64
/// 已由 <c>Dsh.Sdk.Tests/SdkPromptContentTests</c> 判过（§394／<c>N017</c>），
/// 按 §198 不重复报数，mimeType 白名单属上游 <c>AttachmentStore.validateImageBatch</c>、
/// 不在 SDK 准入层。
/// </para>
/// <para>
/// 上游 <c>IMAGE_MEDIA_TYPES</c> 是四个 wire 字面量；本仓用
/// <see cref="RasterMediaTypes"/> 的封闭集合逐字表达，不把字符串散布到多处。
/// 上游 <c>info.inputModalities?.includes('image') === true</c> 的三态
/// （未知／明确不含／明确含）由本仓真类型 <see cref="LlmModelInfo.InputModalities"/>
/// 与 <see cref="ModelModalities.Contains"/> 表达，不另造 DTO。
/// </para>
/// </remarks>
public static class AcpContent
{
    private static readonly HashSet<string> RasterMediaTypes = new(StringComparer.Ordinal)
    {
        "image/png",
        "image/jpeg",
        "image/webp",
        "image/gif",
    };

    /// <summary>
    /// 只有在附件存储、LLM 服务、精确路由、媒体白名单与图片模态全部明确时，
    /// 才允许在 <c>initialize</c> 如实广告内联图片提示。
    /// </summary>
    /// <param name="facts">部署事实；<see langword="null"/> 表示两个服务都不在场。</param>
    /// <param name="provider">新建会话配置的 provider 路由；缺席时不广告。</param>
    /// <param name="model">新建会话配置的精确模型 id；缺席时不广告。</param>
    /// <returns>是否可以在初始化时广告图片输入能力。</returns>
    public static bool SupportsAcpImagePrompts(
        AcpImagePromptFacts? facts,
        string? provider,
        string? model)
    {
        if (facts is null
            || !facts.StoreMounted
            || !facts.LlmMounted
            || provider is null
            || model is null)
        {
            return false;
        }

        if (!facts.StoreMediaTypes.Any(RasterMediaTypes.Contains))
        {
            return false;
        }

        try
        {
            var info = facts.ResolveModelInfo(provider, model);
            return info is not null
                && ModelModalities.Contains(info.InputModalities, ModelModality.Image);
        }
        catch (Exception)
        {
            // 上游 `catch { return false }`：目录查询失败一律当作「不能广告」。
            return false;
        }
    }

    /// <summary>
    /// ACP 光栅媒体白名单判定（<c>content.ts::imageMediaType</c> 的等价物）。
    /// </summary>
    /// <param name="wire">wire 上的 <c>mimeType</c> 字符串。</param>
    /// <returns>是否属于四个受支持的光栅格式。</returns>
    /// <remarks>
    /// 与 <see cref="SupportsAcpImagePrompts"/> 共用同一份封闭集合，
    /// 免得「广告能力」与「准入校验」两处各写一遍白名单。
    /// </remarks>
    internal static bool IsRasterMediaType(string wire) => RasterMediaTypes.Contains(wire);
}
