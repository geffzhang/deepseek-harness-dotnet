namespace Dsh.Acp;

using System.Text.Encodings.Web;
using System.Text.Json;
using Dsh.Ai;

/// <summary>ACP 内容准入失败给协议处理器的分类（上游 <c>AcpContentFailureKind</c>）。</summary>
public enum AcpContentFailureKind
{
    /// <summary>调用方可纠正（<c>invalid params</c>）。</summary>
    Invalid,

    /// <summary>存储或目录故障（<c>internal error</c>）。</summary>
    Internal,
}

/// <summary>带稳定分类、且不含内联二进制的 ACP 内容准入失败。</summary>
public sealed class AcpContentException : Exception
{
    /// <summary>构造一条稳定的协议面失败。</summary>
    /// <param name="message">不含原始字节或宿主机路径的原因。</param>
    /// <param name="kind">请求失败分类。</param>
    public AcpContentException(string message, AcpContentFailureKind kind)
        : base(message)
    {
        Kind = kind;
    }

    /// <summary>构造一条带因果链的稳定协议面失败（上游 <c>ErrorOptions { cause }</c>）。</summary>
    /// <param name="message">不含原始字节或宿主机路径的原因。</param>
    /// <param name="kind">请求失败分类。</param>
    /// <param name="innerException">底层存储异常，留给诊断链。</param>
    public AcpContentException(
        string message,
        AcpContentFailureKind kind,
        Exception innerException)
        : base(message, innerException)
    {
        Kind = kind;
    }

    /// <summary>协议处理器据此选择 invalid params 还是 internal failure。</summary>
    public AcpContentFailureKind Kind { get; }
}

/// <summary>
/// 一条 ACP wire 内容块（上游 ACP <c>ContentBlock</c> 封闭联合）。
/// </summary>
/// <remarks>
/// 上游 prompt 输入（<c>admitAcpPrompt</c>）与 assistant 输出
/// （<c>assistantBlockToAcp</c>）用的是**同一个** <c>AcpContentBlock</c> 类型，
/// 所以 §436 的 <c>AcpAssistantContent.AssistantBlockToAcpAsync</c> 直接复用这个
/// 联合返回 <c>AcpTextPromptBlock</c>／<c>AcpImagePromptBlock</c>，不另造 DTO。
/// </remarks>
public abstract record AcpPromptBlock;

/// <summary>可见文本块。</summary>
/// <param name="Text">文本。</param>
public sealed record AcpTextPromptBlock(string Text) : AcpPromptBlock;

/// <summary>基线资源链接，重建进当前文本词汇。</summary>
/// <param name="Name">展示名。</param>
/// <param name="Uri">链接目标。</param>
public sealed record AcpResourceLinkPromptBlock(string Name, string Uri) : AcpPromptBlock;

/// <summary>内联图片块（尚未解码的 wire 值）。</summary>
/// <param name="Data">canonical base64。</param>
/// <param name="MimeType">wire 上的媒体类型。</param>
public sealed record AcpImagePromptBlock(string Data, string MimeType) : AcpPromptBlock;

/// <summary>上游明确拒绝的音频块。</summary>
/// <param name="Data">原始音频数据。</param>
/// <param name="MimeType">媒体类型。</param>
public sealed record AcpAudioPromptBlock(string Data, string MimeType) : AcpPromptBlock;

/// <summary>上游明确拒绝的内嵌资源块。</summary>
/// <param name="Uri">资源标识。</param>
/// <param name="Text">资源文本。</param>
public sealed record AcpEmbeddedResourcePromptBlock(string Uri, string Text) : AcpPromptBlock;

/// <summary>封闭联合之外的未知块（上游 <c>default</c> 兜底）。</summary>
/// <param name="Type">wire 上的判别值。</param>
public sealed record AcpUnknownPromptBlock(string Type) : AcpPromptBlock;

/// <summary>
/// 把一条 ACP prompt 准入成有序的 durable 核心内容
/// （上游 <c>packages/acp/acp/src/content.ts::admitAcpPrompt</c> 的
/// **零服务基线格**）。
/// </summary>
/// <remarks>
/// <para>
/// <b>本仓的两个入口。</b> 上游是单一 <c>admitAcpPrompt(ctx, route, prompt,
/// imageEnabled, signal)</c>。本仓把「没有 <c>ctx</c> 的零服务基线格」留在
/// <see cref="Admit"/>，把带附件服务／模型目录／取消信号的完整链放在
/// <see cref="AcpImageAdmission.AdmitAsync"/>；两者共用本文件的
/// <c>ValidateWire</c>（第一遍 wire 校验）与 <c>Rebuild</c>（第二遍按 wire 顺序重建），
/// 一条规则只写一遍。§434 只有基线格，§435 补上完整链后 <see cref="Admit"/>
/// 仍刻意保留：它没有服务可持久化图片，因此合法图片在这里继续 fail-loud，
/// 而不是假装成功。生产路径应走 <see cref="AcpImageAdmission.AdmitAsync"/>。
/// </para>
/// <para>
/// <b>⚠️ 判重与等价后果：</b> <c>decodeImage</c> 的 canonical base64
/// 与 §394 <c>SdkPromptContent.DecodeCanonicalBase64</c> 同语义
/// （<c>Convert.FromBase64String</c> ＋ <c>Convert.ToBase64String</c> 反查），
/// 按 §198 不重复报数；<c>imageMediaType</c> 的 mimeType 白名单是
/// ACP 侧独立观察点，与 <see cref="AcpContent.IsRasterMediaType"/> 共用同一份
/// 封闭集合。<c>resourceLinkText</c> 的 <c>JSON.stringify</c> 在本仓用无反射的
/// <c>JsonEncodedText.Encode(value, JavaScriptEncoder.UnsafeRelaxedJsonEscaping)</c>
/// ＋ 外层引号：默认编码器会把 <c>"</c> 写成 <c>\\u0022</c>，只有放宽 HTML 转义
/// 才与上游逐字一致（临时探针实测）。⚠️ <c>JsonSerializer.Serialize&lt;T&gt;(options)</c>
/// 带 <c>RequiresUnreferencedCode</c>／<c>RequiresDynamicCode</c>，在
/// <c>IsAotCompatible=true</c> 的本工程会直接打红 IL2026／IL3050，所以走
/// <c>JsonEncodedText</c> 这条无反射路径。输出直接用本仓真
/// <see cref="TextBlock"/>／<see cref="ImageBlock"/>，不另造 DTO。
/// </para>
/// <para>
/// <b>⚠️ §435 修正的形状差：</b> §434 的 empty-prompt 门写成
/// <c>content.OfType&lt;TextBlock&gt;().All(...)</c>，对「只含图片」的 content
/// 会因空序列返回 <c>true</c> 而误判为空 prompt。上游判的是
/// <c>content.some(block =&gt; block.type === 'image' || text.trim() &gt; 0)</c>，
/// 本仓改成 <see cref="HasMeaningfulContent"/>：任一 <see cref="ImageBlock"/>
/// 即为非空。基线格行为不变（它永远不产生图片块）。
/// </para>
/// </remarks>
public static class AcpPromptAdmission
{
    /// <summary>校验并按 wire 顺序重建一条零服务依赖的 ACP prompt。</summary>
    /// <param name="prompt">不可信的 wire 内容块。</param>
    /// <param name="imageEnabled">初始化时广告的图片能力。</param>
    /// <returns>有序的核心内容块。</returns>
    /// <exception cref="AcpContentException">任一 wire 块不合法，或重建后 prompt 为空。</exception>
    /// <exception cref="NotSupportedException">
    /// 合法内联图片通过了 wire 准入，但此入口没有服务可持久化图片；
    /// 完整链见 <see cref="AcpImageAdmission.AdmitAsync"/>。
    /// </exception>
    public static IReadOnlyList<ContentBlock> Admit(
        IReadOnlyList<AcpPromptBlock> prompt,
        bool imageEnabled)
    {
        var images = ValidateWire(prompt, imageEnabled);

        if (images.Count > 0)
        {
            // ⚠️ 此入口没有 ctx，无法持久化；完整链在 AcpImageAdmission.AdmitAsync。
            throw new NotSupportedException(
                "the zero-service admission entry cannot persist images; use AcpImageAdmission.AdmitAsync");
        }

        var content = Rebuild(prompt, []);
        if (!HasMeaningfulContent(content))
        {
            throw new AcpContentException("empty prompt", AcpContentFailureKind.Invalid);
        }

        return content;
    }

    /// <summary>
    /// 第一遍：所有块与图片都校验完，才开始任何有序写入
    /// （上游 <c>admitAcpPrompt</c> 的 <c>images.push(decodeImage(block))</c> 循环）。
    /// </summary>
    /// <param name="prompt">wire 块。</param>
    /// <param name="imageEnabled">是否广告过内联图片能力。</param>
    /// <returns>按 wire 顺序排列的已解码存图请求。</returns>
    internal static List<AcpSavedImage> ValidateWire(
        IReadOnlyList<AcpPromptBlock> prompt,
        bool imageEnabled)
    {
        var images = new List<AcpSavedImage>(prompt.Count);
        foreach (var block in prompt)
        {
            switch (block)
            {
                case AcpTextPromptBlock:
                case AcpResourceLinkPromptBlock:
                    break;

                case AcpImagePromptBlock image:
                    if (!imageEnabled)
                    {
                        throw new AcpContentException(
                            "inline image prompts were not advertised by this connection",
                            AcpContentFailureKind.Invalid);
                    }

                    images.Add(DecodeImage(image));
                    break;

                case AcpAudioPromptBlock:
                    throw new AcpContentException(
                        "audio prompt content is not supported",
                        AcpContentFailureKind.Invalid);

                case AcpEmbeddedResourcePromptBlock:
                    throw new AcpContentException(
                        "embedded resource prompt content is not supported",
                        AcpContentFailureKind.Invalid);

                default:
                    throw new AcpContentException(
                        "unsupported ACP prompt content",
                        AcpContentFailureKind.Invalid);
            }
        }

        return images;
    }

    /// <summary>
    /// 第二遍：文本与 resource_link 按 wire 顺序拼进同一个 TextBlock，
    /// 图片处先 flush 文本再按 <paramref name="refs"/> 的顺序插入 <see cref="ImageBlock"/>。
    /// </summary>
    /// <param name="prompt">wire 块（已通过第一遍校验）。</param>
    /// <param name="refs">持久化后按同样顺序返回的 durable 引用。</param>
    /// <returns>有序核心内容块。</returns>
    internal static IReadOnlyList<ContentBlock> Rebuild(
        IReadOnlyList<AcpPromptBlock> prompt,
        IReadOnlyList<ImageAttachmentRef> refs)
    {
        var content = new List<ContentBlock>();
        var pendingText = string.Empty;
        var imageIndex = 0;

        void FlushText()
        {
            if (pendingText.Length == 0) return;
            content.Add(new TextBlock(pendingText));
            pendingText = string.Empty;
        }

        foreach (var block in prompt)
        {
            switch (block)
            {
                case AcpTextPromptBlock text:
                    pendingText += text.Text;
                    break;

                case AcpResourceLinkPromptBlock link:
                    pendingText +=
                        "\n[resource_link name=" + Quote(link.Name)
                        + " uri=" + Quote(link.Uri) + "]\n";
                    break;

                case AcpImagePromptBlock:
                    FlushText();
                    content.Add(new ImageBlock(refs[imageIndex++]));
                    break;

                default:
                    // 第一遍已拒掉所有其它块。
                    break;
            }
        }

        FlushText();
        return content;
    }

    /// <summary>上游 <c>content.some(image || text.trim() &gt; 0)</c> 的等价物。</summary>
    internal static bool HasMeaningfulContent(IReadOnlyList<ContentBlock> content)
    {
        foreach (var block in content)
        {
            if (block is ImageBlock) return true;
            if (block is TextBlock text && text.Text.Trim().Length > 0) return true;
        }

        return false;
    }

    private static AcpSavedImage DecodeImage(AcpImagePromptBlock block)
    {
        if (!AcpContent.IsRasterMediaType(block.MimeType))
        {
            throw new AcpContentException(
                "image mimeType must be image/png, image/jpeg, image/webp, or image/gif",
                AcpContentFailureKind.Invalid);
        }

        byte[] data;
        try
        {
            data = Convert.FromBase64String(block.Data);
        }
        catch (FormatException)
        {
            throw new AcpContentException(
                "image data must be canonical base64",
                AcpContentFailureKind.Invalid);
        }

        if (!string.Equals(Convert.ToBase64String(data), block.Data, StringComparison.Ordinal))
        {
            throw new AcpContentException(
                "image data must be canonical base64",
                AcpContentFailureKind.Invalid);
        }

        return new AcpSavedImage(data, block.MimeType);
    }

    private static string Quote(string value) =>
        "\"" + JsonEncodedText.Encode(
            value, JavaScriptEncoder.UnsafeRelaxedJsonEscaping).ToString() + "\"";
}
