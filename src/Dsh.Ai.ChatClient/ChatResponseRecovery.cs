namespace Dsh.Ai.ChatClient;

using Microsoft.Extensions.AI;

/// <summary>把一个 <see cref="ChatResponseUpdate"/> 还原成它携带的原始 <see cref="StreamChunk"/>。</summary>
/// <remarks>
/// <para>
/// <b>这是判据 ⑤ 的另一半，也是 <c>N005</c> 承诺的落点。</b> 上游 dsh 的模型流带
/// 块下标与重放信封；M.E.AI 的 <see cref="ChatResponseUpdate"/> 两者都没有。
/// 于是"跨过 <c>IChatClient</c> 边界之后还重建得出助手消息吗"这个问题，
/// 在本仓的答案是：**能**，但代价必须是显式的——原始 chunk 一直挂在
/// <see cref="ChatResponseUpdate.RawRepresentation"/> 上，本类只认这一个来源。
/// </para>
/// <para>
/// <b>为什么不从 <see cref="ChatResponseUpdate.Contents"/> 反推：</b> 反推注定是有损的。
/// <c>TextContent</c> 不知道自己属于哪个块；<c>FunctionCallContent</c> 的
/// <c>Arguments</c> 在投影时是有意留空的；<c>UsageContent</c> 丢了
/// <c>cacheWriteTokens</c>；<c>block-end</c> 的块根本没投影成标准内容。
/// 反推写出来会"大体上对"，而它在截断、工具调用与多块交错这三种情况下
/// **静默地拼出与原始流不一样的块**——这正是判据 ⑤ 要防的东西。
/// </para>
/// <para>
/// <b>拿不到就不还，绝不猜。</b> <see cref="Recover"/> 在
/// <see cref="ChatResponseUpdate.RawRepresentation"/> 不是 chunk 时抛
/// <see cref="DshChatClientErrorCodes.NotADshUpdate"/>，而不是用一个"尽力而为"的空 chunk
/// 顶上：一个来源可疑的空 chunk 会一路流进装配器，最后表现为"模型这次什么都没说"。
/// </para>
/// </remarks>
public static class ChatResponseRecovery
{
    /// <summary>尝试取回原始 chunk。</summary>
    /// <param name="update">一条 update。</param>
    /// <param name="chunk">取回的 chunk；失败时为 <see langword="null"/>。</param>
    /// <returns>取回成功为 <see langword="true"/>。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="update"/> 为空。</exception>
    /// <remarks>
    /// 这里**返回同一个实例**，不是等值副本。重放信封与内容块携带的是适配器私有的
    /// 不透明对象，复制它们既无意义（记录里的 <c>object?</c> 成员不会被深拷）也不安全
    /// （插件定义的块可能持有引用语义的资源）。
    /// </remarks>
    public static bool TryRecover(ChatResponseUpdate update, out StreamChunk? chunk)
    {
        ArgumentNullException.ThrowIfNull(update);

        if (update.RawRepresentation is StreamChunk recovered)
        {
            chunk = recovered;
            return true;
        }

        chunk = null;
        return false;
    }

    /// <summary>取回原始 chunk，取不到就抛。</summary>
    /// <param name="update">一条 update。</param>
    /// <returns>原始 chunk（同一实例）。</returns>
    /// <exception cref="DshChatClientException">该 update 不携带 dsh chunk。</exception>
    /// <remarks>
    /// 错误消息里点名 <c>dsh.chunkType</c>（如果对方有），因为这个方法最可能被误用在一段
    /// **由别的 <see cref="IChatClient"/> 产出**的流上——那种情况下调用方唯一能自查的线索
    /// 就是"我手上这条 update 到底自称是什么"。
    /// </remarks>
    public static StreamChunk Recover(ChatResponseUpdate update)
    {
        if (TryRecover(update, out var chunk))
        {
            return chunk!;
        }

        var claimed = update.AdditionalProperties is { } properties
                      && properties.TryGetValue("dsh.chunkType", out var type)
            ? type?.ToString() ?? "<null>"
            : "<none>";

        throw new DshChatClientException(
            "this ChatResponseUpdate does not carry a dsh StreamChunk: "
            + $"RawRepresentation is {Describe(update.RawRepresentation)} and "
            + $"dsh.chunkType is {claimed}; only updates produced by "
            + $"{nameof(ChatResponseProjection)} can be recovered",
            DshChatClientErrorCodes.NotADshUpdate);
    }

    private static string Describe(object? value) =>
        value is null ? "null" : value.GetType().FullName ?? value.GetType().Name;
}
