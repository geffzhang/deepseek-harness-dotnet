namespace Dsh.Acp;

using Dsh.Ai;

/// <summary>
/// 一次已通过引用与摘要校验的图片读取结果
/// （上游 <c>StoredImageAttachment { ref, data }</c>）。
/// </summary>
/// <param name="Ref">**读回**的规范化附件引用；wire 上的 <c>mimeType</c> 取自它。</param>
/// <param name="Data">已验证的规范化字节。</param>
public sealed record AcpStoredImage(ImageAttachmentRef Ref, byte[] Data);

/// <summary>
/// 投递助手图片所需的附件服务（上游 <c>ctx.get('attachments').readImage</c>）。
/// </summary>
/// <param name="StoreMounted">附件存储是否在场；缺席时直接报 internal。</param>
/// <param name="ReadImage">按 durable 引用读回已验证字节。</param>
/// <remarks>
/// <para>
/// 与 <see cref="AcpAdmissionServices"/> 同款形状差：上游用 <c>undefined</c>
/// 表达服务缺席，本仓用显式布尔位、委托始终非空（缺席时夹具给「被调用即记一笔」的
/// 委托）。于是放开服务门的变异会得到「委托真的被调用」而不是空引用崩溃，
/// 判据能逐档断言、不靠异常（§198 改钉等价后果）。
/// </para>
/// <para>
/// 上游 <c>readImage(ref, signal?)</c> 的 <c>signal</c> 是可选的，而
/// <c>assistantBlockToAcp</c> 调用时<b>不传</b>它；本仓委托同样不带取消参数，
/// 如实对齐这一格，不凭空加一个没人用的 <see cref="CancellationToken"/>。
/// 本仓不硬接真附件服务（<c>C068</c> 仍是 <c>gap</c>，无生产消费者）。
/// </para>
/// </remarks>
public sealed record AcpDeliveryServices(
    bool StoreMounted,
    Func<ImageAttachmentRef, ValueTask<AcpStoredImage>> ReadImage);

/// <summary>
/// <c>content.ts::assistantBlockToAcp</c>：把一条已提交的 core 助手块投影成 ACP wire 内容
/// （上游 <c>packages/acp/acp/src/content.ts:206-237</c>）。
/// </summary>
/// <remarks>
/// <para>
/// 顺序与上游逐行对齐：只有非空 <c>text</c> 直接返回 wire text；
/// 非 <c>image</c> 块（reasoning／file／tool-call 等）一律 <c>undefined</c>；
/// <c>image</c> 才去 <c>ctx.get('attachments')</c>，缺席报 internal；
/// <c>readImage</c> 失败报 internal 且带因果链；成功档把**读回的**字节编码成
/// canonical base64、把**读回的** <c>ref.mediaType</c> 写进 <c>mimeType</c>。
/// </para>
/// <para>
/// <b>⚠️ 判重与不重复报数：</b> §432 <c>AcpUpdates.AssistantUpdates</c> 内联了
/// 「非空 text → message chunk、非空 reasoning → thought chunk」的过滤，那是
/// <c>AcpSessionUpdate</c> 输出面；本片是 wire <c>ContentBlock</c> 输出面，
/// 且 <b>reasoning 方向相反</b>（这里一律 undefined）⇒ 按 §198 是独立观察点，
/// 但同一条过滤规则不虚增报数。canonical base64 的**解码**已由 §394 判过
/// （<c>N017</c>），本片是**编码**方向、不重复报数。
/// </para>
/// <para>
/// <b>⚠️ 形状差按 §198 改钉等价后果、不新增号：</b> 上游 <c>ErrorOptions { cause }</c>
/// 在本仓是 <see cref="Exception.InnerException"/>；<c>Uint8Array</c> 是
/// <see cref="byte"/> 数组；<c>Buffer.from(data).toString('base64')</c> 是
/// <c>Convert.ToBase64String</c>；<c>stored.ref.mediaType</c> 的字面量由
/// <see cref="ImageMediaTypes.ToWire"/> 给出。返回值复用 §434 的
/// <see cref="AcpPromptBlock"/> 封闭联合——上游 prompt 输入与 assistant 输出
/// 本就是同一个 <c>AcpContentBlock</c> 类型，不另造 DTO。
/// </para>
/// </remarks>
public static class AcpAssistantContent
{
    /// <summary>把一条已提交的 core 助手块投影成 ACP wire 内容块。</summary>
    /// <param name="block">已提交的 core 内容块。</param>
    /// <param name="services">附件读取服务；<see langword="null"/> 表示服务不在场。</param>
    /// <returns>wire text／image 块；不可投递的块返回 <see langword="null"/>。</returns>
    /// <exception cref="AcpContentException">
    /// 附件存储缺席，或读回失败/字节损坏；两者都是 <c>internal</c>。
    /// </exception>
    public static async ValueTask<AcpPromptBlock?> AssistantBlockToAcpAsync(
        ContentBlock block,
        AcpDeliveryServices? services)
    {
        ArgumentNullException.ThrowIfNull(block);

        if (block is TextBlock text)
        {
            return text.Text.Length == 0 ? null : new AcpTextPromptBlock(text.Text);
        }

        if (block is not ImageBlock image)
        {
            return null;
        }

        if (services is null || !services.StoreMounted)
        {
            throw new AcpContentException(
                "cannot deliver assistant image: no attachment store is mounted",
                AcpContentFailureKind.Internal);
        }

        AcpStoredImage stored;
        try
        {
            stored = await services.ReadImage(image.Attachment);
        }
        catch (Exception error)
        {
            throw new AcpContentException(
                "cannot deliver assistant image: the attachment is unavailable or corrupt",
                AcpContentFailureKind.Internal,
                error);
        }

        return new AcpImagePromptBlock(
            Convert.ToBase64String(stored.Data),
            stored.Ref.MediaType.ToWire());
    }
}
