using System.Text.Json.Nodes;
using Dsh.Ai;

namespace Dsh.Sdk;

/// <summary>一次「存」请求，对应上游 `SaveImageAttachment`。</summary>
/// <param name="Data">canonical base64 解出的原始字节。</param>
/// <param name="MediaType">wire 上 `mimeType` 的原样字符串（白名单校验属上游 `AttachmentStore.validateImageBatch`，不在准入层）。</param>
/// <param name="Name">可选的展示名。</param>
/// <param name="NamePresent">
/// 上游 `saveInput` 用 `...image.name === undefined ? {} : { name: image.name }` 保留「键有没有」这一档；
/// C# 里 `null` 分不出「没给」与「给了 null」，所以显式带一个 present 位，
/// 判据按两档各自跑完并对比（§198「属性组合 ≠ 固定单点」）。
/// </param>
public sealed record SdkImageSaveInput(
    byte[] Data,
    string MediaType,
    string? Name,
    bool NamePresent);

/// <summary>
/// 附件存储的依赖倒置接缝（上游 `AttachmentStore.saveImages`）。
/// </summary>
/// <remarks>
/// ⚠️ 上游 `saveImages` 返回**有序的** `ImageAttachmentRef[]`，`durablePromptContent` 用它们
/// 把内联图片替换成 durable 引用再交给 `createUserMessage`。本仓此刻**没有投影结果的
/// 消费者**（消息创建与 `followup` 仍是 `N016` 的 `gap`），所以只落「存」这一半，
/// 不凭空造一个没人读的返回类型（§389「类型面孤岛」）。形状差见 `N017`。
/// </remarks>
public interface ISdkImageStore
{
    /// <summary>
    /// 按入参顺序提交一批已解码的图片，返回同样有序的 durable 引用；异常原样透传，不包装。
    /// </summary>
    Task<IReadOnlyList<ImageAttachmentRef>> SaveImagesAsync(IReadOnlyList<SdkImageSaveInput> inputs);
}

/// <summary>上游 `AttachmentError` 的等价物（带稳定 code，便于将来的协议错误路由）。</summary>
public sealed class SdkAttachmentException(string message, string code) : Exception(message)
{
    /// <summary>上游 `AttachmentErrorCode` 字面量，例如 `INVALID_IMAGE_BASE64`。</summary>
    public string Code { get; } = code;
}

/// <summary>
/// 上游 `packages/sdk/server/src/server.ts:44-60` 的 `encodedImage` / `durablePromptContent`
/// 与 `packages/attachment/attachment/src/admission.ts:15-27` 的
/// `decodeCanonicalBase64` / `admitEncodedImages` 的**准入半边**。
/// </summary>
/// <remarks>
/// <para>
/// **只落准入，不落投递**：`SessionPromptAsync` 调完这里仍抛
/// `NotSupportedException` fail-loud（`N016`），wire 上是显式 `-32603`，
/// **绝不返回 `messageId` 冒充成功** —— 上一片判过的「半截成功」陷阱。
/// 上游 `:385` `rechecks agent liveness after asynchronous image admission` 本身就承认
/// 「准入是一个异步边界，之后仍可能失败」，所以「准入发生但随后失败」不是虚构情形。
/// </para>
/// <para>
/// **canonical base64 的形状差**：上游 `Buffer.from(data,'base64')` 是宽容解码，再用
/// `decoded.toString('base64') !== data` 反查规范性；.NET `Convert.FromBase64String` 是严格解码、
/// 同样忽略空白，再用 `Convert.ToBase64String` 反查。对上游 `admission.spec.ts` 的
/// `''`／`'AAA'`／`'!!!!'` 三档与 `'AAAA'`／`'AQ=='` 合法档，两者逐档等价；
/// 空串按上游 `empty === 'reject'` 显式拒绝。详见 `N017`。
/// </para>
/// </remarks>
public static class SdkPromptContent
{
    /// <summary>
    /// 线上的判别（`server.ts:44-46`）：只有**带 `data` 的** `image` 块才是待准入的内联图片；
    /// 已经是 `{ type:'image', attachment: ... }` 的 durable 块必须原样直通。
    /// </summary>
    /// <summary>
    /// 这批内容块里有没有内联图片。
    /// </summary>
    /// <param name="contentBlocks">线上的内容块数组。</param>
    /// <returns>含至少一张内联图片时为 <see langword="true"/>。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="contentBlocks"/> 为 <see langword="null"/>。</exception>
    /// <remarks>
    /// <b>⚠️ 它是 <c>private</c> 那个判定的公开包装，不是第二份实现。</b>
    /// 两处各写一遍会让"什么算内联图片"出现两个答案，而那种分裂只有在
    /// 某一种形状被一边认、另一边不认时才暴露。
    /// </remarks>
    public static bool ContainsInlineImage(JsonArray contentBlocks)
    {
        ArgumentNullException.ThrowIfNull(contentBlocks);
        return contentBlocks.Any(IsEncodedImage);
    }

    /// <summary>
    /// 把一批**纯文本**内容块转成本仓的内容块。
    /// </summary>
    /// <param name="contentBlocks">线上的内容块数组（调用方已确认不含内联图片）。</param>
    /// <returns>按入参顺序的内容块。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="contentBlocks"/> 为 <see langword="null"/>。</exception>
    /// <exception cref="ArgumentException">含本仓不支持的内容块类型。</exception>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 只认 <c>text</c>，其余一律拒绝。</b> 上游 `blocks as ContentBlock[]` 是**透传**——
    /// 它信任线上一侧已经给出合法块。本仓没有那个信任基础（内容块类型是本仓自己的闭集），
    /// 所以**收不了的块要明说**，不能悄悄丢掉：丢一个 `reasoning` 块会让模型少一段上下文，
    /// 而那看起来只是"模型变笨了"。
    /// </para>
    /// <para>
    /// <b>⚠️ 空文本块也保留。</b> 它是"用户发了个空",不是"没有内容"——两者在
    /// 历史里的含义不同（前者是一次真实的回合）。
    /// </para>
    /// </remarks>
    public static IReadOnlyList<Dsh.Ai.ContentBlock> TextBlocksOnly(JsonArray contentBlocks)
    {
        ArgumentNullException.ThrowIfNull(contentBlocks);

        var blocks = new List<Dsh.Ai.ContentBlock>(contentBlocks.Count);
        foreach (var block in contentBlocks)
        {
            if (block is not JsonObject typed)
            {
                throw new ArgumentException("session/prompt content block must be an object");
            }

            var type = typed["type"] is JsonValue typeValue && typeValue.TryGetValue<string>(out var text)
                ? text
                : throw new ArgumentException("session/prompt content block requires a string type");

            // ⚠️ **`file` 与 `image` 是同一类缺口，理由要说清。**
            //    两者都需要一个"存储返回的附件引用"（`FileAttachmentRef` / `ImageAttachmentRef`），
            //    而本仓的 `ISdkImageStore.SaveImagesAsync` 只返回 `Task`。
            //    笼统地说"类型不支持"会让人以为**换个类型就能用**——实际是那一整条路没通。
            if (type is "file" or "image")
            {
                throw new ArgumentException(
                    $"session/prompt content block type \"{type}\" requires an attachment reference "
                    + "that this host's store cannot return");
            }

            if (type != "text")
            {
                throw new ArgumentException(
                    $"session/prompt content block type \"{type}\" is not supported by this host");
            }

            var body = typed["text"] is JsonValue bodyValue && bodyValue.TryGetValue<string>(out var value)
                ? value
                : throw new ArgumentException("session/prompt text block requires a string text");

            blocks.Add(new Dsh.Ai.TextBlock(body));
        }

        return blocks;
    }

    private static bool IsEncodedImage(JsonNode? block) =>
        block is JsonObject obj
        && obj["type"] is JsonValue type
        && type.TryGetValue<string>(out var kind)
        && string.Equals(kind, "image", StringComparison.Ordinal)
        && obj["data"] is not null;

    private static SdkAttachmentException Reject() =>
        new("Image upload is not canonical base64.", "INVALID_IMAGE_BASE64");

    /// <summary>上游 `decodeCanonicalBase64(data, 'reject', 'INVALID_IMAGE_BASE64')` 的等价物。</summary>
    private static byte[] DecodeCanonicalBase64(string data)
    {
        if (data.Length == 0) throw Reject();

        byte[] decoded;
        try
        {
            decoded = Convert.FromBase64String(data);
        }
        catch (FormatException)
        {
            throw Reject();
        }

        if (!string.Equals(Convert.ToBase64String(decoded), data, StringComparison.Ordinal))
        {
            throw Reject();
        }
        return decoded;
    }

    private static string RequiredString(JsonObject block, string key) =>
        block[key] is JsonValue value && value.TryGetValue<string>(out var text)
            ? text
            : throw new ArgumentException("session/prompt image requires a string " + key);

    /// <summary>
    /// 判别 → 解码 → 一次有序批量委托。没有内联图片时**不碰 store**；
    /// 有内联图片但没有 store 时抛上游 `server.spec.ts:364` 的逐字消息。
    /// </summary>
    public static async Task<IReadOnlyList<ImageAttachmentRef>> AdmitAsync(
        JsonArray contentBlocks,
        ISdkImageStore? store)
    {
        ArgumentNullException.ThrowIfNull(contentBlocks);

        var images = contentBlocks.Where(IsEncodedImage).OfType<JsonObject>().ToArray();
        if (images.Length == 0) return [];

        if (store is null)
        {
            throw new InvalidOperationException(
                "SDK image prompt requires an attachment store");
        }

        var batch = new List<SdkImageSaveInput>(images.Length);
        foreach (var image in images)
        {
            var data = RequiredString(image, "data");
            var mediaType = RequiredString(image, "mimeType");

            string? name = null;
            var namePresent = false;
            if (image["name"] is JsonValue nameValue
                && nameValue.TryGetValue<string>(out var nameText))
            {
                name = nameText;
                namePresent = true;
            }

            batch.Add(new SdkImageSaveInput(
                DecodeCanonicalBase64(data), mediaType, name, namePresent));
        }

        // 上游 `admitEncodedImages` 直接 `return attachments.saveImages(...)`：
        // store 的异常原样透传，不包装、不吞。
        return await store.SaveImagesAsync(batch).ConfigureAwait(false);
    }

    /// <summary>
    /// 把线上内容块投影成本仓内容块：内联图片按 store 返回的**同序**引用换成
    /// <see cref="ImageBlock"/>，文本块原样保留。
    /// </summary>
    public static IReadOnlyList<ContentBlock> ProjectBlocks(
        JsonArray contentBlocks,
        IReadOnlyList<ImageAttachmentRef> references)
    {
        ArgumentNullException.ThrowIfNull(contentBlocks);
        ArgumentNullException.ThrowIfNull(references);

        var blocks = new List<ContentBlock>(contentBlocks.Count);
        var next = 0;
        foreach (var node in contentBlocks)
        {
            if (node is not JsonObject typed)
            {
                throw new ArgumentException("session/prompt content block must be an object");
            }

            var type = typed["type"] is JsonValue typeValue && typeValue.TryGetValue<string>(out var kind)
                ? kind
                : throw new ArgumentException("session/prompt content block requires a string type");

            if (IsEncodedImage(typed))
            {
                if (next >= references.Count)
                {
                    throw new InvalidOperationException("the attachment store returned fewer image references than inputs");
                }

                blocks.Add(new ImageBlock(references[next++]));
                continue;
            }

            if (type == "image" && !IsEncodedImage(typed))
            {
                blocks.Add(new ImageBlock(ParseImageReference(typed)));
                continue;
            }

            if (type == "file")
            {
                blocks.Add(new FileBlock(ParseFileReference(typed)));
                continue;
            }

            if (type != "text")
            {
                throw new ArgumentException(
                    $"session/prompt content block type \"{type}\" is not supported by this host");
            }

            var text = typed["text"] is JsonValue bodyValue && bodyValue.TryGetValue<string>(out var value)
                ? value
                : throw new ArgumentException("session/prompt text block requires a string text");
            blocks.Add(new TextBlock(text));
        }

        if (next != references.Count)
        {
            throw new InvalidOperationException("the attachment store returned more image references than inputs");
        }

        return blocks;
    }

    private static ImageAttachmentRef ParseImageReference(JsonObject block)
    {
        var attachment = block["attachment"] as JsonObject
            ?? throw new ArgumentException("session/prompt image block requires an attachment object");
        var mediaType = RequiredString(attachment, "mediaType") switch
        {
            "image/png" => ImageMediaType.Png,
            "image/jpeg" => ImageMediaType.Jpeg,
            "image/webp" => ImageMediaType.Webp,
            "image/gif" => ImageMediaType.Gif,
            var other => throw new ArgumentException(
                $"session/prompt image attachment has unsupported mediaType \"{other}\""),
        };

        ImageDimensions? originalDimensions = null;
        if (attachment["originalDimensions"] is JsonObject dimensions)
        {
            originalDimensions = new ImageDimensions(
                RequiredInt(dimensions, "width"), RequiredInt(dimensions, "height"));
        }

        return new ImageAttachmentRef(
            new AttachmentId(RequiredString(attachment, "attachmentId")),
            mediaType,
            RequiredLong(attachment, "bytes"),
            RequiredInt(attachment, "width"),
            RequiredInt(attachment, "height"),
            OptionalString(attachment, "name"),
            originalDimensions);
    }

    private static FileAttachmentRef ParseFileReference(JsonObject block)
    {
        var attachment = block["attachment"] as JsonObject
            ?? throw new ArgumentException("session/prompt file block requires an attachment object");
        return new FileAttachmentRef(
            new AttachmentId(RequiredString(attachment, "attachmentId")),
            RequiredString(attachment, "name"),
            RequiredLong(attachment, "bytes"));
    }

    private static long RequiredLong(JsonObject obj, string key)
    {
        if (obj[key] is JsonValue value)
        {
            if (value.TryGetValue<long>(out var number)) return number;
            if (value.TryGetValue<int>(out var smaller)) return smaller;
        }

        throw new ArgumentException($"session/prompt attachment requires a long {key}");
    }

    private static int RequiredInt(JsonObject obj, string key) =>
        obj[key] is JsonValue value && value.TryGetValue<int>(out var number)
            ? number
            : throw new ArgumentException($"session/prompt attachment requires an int {key}");

    private static string? OptionalString(JsonObject obj, string key) =>
        obj[key] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
}
