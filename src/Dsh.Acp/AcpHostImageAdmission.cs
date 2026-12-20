namespace Dsh.Acp;

using Dsh.AgentLoop;
using Dsh.Ai;
using Dsh.Llm;
using Dsh.Tools;

/// <summary>
/// §1094：宿主侧的附件／模型目录服务接线（ACP prompt 准入与 MCP 工具结果准入共用）。
/// </summary>
/// <remarks>
/// <para>
/// <b>为什么单独成类。</b> 上游 <c>mcp-client/src/tools.ts::resolveImageAdmission</c> 在同一段里做两件
/// 事：从插件 <c>ctx.get('attachments')</c>／<c>ctx.get('llm')</c> 取服务，再从执行身份的
/// <c>exec.agent?.session.requestHeader()?.config</c> 回退 <c>exec.agent?.options</c> 解析模型路由。
/// 本仓的 ACP prompt 准入（§1093）与 MCP 插件挂载（§1094）现在共用一个实现：媒体类型解析与
/// 有序批保存只有一份，避免两处各写一套 <c>mimeType</c> 词汇表。
/// </para>
/// <para>
/// <b>为什么不从 <see cref="ToolExecution.Agent"/> 直接读代理类型。</b> 工具层把代理当不可解释的
/// 作用域键（<c>C309</c>）；认识 <see cref="IAgent"/> 的是装配层，所以路由解析放在这里而不是工具桥里。
/// 上游按 <c>requestHeader().config</c> 优先、<c>options</c> 回退的顺序读两个字段；本仓照抄该顺序。
/// </para>
/// </remarks>
internal static class AcpHostImageAdmission
{
    /// <summary>
    /// 从宿主上下文取到的两个服务构造 MCP 图片准入接缝；服务缺席用显式布尔位与响亮失败的哨兵表达。
    /// </summary>
    /// <param name="store">上下文里的附件存储服务；占位实现（<c>IsMounted == false</c>）按未挂载处理。</param>
    /// <param name="llm">上下文里的 <c>llm</c> 模型目录服务；缺席时路由无法验证。</param>
    /// <returns>委托始终非空；缺席路径被调用时抛带上游诊断文本的异常。</returns>
    public static AcpMcpImageAdmissionServices FromServices(AttachmentStore? store, LlmRuntime? llm)
    {
        var mounted = store is { IsMounted: true };
        Func<IReadOnlyList<AcpSavedImage>, ValueTask<IReadOnlyList<ImageAttachmentRef>>> saveImages =
            mounted
                ? images => SaveImagesAsync(store!, images, CancellationToken.None)
                : static _ => throw new InvalidOperationException("no attachment store is mounted");
        Func<string, string, CancellationToken, ValueTask<LlmModelInfo?>> resolveModelInfo =
            llm is not null
                ? async (provider, model, cancellationToken) =>
                    await llm.ResolveModelInfoAsync(provider, model, cancellationToken).ConfigureAwait(false)
                : static (_, _, _) => throw new InvalidOperationException(
                    "the current model route could not be resolved");

        return new AcpMcpImageAdmissionServices(
            StoreMounted: mounted,
            SaveImages: saveImages,
            LlmMounted: llm is not null,
            ResolveRoute: ResolveRoute,
            ResolveModelInfo: resolveModelInfo);
    }

    /// <summary>
    /// 从工具执行身份解析模型路由：会话最新请求头配置优先，代理创建选项回退，缺席返回
    /// <see langword="null"/>（上游 <c>resolveImageAdmission</c> 前两行）。
    /// </summary>
    /// <param name="execution">正在执行的工具调用；<see cref="ToolExecution.Agent"/> 必须是 <see cref="IAgent"/>。</param>
    /// <returns>精确的 provider/model 路由；非代理身份或任一字段缺失时为 <see langword="null"/>。</returns>
    public static AcpAdmissionRoute? ResolveRoute(ToolExecution execution)
    {
        if (execution.Agent is not IAgent agent)
        {
            return null;
        }

        var routed = agent.Session.RequestHeader()?.Config;
        var provider = routed is not null ? routed.Provider : agent.Options.Provider;
        var model = routed is not null ? routed.Model : agent.Options.Model;
        return string.IsNullOrEmpty(provider) || string.IsNullOrEmpty(model)
            ? null
            : new AcpAdmissionRoute(provider, model);
    }

    /// <summary>把 ACP 已解码图片映射成附件存储入参并提交有序批次。</summary>
    /// <param name="store">真附件存储服务。</param>
    /// <param name="images">按结果顺序解码出的图片。</param>
    /// <param name="cancellationToken">写前取消检查。</param>
    /// <returns>同序的持久图片引用。</returns>
    public static async ValueTask<IReadOnlyList<ImageAttachmentRef>> SaveImagesAsync(
        AttachmentStore store,
        IReadOnlyList<AcpSavedImage> images,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var inputs = new SaveImageAttachment[images.Count];
        for (var index = 0; index < images.Count; index += 1)
        {
            inputs[index] = new SaveImageAttachment(
                images[index].Data,
                ParseMediaType(images[index].MediaType));
        }

        return await store.SaveImagesAsync(inputs).ConfigureAwait(false);
    }

    /// <summary>wire <c>mimeType</c> 映射到存储词汇；未知类型按上游错误码拒绝。</summary>
    /// <param name="wire">ACP/MCP 线上的媒体类型串。</param>
    /// <returns>附件存储的媒体类型枚举。</returns>
    public static ImageMediaType ParseMediaType(string wire) => wire switch
    {
        "image/png" => ImageMediaType.Png,
        "image/jpeg" => ImageMediaType.Jpeg,
        "image/webp" => ImageMediaType.Webp,
        "image/gif" => ImageMediaType.Gif,
        _ => throw new AttachmentException(
            $"Image type {wire} is not accepted by this deployment.",
            AttachmentErrorCodes.UnsupportedImageType),
    };
}
