namespace Dsh.Compaction;

using Dsh.Ai;
using Dsh.Session;

/// <summary>
/// 图片卸载的**选择决策**（上游 <c>compaction-image-offload/src/image-offload.ts</c> 的
/// <c>offloadOldestImages</c> 的选择部分）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 上游那个函数一半是决策、一半是写入</b>（最后一行 <c>session.append('image/offload', {targets})</c>）。
/// 本片只落决策：**给定"按请求顺序排列的输入事件内容"，挑出该卸载哪些图片出现**。
/// 决策不碰会话、不写事件、不认识 Agent ⇒ 判据能自立。
/// </para>
/// <para>
/// <b>⚠️ 它为什么是一个独立的决策而不是"顺手过滤一下"。</b> 上游注释：*"A durable surface repair,
/// not a provider retry: it spends no retry budget and logs no retry event."*
/// 卸载图片是**对会话表面的持久修复**——一旦写了，后续每次请求都按它发占位符。
/// 所以"选哪几张"必须可判、可复核：选错了没有撤销路径（那些图不再随请求发送）。
/// </para>
/// </remarks>
public static class ImageOffloadSelector
{
    /// <summary>
    /// 从按请求顺序排列的输入事件里，挑出最老的若干个尚未卸载的图片出现。
    /// </summary>
    /// <param name="sources">输入事件（按失败请求里的顺序）；每项含事件序号与其内容块。</param>
    /// <param name="count">调用方还需要卸载多少个出现。</param>
    /// <returns>目标列表；没挑到任何目标时为空。</returns>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 三条筛选规则，每一条都有具体理由：</b>
    /// </para>
    /// <list type="number">
    /// <item><b>只从"输入事件"取</b>（user/message 与 tool/result）。上游注释：
    /// *"Assistant nodes carry model output and are excluded."* —— 卸载模型自己产出的图片
    /// 不解决"输入太大"这个问题，只会让历史变得不完整。</item>
    /// <item><b>图片索引数**每一个出现**，包括已经卸载过的。</b> 索引是"这条消息里的第几张图"这个
    /// **位置身份**，不是"第几张还没卸载的图"。若只数未卸载的，写入的索引会指到别的图上——
    /// 而占位符替换按索引匹配，那时卸载的就是错的那张。</item>
    /// <item><b>按请求顺序取最老的</b>，够 <paramref name="count"/> 就停。近期图片往往与"当前在做什么"
    /// 直接相关，先卸老的是对上下文损失最小的顺序。</item>
    /// </list>
    /// <para>
    /// <b>⚠️ 已经卸载过的跳过，但索引照数。</b> 这两个动作必须同时做——见第 2 条。
    /// </para>
    /// </remarks>
    public static IReadOnlyList<ImageOffloadTarget> SelectOldest(
        IReadOnlyList<ImageOffloadSource> sources,
        int count)
    {
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentOutOfRangeException.ThrowIfNegative(count);

        var targets = new List<ImageOffloadTarget>();
        var remaining = count;

        foreach (var source in sources)
        {
            if (remaining == 0) break;

            // ⚠️ 只看输入事件。assistant 的输出来自模型，卸载它不解决"输入太大"。
            if (!source.IsInputEvent) continue;

            var imageIndexes = new List<int>();
            var imageIndex = 0;
            foreach (var block in source.Content)
            {
                if (remaining == 0) break;

                if (block is ImageBlock image)
                {
                    // ⚠️ 先按位置记索引（含已卸载的），再看要不要选中它。
                    if (!image.Offloaded)
                    {
                        imageIndexes.Add(imageIndex);
                        remaining--;
                    }

                    imageIndex++;
                }
            }

            if (imageIndexes.Count > 0)
            {
                targets.Add(new ImageOffloadTarget(source.Seq, imageIndexes));
            }
        }

        return targets;
    }
}

/// <summary>一条输入事件的内容（上游传给 <c>offloadOldestImages</c> 的单个顺序项）。</summary>
/// <remarks>
/// <b>⚠️ 本仓收成"序号 + 是否输入事件 + 内容块"，而不是直接收 <c>SessionEvent</c>。</b>
/// 上游在函数内部用 <c>event.type !== 'user/message' &amp;&amp; event.type !== 'tool/result'</c> 判断，
/// 还要 <c>deriveEventMessage(event)</c> 取出消息。这两步都需要会话——
/// 把它们留在装配层，决策层只吃"已经取好的内容"。**决策因此不依赖 <c>Session</c>。**
/// </remarks>
/// <param name="Seq">这条事件在日志里的序号。</param>
/// <param name="IsInputEvent">是不是输入事件（user/message 或 tool/result）。</param>
/// <param name="Content">这条消息的内容块。</param>
public readonly record struct ImageOffloadSource(
    SessionSeq Seq,
    bool IsInputEvent,
    IReadOnlyList<ContentBlock> Content);

/// <summary>一条要卸载的目标（上游 <c>ImageOffloadTarget</c>）。</summary>
/// <param name="Seq">包含这些出现的消息事件序号。</param>
/// <param name="ImageIndexes">
/// 该消息内**从 0 起、按深度优先**的图片索引。
/// </param>
public sealed record ImageOffloadTarget(SessionSeq Seq, IReadOnlyList<int> ImageIndexes);
