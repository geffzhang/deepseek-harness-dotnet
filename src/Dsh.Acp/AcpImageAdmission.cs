namespace Dsh.Acp;

using Dsh.Ai;

/// <summary>一条精确 provider/model 路由（上游 <c>ModelSelection</c>）。</summary>
/// <param name="Provider">provider 路由键。</param>
/// <param name="Model">精确模型 id。</param>
public sealed record AcpAdmissionRoute(string Provider, string Model);

/// <summary>一次已解码、待持久化的存图请求（上游 <c>SaveImageAttachment</c>）。</summary>
/// <param name="Data">canonical base64 解出的原始字节。</param>
/// <param name="MediaType">wire 上的 <c>mimeType</c> 字面量。</param>
public sealed record AcpSavedImage(byte[] Data, string MediaType);

/// <summary>
/// 附件失败的结构化判别接缝（上游 <c>isImageAdmissionError</c> 的
/// <c>'code' in error</c>：<b>按 code 路由，不按原型链</b>）。
/// </summary>
/// <remarks>
/// 上游注释点名：跨重复安装的包边界时，两个 <c>AttachmentError</c> 类不共享原型，
/// 所以判定必须是结构化的。C# 里把这个后果写成一个接口：任何携带稳定 code 的
/// 异常都可以被识别，不必继承同一个具体类。
/// </remarks>
public interface IAcpCodedAttachmentError
{
    /// <summary>稳定的机器路由码。</summary>
    string Code { get; }
}

/// <summary>上游 <c>AttachmentError</c> 的等价物。</summary>
/// <param name="message">不含原始字节或宿主机路径的原因。</param>
/// <param name="code">上游 <c>AttachmentErrorCode</c> 字面量。</param>
public sealed class AcpAttachmentException(string message, string code)
    : Exception(message), IAcpCodedAttachmentError
{
    /// <inheritdoc />
    public string Code { get; } = code;
}

/// <summary>把「调用方可纠正的图片策略失败」与「耐久写故障」分开的封闭集合。</summary>
public static class AcpAttachmentCodes
{
    private static readonly HashSet<string> ImageAdmissionCodes = new(StringComparer.Ordinal)
    {
        "TOO_MANY_IMAGES",
        "IMAGES_TOO_LARGE",
        "UNSUPPORTED_IMAGE_TYPE",
        "INVALID_IMAGE_BASE64",
        "INVALID_IMAGE",
        "IMAGE_TYPE_MISMATCH",
        "IMAGE_TOO_LARGE",
        "IMAGE_TOO_MANY_PIXELS",
        "IMAGE_DIMENSION_TOO_LARGE",
    };

    /// <summary>
    /// 上游 <c>isImageAdmissionError</c>：只认九个 image-admission code，
    /// <c>ATTACHMENT_WRITE_FAILED</c>／<c>ATTACHMENT_CORRUPT</c>／普通异常都不算。
    /// </summary>
    /// <param name="error">写图片时抛出的异常。</param>
    /// <returns>调用方是否可以通过修改图片内容或批次来纠正。</returns>
    public static bool IsImageAdmissionError(Exception error) =>
        (error is IAcpCodedAttachmentError { Code: string code }
            && ImageAdmissionCodes.Contains(code))
        || (error is IAttachmentCodedError { Code: string attachmentCode }
            && ImageAdmissionCodes.Contains(attachmentCode));
}

/// <summary>
/// 图片持久化所需的两个服务（上游 <c>ctx.get('attachments')</c>／<c>ctx.get('llm')</c>）。
/// </summary>
/// <param name="StoreMounted">附件存储是否在场；缺席时整批拒绝。</param>
/// <param name="SaveImages">按入参顺序提交图片并返回同序 durable 引用。</param>
/// <param name="LlmMounted">模型目录服务是否在场；缺席时路由无法解析。</param>
/// <param name="ResolveModelInfo">精确路由的目录查询。</param>
/// <remarks>
/// <para>
/// 与 <see cref="AcpImagePromptFacts"/> 同款形状差：上游用 <c>undefined</c> 表达
/// 服务缺席，本仓用显式布尔位，两个委托始终非空（缺席时夹具给「被调用即抛」的
/// 哨兵）。于是放开服务门的变异会得到<b>错误的成功或错误的异常</b>，
/// 而不是空引用崩溃 —— 按 §198 改钉等价后果，判据能逐档断言。
/// </para>
/// <para>
/// 上游 <c>resolveModelInfo(provider, model, signal)</c> 是异步的，本仓用
/// <see cref="ValueTask{TResult}"/> 委托并把 <see cref="CancellationToken"/>
/// 显式传进去，只钉「查询是否发生、参数是否精确、结果与取消如何分类」。
/// 本仓不硬接真附件服务（<c>C068</c> 仍是 <c>gap</c>，没有生产消费者）。
/// </para>
/// </remarks>
public sealed record AcpAdmissionServices(
    bool StoreMounted,
    Func<IReadOnlyList<AcpSavedImage>, CancellationToken, ValueTask<IReadOnlyList<ImageAttachmentRef>>> SaveImages,
    bool LlmMounted,
    Func<string, string, CancellationToken, ValueTask<LlmModelInfo?>> ResolveModelInfo);

/// <summary>
/// <c>content.ts::admitAcpPrompt</c> 的**图片持久化全链**
/// （上游 <c>packages/acp/acp/src/content.ts:123-204</c>）。
/// </summary>
/// <remarks>
/// <para>
/// 顺序与上游逐行对齐：第一遍 wire 校验 → 服务门 → <c>assertImageRoute</c> →
/// 写前 <c>signal.throwIfAborted()</c> → <c>saveImages</c> 异常分类 →
/// 写后 <c>signal.throwIfAborted()</c> → 第二遍按 wire 顺序重建 → empty prompt 门。
/// 第一遍与第二遍复用 <see cref="AcpPromptAdmission.ValidateWire"/> 与
/// <see cref="AcpPromptAdmission.Rebuild"/>，不另写一遍规则。
/// </para>
/// <para>
/// <b>⚠️ 取消信号的形状差：</b> 上游 <c>AbortController.abort(reason)</c> 会让
/// <c>throwIfAborted()</c> 抛出调用方给的那个 <c>Error</c> 对象；C# 的
/// <c>CancellationToken</c> 没有等价的「自定义 reason」，只能抛
/// <see cref="OperationCanceledException"/>。判据因此改钉等价后果：
/// 「取消发生在写前 ⇒ store 零调用」「取消发生在写后 ⇒ store 恰好一次、
/// 且内容没有重建」。逐字 reason 不冒充等价，形状差如实记在 <c>N008</c>。
/// </para>
/// <para>
/// <b>⚠️ 本片边界：</b> <c>assistantBlockToAcp</c> 的 <c>readImage</c> 投影
/// （<c>content.spec.ts:208-231</c>）是独立一格，属后续片；本文件不碰它。
/// </para>
/// </remarks>
public static class AcpImageAdmission
{
    /// <summary>校验、持久化并按 wire 顺序重建一条 ACP prompt。</summary>
    /// <param name="prompt">不可信的 wire 内容块。</param>
    /// <param name="imageEnabled">初始化时广告的图片能力。</param>
    /// <param name="route">钉在这条 prompt 上的精确路由；<see langword="null"/> 表示无法解析。</param>
    /// <param name="services">附件与模型目录服务；<see langword="null"/> 表示两个服务都不在场。</param>
    /// <param name="cancellationToken">准入取消信号。</param>
    /// <returns>带同序 durable 图片引用的有序核心内容块。</returns>
    /// <exception cref="AcpContentException">
    /// wire 块不合法、服务／路由缺席、图片策略失败、耐久写故障或重建后 prompt 为空。
    /// </exception>
    /// <exception cref="OperationCanceledException">取消信号在写入任一侧被观察到。</exception>
    public static async ValueTask<IReadOnlyList<ContentBlock>> AdmitAsync(
        IReadOnlyList<AcpPromptBlock> prompt,
        bool imageEnabled,
        AcpAdmissionRoute? route,
        AcpAdmissionServices? services,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(prompt);

        // 第一遍：所有块与图片都校验完，才开始任何有序写入。
        var images = AcpPromptAdmission.ValidateWire(prompt, imageEnabled);

        IReadOnlyList<ImageAttachmentRef> refs = [];
        if (images.Count > 0)
        {
            if (services is null || !services.StoreMounted)
            {
                throw new AcpContentException(
                    "no attachment store is mounted",
                    AcpContentFailureKind.Invalid);
            }

            await AssertImageRouteAsync(services, route, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                refs = await services.SaveImages(images, cancellationToken);
            }
            catch (Exception error)
            {
                if (AcpAttachmentCodes.IsImageAdmissionError(error))
                {
                    throw new AcpContentException(
                        error.Message,
                        AcpContentFailureKind.Invalid);
                }

                throw new AcpContentException(
                    "unable to persist the prompt image batch",
                    AcpContentFailureKind.Internal);
            }

            cancellationToken.ThrowIfCancellationRequested();
        }

        var content = AcpPromptAdmission.Rebuild(prompt, refs);
        if (!AcpPromptAdmission.HasMeaningfulContent(content))
        {
            throw new AcpContentException("empty prompt", AcpContentFailureKind.Invalid);
        }

        return content;
    }

    /// <summary>上游 <c>assertImageRoute</c>：解析精确路由并要求明确声明图片输入。</summary>
    private static async ValueTask AssertImageRouteAsync(
        AcpAdmissionServices services,
        AcpAdmissionRoute? route,
        CancellationToken cancellationToken)
    {
        if (route is null || !services.LlmMounted)
        {
            throw new AcpContentException(
                "the current model route could not be resolved for image input",
                AcpContentFailureKind.Invalid);
        }

        LlmModelInfo? info;
        try
        {
            info = await services.ResolveModelInfo(
                route.Provider, route.Model, cancellationToken);
        }
        catch (Exception)
        {
            throw new AcpContentException(
                "the current model route could not be verified for image input",
                AcpContentFailureKind.Internal);
        }

        if (!ModelModalities.Contains(info?.InputModalities, ModelModality.Image))
        {
            throw new AcpContentException(
                $"model \"{route.Model}\" does not declare image input",
                AcpContentFailureKind.Invalid);
        }
    }
}
