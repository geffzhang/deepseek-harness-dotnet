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

    /// <summary>协议处理器据此选择 invalid params 还是 internal failure。</summary>
    public AcpContentFailureKind Kind { get; }
}

/// <summary>一条 ACP prompt 的 wire 内容块（上游 ACP <c>ContentBlock</c> 封闭联合）。</summary>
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
/// **wire 准入与文本重建**一格）。
/// </summary>
/// <remarks>
/// <para>
/// <b>本片边界。</b> 上游 <c>admitAcpPrompt</c> 在 <c>images.length &gt; 0</c> 时还要
/// <c>ctx.get('attachments')</c>、<c>assertImageRoute</c>、<c>saveImages</c>、
/// 取消信号与 <c>AttachmentError</c> 分类；那一支连同
/// <c>assistantBlockToAcp</c> 的 <c>readImage</c> 属后续片。本片只收
/// 「第一遍 wire 块校验（校验失败时服务门还没走到）」与
/// 「<c>images.length === 0</c> 的第二遍文本重建」——这两段**零服务依赖**，
/// 判据因此不必硬接真附件服务。合法图片通过校验后本仓在此 fail-loud，
/// 如实写明余账，不冒充「图片已可持久化」。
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
/// <see cref="TextBlock"/>，不另造 DTO。
/// </para>
/// </remarks>
public static class AcpPromptAdmission
{

    /// <summary>校验并按 wire 顺序重建一条 ACP prompt。</summary>
    /// <param name="prompt">不可信的 wire 内容块。</param>
    /// <param name="imageEnabled">初始化时广告的图片能力。</param>
    /// <returns>有序的核心内容块。</returns>
    /// <exception cref="AcpContentException">任一 wire 块不合法，或重建后 prompt 为空。</exception>
    /// <exception cref="NotSupportedException">
    /// 合法内联图片通过了 wire 准入，但图片持久化尚未移植（后续片）。
    /// </exception>
    public static IReadOnlyList<ContentBlock> Admit(
        IReadOnlyList<AcpPromptBlock> prompt,
        bool imageEnabled)
    {
        ArgumentNullException.ThrowIfNull(prompt);

        // 第一遍：所有块与图片都校验完，才开始任何有序写入。
        var images = new List<byte[]>(prompt.Count);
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

        if (images.Count > 0)
        {
            // ⚠️ 上游在这里走附件服务；那一支属后续片，此处不假装成功。
            throw new NotSupportedException(
                "ACP inline image persistence is not ported yet (§435)");
        }

        // 第二遍：文本与 resource_link 按 wire 顺序拼进同一个 TextBlock。
        var content = new List<ContentBlock>();
        var pendingText = string.Empty;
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

                default:
                    // 第一遍已拒掉所有其它块。
                    break;
            }
        }

        if (pendingText.Length > 0)
        {
            content.Add(new TextBlock(pendingText));
        }

        if (content.Count == 0
            || content.OfType<TextBlock>().All(text => text.Text.Trim().Length == 0))
        {
            throw new AcpContentException("empty prompt", AcpContentFailureKind.Invalid);
        }

        return content;
    }

    private static byte[] DecodeImage(AcpImagePromptBlock block)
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

        return data;
    }

    private static string Quote(string value) =>
        "\"" + JsonEncodedText.Encode(
            value, JavaScriptEncoder.UnsafeRelaxedJsonEscaping).ToString() + "\"";
}
