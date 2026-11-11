namespace Dsh.Session.Format.Catalog;

using Dsh.Ai;
using Dsh.Session;

/// <summary>
/// 持久图片卸载决策的纯解释器（上游
/// <c>packages/compaction/compaction-image-offload/src/projection.ts</c> 的
/// <c>imageOffloadProjection</c> ＋ <c>project-message.ts</c> 的 <c>offloadMessageImages</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ §371 / <c>C143</c>：本仓的设施逐件齐备，缺的一直只是这个函数本身。</b>
/// <see cref="ISessionMessageProjection"/>、<see cref="SessionMessageProjectionContext"/>
/// （<c>Nodes</c>／<c>Events</c>／<c>BaseSeq</c>／<c>Messages</c>）、
/// <c>SurfaceFolding.ApplyPlan</c> 贴投影结果的那一支、<c>"image/offload"</c> 事件类型、
/// <see cref="ImageBlock.Offloaded"/> 都已落地；旧 decision 说「依赖未移植的包、不是判据能补的」
/// 是时点判断 —— 上游那个包里要移植的只有这一个<b>纯函数</b>，不是整包能力。
/// 这里把它直接实现在格式装配层，不引入插件依赖（<c>C169</c> 同口径）。
/// </para>
/// <para>
/// <b>校验与重建是同一趟，不能边校验边返回。</b> 上游注释写明「atomic validation and
/// reconstruction shared by live sessions and detached replay」：任何一档畸形输入都要在
/// 返回之前抛，否则折叠器会把一半改写贴进状态，而另一半缺失 —— 表面看起来正常，
/// 只有模型看到的历史是错的。所有 <c>throw</c> 都发生在
/// <see cref="Project"/> 返回字典之前。
/// </para>
/// <para>
/// <b>深度优先的图片下标数的是「所有图片」，包括已卸载的。</b> 上游
/// <c>targets[].imageIndexes</c> 是零基、严格递增、按内容深度优先顺序；选中一张已卸载的
/// 或下标越界都要抛，而不是跳过。消息身份（<c>Id</c>）与未被选中的内容块实例保持不变，
/// 只换内容列表 —— 与上游 <c>{ ...message, content }</c> 同形。
/// </para>
/// </remarks>
public sealed class ImageOffloadProjection : ISessionMessageProjection
{
    /// <summary>共享的无状态实例。</summary>
    public static ImageOffloadProjection Instance { get; } = new();

    /// <inheritdoc />
    public string Type => "image/offload";

    /// <inheritdoc />
    /// <exception cref="InvalidOperationException">
    /// 载荷形状不合法、目标不是当前表面节点、下标不合法／重复／已卸载／不存在，
    /// 或消息类型没有重建规则。
    /// </exception>
    public IReadOnlyDictionary<SessionSeq, Message> Project(
        SessionEvent evt,
        SessionMessageProjectionContext context)
    {
        ArgumentNullException.ThrowIfNull(evt);
        ArgumentNullException.ThrowIfNull(context);

        var data = (evt as UnknownSessionEvent)?.Data as IDictionary<string, object?>;
        if (data is null || data.Count != 1
            || !data.TryGetValue("targets", out var rawTargets)
            || rawTargets is not IReadOnlyList<object?> targets
            || targets.Count == 0)
        {
            throw new InvalidOperationException(
                "image/offload: data must contain a nonempty targets array");
        }

        // 投影返回的是「改了哪些当前消息」，字典的键就是 target 的 seq。
        // 边写边校验是安全的：异常会在返回之前把整个字典丢掉，折叠器一行都贴不进去。
        var nodes = new HashSet<SessionSeq>(context.Nodes);
        var rewritten = new Dictionary<SessionSeq, Message>();
        foreach (var rawTarget in targets)
        {
            var target = rawTarget as IDictionary<string, object?>;
            if (target is null || target.Count != 2
                || !target.TryGetValue("seq", out var rawSeq) || !IsIndex(rawSeq, out var seqValue)
                || !target.TryGetValue("imageIndexes", out var rawIndexes)
                || rawIndexes is not IReadOnlyList<object?> indexes
                || indexes.Count == 0)
            {
                throw new InvalidOperationException(
                    "image/offload: each target must contain a seq and nonempty imageIndexes");
            }

            var seq = new SessionSeq(seqValue);
            if (rewritten.ContainsKey(seq))
            {
                throw new InvalidOperationException(
                    $"image/offload: duplicate target seq {seqValue}");
            }

            if (!nodes.Contains(seq))
            {
                throw new InvalidOperationException(
                    $"image/offload: target seq {seqValue} is not a current surface node");
            }

            var position = (int)(seqValue - context.BaseSeq.Value);
            var source = position >= 0 && position < context.Events.Count
                ? context.Events[position]
                : null;
            if (source is not (UserMessageEvent or ToolResultEvent))
            {
                throw new InvalidOperationException(
                    $"image/offload: target seq {seqValue} must be user/message or tool/result");
            }

            var selected = new long[indexes.Count];
            long previous = -1;
            for (var index = 0; index < indexes.Count; index++)
            {
                if (!IsIndex(indexes[index], out var value) || value <= previous)
                {
                    throw new InvalidOperationException(
                        "image/offload: imageIndexes must be strictly increasing non-negative safe integers");
                }

                previous = value;
                selected[index] = value;
            }

            var message = context.Messages.TryGetValue(seq, out var current)
                ? current
                : source switch
                {
                    UserMessageEvent user => user.Message,
                    ToolResultEvent tool => tool.Message,
                    _ => throw new InvalidOperationException(
                        "image/offload: target event produced no message"),
                };

            rewritten[seq] = OffloadMessageImages(message, selected);
        }

        return rewritten;
    }

    /// <summary>上游 <c>isIndex</c>：非负、安全整数，且不是 <c>-0</c>。</summary>
    private static bool IsIndex(object? raw, out long value)
    {
        switch (raw)
        {
            case long number when number >= 0:
                value = number;
                return true;
            case int number when number >= 0:
                value = number;
                return true;
            case double number when number >= 0
                && !double.IsNegative(number)
                && number <= 9007199254740991d
                && Math.Floor(number) == number:
                value = (long)number;
                return true;
            default:
                value = 0;
                return false;
        }
    }

    /// <summary>按深度优先图片下标把选中的块标成 <c>Offloaded</c>，其余实例原样保留。</summary>
    private static Message OffloadMessageImages(Message message, IReadOnlyList<long> indexes)
    {
        var imageIndex = 0L;
        var selected = 0;
        var content = new List<ContentBlock>(message.Content.Count);
        foreach (var block in message.Content)
        {
            var projected = block;
            if (block is ImageBlock image)
            {
                if (selected < indexes.Count && imageIndex == indexes[selected])
                {
                    if (image.Offloaded)
                    {
                        throw new InvalidOperationException(
                            $"image/offload: image index {imageIndex} is already offloaded");
                    }

                    projected = image with { Offloaded = true };
                    selected++;
                }

                imageIndex++;
            }

            content.Add(projected);
        }

        if (selected != indexes.Count)
        {
            throw new InvalidOperationException(
                $"image/offload: image index {indexes[selected]} does not exist");
        }

        // 上游 `{ ...message, content }`：身份与其余字段不变，只有内容列表是新实例。
        // 默认分支抛 —— 新消息子类若带来新可变面，这里静默返回原对象会让改写失效且没有用例会红。
        return message switch
        {
            UserMessage user => user with { Content = content },
            ToolResultMessage tool => tool with { Content = content },
            _ => throw new InvalidOperationException(
                $"image/offload: unsupported message type \"{message.GetType().Name}\""),
        };
    }
}
