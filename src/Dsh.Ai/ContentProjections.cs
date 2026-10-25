namespace Dsh.Ai;

using System.Globalization;

/// <summary>内容块结构的投影助手（上游 <c>content.ts</c>）。</summary>
/// <remarks>
/// <para>
/// <b>这一层决定"模型到底看到什么"。</b> 持久日志里存的是结构化引用（图片是
/// <see cref="ImageBlock"/>、文件是 <see cref="FileBlock"/>），而 provider 只收文本或
/// 位图字节。中间的换算全在这里，且**必须是无条件确定性的**：
/// 同一份历史，每次装配出来的请求文本要一字不差——否则跨轮的缓存命中率会因为
/// 一个空格而崩掉，而症状只是"账单变贵了"。
/// </para>
/// <para>
/// <b>每处替换都保持位置。</b> 上游用"先 <c>slice</c> 再 <c>push</c>"的写法保证被替换的块
/// 落在原位置；本仓显式按下标重建列表。换成"先过滤再追加"会让模型读到调换顺序的内容，
/// 而没有任何一层会报错。
/// </para>
/// </remarks>
public static class ContentProjections
{
    /// <summary>判断一组内容里是否含图片块。</summary>
    /// <param name="content">内容块。</param>
    /// <returns>含图片为 <see langword="true"/>。</returns>
    /// <remarks>
    /// <b>这是所有图片策略共用的唯一一次遍历。</b> 上游注释写明理由：
    /// 能力门控、纯文本序列化、压缩调查都用它，各写一份必然会在某个块类型上分叉。
    /// </remarks>
    public static bool ContentHasImage(IReadOnlyList<ContentBlock> content)
    {
        ArgumentNullException.ThrowIfNull(content);
        foreach (var block in content)
        {
            if (block is ImageBlock)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>判断一组内容里是否含文件块。</summary>
    /// <param name="content">内容块。</param>
    /// <returns>含文件为 <see langword="true"/>。</returns>
    public static bool ContentHasFile(IReadOnlyList<ContentBlock> content)
    {
        ArgumentNullException.ThrowIfNull(content);
        foreach (var block in content)
        {
            if (block is FileBlock)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>给"不接受图片的模型"看的稳定占位文本。</summary>
    /// <param name="attachment">被从请求里省掉的那张图。</param>
    /// <returns>确定性的纯文本占位。</returns>
    public static string TextOnlyImageText(ImageAttachmentRef attachment)
    {
        ArgumentNullException.ThrowIfNull(attachment);
        return $"[image omitted because this model accepts text only; attachment sha256:{DigestText(attachment.AttachmentId)}]";
    }

    /// <summary>一张具体请求图片的稳定模型可见句柄。</summary>
    /// <param name="attachment">这次出现的持久引用。</param>
    /// <param name="version">这次请求图片的精确尺寸。</param>
    /// <param name="access">为当前工具执行世界解析出的只读路径（可选）。</param>
    /// <returns>附件句柄与请求图片尺寸。</returns>
    /// <remarks>
    /// 身份来自**这次出现自己的**持久引用：请求版本按附件 id 准备，
    /// 因此一个共用版本可以服务多个显示名不同的出现。
    /// </remarks>
    public static string RequestImageHandleText(
        ImageAttachmentRef attachment,
        ImageDimensions version,
        ImageAttachmentAccess? access = null)
    {
        ArgumentNullException.ThrowIfNull(attachment);

        var preview = $"Image {ImageIdentity(attachment)}; request preview {Dimension(version.Width)}x{Dimension(version.Height)}px.";
        return access is null
            ? $"{preview} It may be resized or re-encoded; source dimensions, format, and byte size may differ."
            : preview + NormalizedAccessText(attachment, access);
    }

    /// <summary>因请求上限被省掉的一张图的稳定占位文本。</summary>
    /// <param name="attachment">这条请求里被省掉的那张图。</param>
    /// <param name="access">provider 解析出的模型工具可读路径（可选）。</param>
    /// <returns>身份、规范化元数据，以及当前可用的恢复路径。</returns>
    public static string OffloadedImageText(
        ImageAttachmentRef attachment,
        ImageAttachmentAccess? access = null)
    {
        ArgumentNullException.ThrowIfNull(attachment);

        var identity = $"image omitted to fit request image limits; {ImageIdentity(attachment)}.";
        return access is null
            ? $"[{identity} No local normalized image path is available; ask the user to attach it again if needed.]"
            : $"[{identity}{NormalizedAccessText(attachment, access)}]";
    }

    /// <summary>一份持久文件引用的稳定模型可见句柄。</summary>
    /// <param name="attachment">持久逐字节文件引用。</param>
    /// <param name="readonlyPath">存储副本在执行世界里的路径（可解析时）。</param>
    /// <returns>确定性句柄文本，点名文件、大小与地址。</returns>
    /// <remarks>
    /// <b>这是 provider 对一份文件唯一会收到的表示。</b> 于是这段文本里的每一句
    /// 都在承担一项契约：告诉模型"去哪儿读"（而不是让它以为文件内容已在上下文里）、
    /// 告诉它"改之前先复制"（否则它会去改只读副本）、
    /// 以及"委托时必须把这个路径写进委托提示"（否则子代理读不到）。
    /// </remarks>
    public static string FileHandleText(FileAttachmentRef attachment, string? readonlyPath)
    {
        ArgumentNullException.ThrowIfNull(attachment);

        var identity = $"File {JsText.Quote(attachment.Name)} "
            + $"({attachment.Bytes.ToString(CultureInfo.InvariantCulture)} bytes, sha256:{DigestText(attachment.AttachmentId)})";
        return readonlyPath is null
            ? $"[{identity} was uploaded, but the current execution environment cannot access a readable path."
              + " Report that limitation if its contents are needed; do not claim to have read it.]"
            : $"[{identity}: verbatim read-only copy saved at {JsText.Quote(readonlyPath)}."
              + " Read that path with your file tools when its contents are needed;"
              + " copy it to a writable location before modifying it."
              + " When delegating file work, include this saved path in the delegation prompt;"
              + " only subagents sharing this execution environment can read it.]";
    }

    /// <summary>把请求里的文件内容投影成确定性句柄文本，适用于**每一条**路由。</summary>
    /// <param name="messages">完整请求历史。</param>
    /// <param name="resolvePath">解析一个引用当前的执行世界读路径。</param>
    /// <returns>没有文件时返回原列表；否则返回替换过内容的浅拷贝消息。</returns>
    /// <remarks>
    /// 与图片不同，**没有任何 provider 原生接收文件块**，所以这条投影在请求装配里是无条件的。
    /// </remarks>
    public static IReadOnlyList<IRequestMessage> ProjectFilesToText(
        IReadOnlyList<IRequestMessage> messages,
        Func<FileAttachmentRef, string?> resolvePath)
    {
        ArgumentNullException.ThrowIfNull(messages);
        ArgumentNullException.ThrowIfNull(resolvePath);

        var any = false;
        foreach (var message in messages)
        {
            if (ContentHasFile(message.Content))
            {
                any = true;
                break;
            }
        }

        if (!any)
        {
            return messages;
        }

        var projected = new List<IRequestMessage>(messages.Count);
        foreach (var message in messages)
        {
            var content = ReplaceFilesWithHandles(message.Content, resolvePath);
            projected.Add(ReferenceEquals(content, message.Content) ? message : WithContent(message, content));
        }

        return projected;
    }

    /// <summary>把已卸载的图片出现投影成确定性文本。</summary>
    /// <param name="messages">派生请求历史。</param>
    /// <param name="placeholder">为一个已卸载附件构造模型可见替换文本。</param>
    /// <returns>没有任何卸载时返回原列表；否则返回替换过内容的浅拷贝消息。</returns>
    /// <remarks>
    /// 已卸载的集合是**持久化的表面事实**，所以每条路由发送同一组；
    /// 只有占位文本是路由私有的。
    /// </remarks>
    public static IReadOnlyList<IRequestMessage> ProjectOffloadedImages(
        IReadOnlyList<IRequestMessage> messages,
        Func<ImageAttachmentRef, string> placeholder)
    {
        ArgumentNullException.ThrowIfNull(messages);
        ArgumentNullException.ThrowIfNull(placeholder);

        List<IRequestMessage>? projected = null;
        for (var index = 0; index < messages.Count; index++)
        {
            var message = messages[index];
            var content = ReplaceOffloadedImages(message.Content, placeholder);
            if (ReferenceEquals(content, message.Content))
            {
                projected?.Add(message);
                continue;
            }

            projected ??= [.. messages.Take(index)];
            projected.Add(WithContent(message, content));
        }

        return projected is null ? messages : projected;
    }

    /// <summary>把请求里的图片内容投影成确定性文本，适用于一条**纯文本**模型。</summary>
    /// <param name="messages">完整请求历史。</param>
    /// <returns>没有图片时返回原列表；否则返回带稳定占位文本的浅拷贝消息。</returns>
    public static IReadOnlyList<IRequestMessage> ProjectImagesForTextModel(
        IReadOnlyList<IRequestMessage> messages)
    {
        ArgumentNullException.ThrowIfNull(messages);

        var any = false;
        foreach (var message in messages)
        {
            if (ContentHasImage(message.Content))
            {
                any = true;
                break;
            }
        }

        if (!any)
        {
            return messages;
        }

        var projected = new List<IRequestMessage>(messages.Count);
        foreach (var message in messages)
        {
            var content = ReplaceBlocks(
                message.Content,
                static block => block is ImageBlock image ? new TextBlock(TextOnlyImageText(image.Attachment)) : null);
            projected.Add(ReferenceEquals(content, message.Content) ? message : WithContent(message, content));
        }

        return projected;
    }

    /// <summary>
    /// 一条路由在"它按自己实际发送的精确字节长度记账"的前提下，还需要卸载多少张
    /// **最旧的保留图片**，派生请求才装得进预算；装得下时为 0。
    /// </summary>
    /// <param name="messages">携带表面 <c>offloaded</c> 标记的派生请求历史。</param>
    /// <param name="budget">路由的表示法、预算与移除量子。</param>
    /// <param name="versionBytes">一张保留图片在请求版本里的精确字节长度。</param>
    /// <returns>还需要卸载多少张最旧的保留出现。</returns>
    /// <remarks>
    /// <b>这个方法只回答"还要几张"，不代为卸载。</b> 卸载是持久化决策，必须由卸载插件
    /// 记一条事件再重试——适配器自己悄悄卸载会让日志里少一条事实，
    /// 而那意味着重放时同一份历史会得到不同的请求。
    /// </remarks>
    public static long RequiredImageOffload(
        IReadOnlyList<IRequestMessage> messages,
        LlmImageRequestBudget budget,
        Func<ImageBlock, long> versionBytes)
    {
        ArgumentNullException.ThrowIfNull(messages);
        ArgumentNullException.ThrowIfNull(budget);
        ArgumentNullException.ThrowIfNull(versionBytes);

        var lengths = new List<long>();
        foreach (var message in messages)
        {
            foreach (var block in message.Content)
            {
                if (block is not ImageBlock image || image.Offloaded)
                {
                    continue;
                }

                var bytes = versionBytes(image);
                lengths.Add(budget.Representation == ImageRepresentation.Base64 ? Base64Length(bytes) : bytes);
            }
        }

        return OffloadedImagePrefixCount(lengths, budget);
    }

    /// <summary>一条路由对工具更新的投影结果。</summary>
    /// <param name="Messages">只保留这条路由与这个声明序列支持的 developer 更新之后的历史。</param>
    /// <param name="Tools">provider 声明，含这条路由支持时的延迟与保留定义。</param>
    public sealed record ProjectedToolUpdates(
        IReadOnlyList<IRequestMessage> Messages,
        IReadOnlyList<ToolSchema>? Tools);

    /// <summary>
    /// 从会话折叠的工具历史构造 provider 声明，**不改变日志里记录的活动工具**。
    /// </summary>
    /// <param name="messages">完整请求输入，或辅助调用选中的前缀。</param>
    /// <param name="tools">当前活动工具 schema。</param>
    /// <param name="toolUpdate">解析出的路由更新模式；<see langword="null"/> 表示路由不支持更新。</param>
    /// <param name="history">从已提交请求头与 developer 消息折叠出来的不可变状态。</param>
    /// <returns>provider 声明与相应的过滤后历史。</returns>
    /// <remarks>
    /// <para>
    /// <b>不支持更新的路由与不完整的历史，一律走"当前声明 + 去掉 developer 消息"。</b>
    /// 两条都重要：前者是因为那种路由会把 <c>tool-addition</c> 当成一段无法理解的内容；
    /// 后者是因为"只靠当前 schema 无法解析历史更新引用的定义"——
    /// 辅助调用常取历史前缀，而前缀里可能缺了激活某个历史声明所需的那条更新。
    /// </para>
    /// <para>
    /// <b>显式延迟的基线工具要等它的第一次新增才可用。</b> 这条容易漏：
    /// <c>deferLoading</c> 的工具在基线里就存在，但它"生效"要等一条
    /// <c>tool-addition</c>——<see cref="ToolSchema.DeferLoading"/> 与
    /// "记录它激活过"是两件事，上游把它们的联合判断写在 <c>offered</c> 集合里。
    /// </para>
    /// </remarks>
    public static ProjectedToolUpdates ProjectToolUpdates(
        IReadOnlyList<IRequestMessage> messages,
        IReadOnlyList<ToolSchema>? tools,
        ToolUpdate? toolUpdate,
        ToolHistory? history = null)
    {
        ArgumentNullException.ThrowIfNull(messages);

        if (toolUpdate is null)
        {
            // 不支持更新的路由需要**立刻可用**的工具，且不收更新消息。
            var immediateTools = tools;
            if (tools is not null && tools.Any(static tool => tool.DeferLoading))
            {
                immediateTools = [.. tools.Select(static tool => tool with { DeferLoading = false })];
            }

            return new ProjectedToolUpdates(WithoutDeveloperMessages(messages), immediateTools);
        }

        if (history is null)
        {
            return new ProjectedToolUpdates(WithoutDeveloperMessages(messages), tools);
        }

        var messageIds = new HashSet<MessageId>();
        foreach (var message in messages)
        {
            if (message is DeveloperMessage developer)
            {
                messageIds.Add(developer.Id);
            }
        }

        if (history.Updates.Any(update => !messageIds.Contains(update.MessageId)))
        {
            // 辅助前缀可能缺了激活历史声明所需的更新。
            return new ProjectedToolUpdates(WithoutDeveloperMessages(messages), tools);
        }

        var declarations = ToolDeclarations(tools, toolUpdate.Value, history);
        var updateIds = new HashSet<MessageId>(history.Updates.Select(static update => update.MessageId));

        // 显式延迟的基线工具仍然需要它的第一次新增才变得可用。
        var offered = new HashSet<string>(StringComparer.Ordinal);
        foreach (var tool in history.Tools)
        {
            if (!tool.DeferLoading)
            {
                offered.Add(tool.Name);
            }
        }

        var projectedMessages = new List<IRequestMessage>(messages.Count);
        foreach (var message in messages)
        {
            if (message is not DeveloperMessage developer)
            {
                projectedMessages.Add(message);
                continue;
            }

            // 更早的声明序列不管当前工具集。
            if (!updateIds.Contains(developer.Id))
            {
                continue;
            }

            var content = new List<ContentBlock>(developer.Content.Count);
            foreach (var block in developer.Content)
            {
                switch (block)
                {
                    case ToolAdditionBlock addition:
                        // 只有"已声明但尚未可用"的工具需要激活。
                        if (!declarations.ContainsKey(addition.ToolName) || offered.Contains(addition.ToolName))
                        {
                            continue;
                        }

                        offered.Add(addition.ToolName);
                        content.Add(block);
                        break;

                    case ToolRemovalBlock removal:
                        // 只支持新增的路由无法通过历史停用一个工具。
                        if (toolUpdate != ToolUpdate.InHistory)
                        {
                            continue;
                        }

                        if (offered.Remove(removal.ToolName))
                        {
                            content.Add(block);
                        }

                        break;

                    default:
                        // 其余核心块与插件定义的块保留内容与顺序。
                        content.Add(block);
                        break;
                }
            }

            if (content.Count == 0)
            {
                continue;
            }

            projectedMessages.Add(content.Count == developer.Content.Count
                ? message
                : developer with { Content = content });
        }

        var unchanged = projectedMessages.Count == messages.Count;
        for (var index = 0; unchanged && index < projectedMessages.Count; index++)
        {
            unchanged = ReferenceEquals(projectedMessages[index], messages[index]);
        }

        return new ProjectedToolUpdates(unchanged ? messages : projectedMessages, [.. declarations.Values]);
    }

    private static string ImageIdentity(ImageAttachmentRef attachment) =>
        attachment.Name is null
            ? attachment.AttachmentId.Value
            : $"{JsText.Quote(attachment.Name)} ({attachment.AttachmentId.Value})";

    /// <summary>取附件 id 的第 7–15 个字符（上游按<strong>固定位置</strong>切片）。</summary>
    /// <remarks>
    /// 上游写的是 <c>String(ref.attachmentId).slice('sha256:'.length, 'sha256:'.length + 8)</c>，
    /// 再把 <c>sha256:</c> 作为字面量拼在输出里——**切片位置是写死的，不校验前缀**。
    /// 本仓照抄这两处，因为附件 id 的形状（<c>sha256:</c> + 十六进制）由附件服务保证，
    /// 在这里再校验一次只会多出一条永不触发的分支。
    /// </remarks>
    private static string DigestText(AttachmentId attachmentId) =>
        JsText.Slice(attachmentId.Value, "sha256:".Length, "sha256:".Length + 8);

    private static string Dimension(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static string NormalizedAccessText(ImageAttachmentRef attachment, ImageAttachmentAccess access) =>
        $" Normalized copy (read-only; may be resized or re-encoded): {JsText.Quote(access.ReadonlyPath)}"
        + $" ({Dimension(attachment.Width)}x{Dimension(attachment.Height)}px, {attachment.MediaType.ToWire()})."
        + " Source dimensions, format, and byte size may differ."
        + $" Copy to a writable path ending in {attachment.MediaType.Extension()} before editing.";

    /// <summary>base64 之后的长度（含补齐）。</summary>
    private static long Base64Length(long bytes) => ((bytes + 2) / 3) * 4;

    /// <summary>
    /// 一条路由预算一旦超出，要移除多少张最旧的保留出现（按整数量子）。
    /// </summary>
    /// <remarks>
    /// 结果只取决于已表示长度，所以每条路由点名的张数都一致——这是"卸载决策可以
    /// 由一个中立组件记录"的前提。
    /// </remarks>
    private static long OffloadedImagePrefixCount(
        IReadOnlyList<long> lengths,
        LlmImageRequestBudget budget)
    {
        var total = 0L;
        foreach (var bytes in lengths)
        {
            total += bytes;
        }

        var excessCount = budget.MaxImages is null ? 0 : Math.Max(0, lengths.Count - budget.MaxImages.Value);
        var excessBytes = budget.MaxBytes is null ? 0 : Math.Max(0, total - budget.MaxBytes.Value);
        if (excessCount == 0 && excessBytes == 0)
        {
            return 0;
        }

        var countQuantum = budget.CountQuantum ?? 1;
        var byteQuantum = budget.ByteQuantum ?? 1;
        if (countQuantum <= 0 || byteQuantum <= 0)
        {
            // 上游不校验量子，量子为 0 时 JS 会算出 NaN 进而"全部卸载"。
            // 那种行为既不是任何人想要的、也不可预测，本仓改成显式失败。
            throw new ArgumentOutOfRangeException(
                nameof(budget), "countQuantum and byteQuantum must be positive");
        }

        var removeCount = excessCount == 0 ? 0 : CeilDiv(excessCount, countQuantum) * countQuantum;
        var removeBytes = excessBytes == 0 ? 0 : CeilDiv(excessBytes, byteQuantum) * byteQuantum;

        var count = 0L;
        var removedBytes = 0L;
        foreach (var imageBytes in lengths)
        {
            // 量子为 1 时用 `>=`，大于 1 时用 `>`。这个不对称是上游逐字如此：
            // 量子为 1 时"刚好达到"就够了，量子大于 1 时达到的下一步才算推进一格。
            var byteTargetMet = removeBytes == 0
                || (byteQuantum == 1 ? removedBytes >= removeBytes : removedBytes > removeBytes);
            if (count >= removeCount && byteTargetMet)
            {
                break;
            }

            removedBytes += imageBytes;
            count++;
        }

        return count;
    }

    private static long CeilDiv(long value, long divisor) => (value + divisor - 1) / divisor;

    private static IReadOnlyList<ContentBlock> ReplaceFilesWithHandles(
        IReadOnlyList<ContentBlock> blocks,
        Func<FileAttachmentRef, string?> resolvePath) =>
        ReplaceBlocks(blocks, block => block is FileBlock file
            ? new TextBlock(FileHandleText(file.Attachment, resolvePath(file.Attachment)))
            : null);

    private static IReadOnlyList<ContentBlock> ReplaceOffloadedImages(
        IReadOnlyList<ContentBlock> blocks,
        Func<ImageAttachmentRef, string> placeholder) =>
        ReplaceBlocks(blocks, block => block is ImageBlock { Offloaded: true } image
            ? new TextBlock(placeholder(image.Attachment))
            : null);

    /// <summary>
    /// 按位置把某些块替换掉；没有任何替换时**原样返回入参列表**。
    /// </summary>
    /// <remarks>
    /// 返回原引用是契约而不是优化：调用方靠"列表换没换"决定要不要复制消息，
    /// 而"消息换没换"决定请求是否需要重建。每次返回新列表会让
    /// <see cref="ProjectToolUpdates"/> 的 unchanged 判定永远为假。
    /// </remarks>
    private static IReadOnlyList<ContentBlock> ReplaceBlocks(
        IReadOnlyList<ContentBlock> blocks,
        Func<ContentBlock, ContentBlock?> replace)
    {
        List<ContentBlock>? next = null;
        for (var index = 0; index < blocks.Count; index++)
        {
            var replacement = replace(blocks[index]);
            if (replacement is null)
            {
                next?.Add(blocks[index]);
                continue;
            }

            next ??= [.. blocks.Take(index)];
            next.Add(replacement);
        }

        return next ?? blocks;
    }

    private static IRequestMessage WithContent(IRequestMessage message, IReadOnlyList<ContentBlock> content) =>
        message switch
        {
            SystemMessage system => system with { Content = content },
            DeveloperMessage developer => developer with { Content = content },
            UserMessage user => user with { Content = content },
            AssistantMessage assistant => assistant with { Content = content },
            ToolResultMessage tool => tool with { Content = content },
            RequestUserInput input => input with { Content = content },
            _ => throw new ArgumentOutOfRangeException(
                nameof(message), message.GetType().Name, "unknown request message type"),
        };

    private static IReadOnlyList<IRequestMessage> WithoutDeveloperMessages(
        IReadOnlyList<IRequestMessage> messages)
    {
        var retained = new List<IRequestMessage>(messages.Count);
        foreach (var message in messages)
        {
            if (message.Role != MessageRoles.Developer)
            {
                retained.Add(message);
            }
        }

        return retained.Count == messages.Count ? messages : retained;
    }

    private static Dictionary<string, ToolSchema> ToolDeclarations(
        IReadOnlyList<ToolSchema>? tools,
        ToolUpdate mode,
        ToolHistory history)
    {
        var declarations = new Dictionary<string, ToolSchema>(StringComparer.Ordinal);
        foreach (var tool in history.Tools)
        {
            declarations[tool.Name] = tool;
        }

        foreach (var update in history.Updates)
        {
            foreach (var tool in update.Additions)
            {
                if (!declarations.ContainsKey(tool.Name))
                {
                    // 后续新增会在它被记录的位置激活这些定义。
                    declarations[tool.Name] = tool with { DeferLoading = true };
                }
            }
        }

        switch (mode)
        {
            case ToolUpdate.InHistory:
                // 移除块只把工具停用，不丢弃它们的历史定义。
                return declarations;

            case ToolUpdate.AdditionOnly:
            {
                // 没有移除通道时，声明列表只能省掉不活动的工具。
                var activeNames = new HashSet<string>(StringComparer.Ordinal);
                if (tools is not null)
                {
                    foreach (var tool in tools)
                    {
                        activeNames.Add(tool.Name);
                    }
                }

                foreach (var name in declarations.Keys.ToList())
                {
                    if (!activeNames.Contains(name))
                    {
                        declarations.Remove(name);
                    }
                }

                return declarations;
            }

            default:
                throw new ArgumentOutOfRangeException(nameof(mode), mode, "unknown tool update mode");
        }
    }
}
