namespace Dsh.Lsp.Stdio;

using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json;

/// <summary>
/// LSP base-protocol 的报文分帧：<c>Content-Length</c> 分隔的 JSON-RPC（上游 <c>lsp-stdio/src/framing.ts</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 这条协议的全部安全性都压在两个上限上。</b> 上游注释：*"bounding the header and total
/// message size so a hostile or broken server cannot exhaust memory"*。
/// 没有上限时，一个永不发送分隔符的服务端会让缓冲区无限增长——**那不是"慢"，是进程被 OOM 杀掉**。
/// </para>
/// <para>
/// <b>⚠️ 所以两个上限都是功能，不是优化。</b> 把它们当成"可以调大的阈值"会重新打开这个洞。
/// </para>
/// </remarks>
public static class LspFraming
{
    /// <summary>LSP base protocol 的头/体分隔符。</summary>
    public static readonly byte[] HeaderSeparator = "\r\n\r\n"u8.ToArray();

    /// <summary>
    /// 头部的上限（64 KiB）。上游用 <c>1 &lt;&lt; 16</c>。
    /// </summary>
    /// <remarks>
    /// <b>⚠️ 这个上限防的是"永不发分隔符"的服务端。</b> 一个坏掉或恶意的对端可以一直发字节而不发
    /// <c>\r\n\r\n</c>；没有上限时缓冲区会一直涨。
    /// </remarks>
    public const int MaxHeaderBytes = 1 << 16;

    /// <summary>
    /// 把一条 JSON-RPC 消息编码成一帧（<c>Content-Length: N\r\n\r\n&lt;utf-8 json&gt;</c>）。
    /// </summary>
    /// <param name="message">要序列化的消息。</param>
    /// <returns>可直接写到服务端 stdin 的字节。</returns>
    /// <remarks>
    /// <b>⚠️ <c>Content-Length</c> 数的是**字节数**，不是字符数。</b> 上游用
    /// <c>Buffer.from(json, 'utf8').length</c>。对纯 ASCII 内容两者相同，但只要有一个汉字，
    /// 字节数就是字符数的三倍——**用字符数会让对端读到一个被截断的 JSON，然后报语法错**，
    /// 而那个错看起来像"消息格式不对"。
    /// </remarks>
    public static byte[] EncodeMessage(JsonElement message)
    {
        // ⚠️ 不用 `JsonSerializer.SerializeToUtf8Bytes<T>`：它在 AOT/Trim 下触发 IL2026/IL3050，
        //    而本仓"警告即错误"。`JsonElement.WriteTo` 是**已解析文档**的原样回写，
        //    不需要类型元数据 ⇒ 两条分析器都满意，且语义上更贴切（我们只是把一棵已有的树写出去）。
        var writer = new ArrayBufferWriter<byte>();
        using (var json = new Utf8JsonWriter(writer))
        {
            message.WriteTo(json);
        }

        var body = writer.WrittenSpan.ToArray();
        var header = Encoding.ASCII.GetBytes(
            $"Content-Length: {body.Length.ToString(CultureInfo.InvariantCulture)}\r\n\r\n");

        var framed = new byte[header.Length + body.Length];
        header.CopyTo(framed, 0);
        body.CopyTo(framed, header.Length);
        return framed;
    }

    /// <summary>
    /// 把一帧的<b>头</b>与<b>体</b>分别产出（便于流式写出）。
    /// </summary>
    /// <param name="message">要序列化的消息。</param>
    /// <returns>头字节与体字节。</returns>
    /// <remarks>
    /// <b>⚠️ 与 <see cref="EncodeMessage"/> 的 <c>Content-Length</c> 必须一致。</b>
    /// 两条路径算出的数字不同，会让"用哪条路径"变成一个隐蔽的 bug 源。
    /// </remarks>
    public static (byte[] Header, byte[] Body) Frame(JsonElement message)
    {
        // ⚠️ 不用 `JsonSerializer.SerializeToUtf8Bytes<T>`：它在 AOT/Trim 下触发 IL2026/IL3050，
        //    而本仓"警告即错误"。`JsonElement.WriteTo` 是**已解析文档**的原样回写，
        //    不需要类型元数据 ⇒ 两条分析器都满意，且语义上更贴切（我们只是把一棵已有的树写出去）。
        var writer = new ArrayBufferWriter<byte>();
        using (var json = new Utf8JsonWriter(writer))
        {
            message.WriteTo(json);
        }

        var body = writer.WrittenSpan.ToArray();
        var header = Encoding.ASCII.GetBytes(
            $"Content-Length: {body.Length.ToString(CultureInfo.InvariantCulture)}\r\n\r\n");
        return (header, body);
    }

    /// <summary>
    /// 解析头部块里的 <c>Content-Length</c>（大小写不敏感）。
    /// </summary>
    /// <param name="headerText">头部块（不含末尾的分隔符）。</param>
    /// <returns>正文字节数。</returns>
    /// <exception cref="LspFramingException">当头部块缺失该字段，或值不是非负整数。</exception>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 头名要大小写不敏感。</b> 上游做的是 <c>line.slice(0, colon).trim().toLowerCase()</c>。
    /// LSP 的头部名按 HTTP 惯例是大小写不敏感的；严格按小写比会让一个规范的
    /// <c>Content-Length</c>（首字母大写）被判成"缺失"——**而那个错误看起来像对端不合规**。
    /// </para>
    /// <para>
    /// <b>⚠️ 只解析这一项，忽略其余头部</b>（如 <c>Content-Type</c>）。上游注释：*"It parses only
    /// the <c>Content-Length</c> header and ignores other headers … matching the base protocol."*
    /// </para>
    /// <para>
    /// <b>⚠️ 负数与非整数要拒绝。</b> <c>Number.isInteger</c> 不接受 <c>"12abc"</c>，也不接受 <c>1e3</c>
    /// 之外的浮点。<c>-1</c> 更必须拒绝：它会算出负的体长度，而负长度在后续的切片里
    /// 会变成"从末尾倒数"，**读出来的是一段错位的字节**。
    /// </para>
    /// </remarks>
    public static int ParseContentLength(string headerText)
    {
        ArgumentNullException.ThrowIfNull(headerText);

        foreach (var line in headerText.Split("\r\n"))
        {
            var colon = line.IndexOf(':', StringComparison.Ordinal);
            if (colon < 0) continue;

            var name = line[..colon].Trim();
            if (!name.Equals("content-length", StringComparison.OrdinalIgnoreCase)) continue;

            var raw = line[(colon + 1)..].Trim();
            if (!int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var value)
                || value < 0)
            {
                throw new LspFramingException($"invalid Content-Length header: \"{line}\"");
            }

            return value;
        }

        throw new LspFramingException($"LSP header block missing Content-Length: \"{headerText}\"");
    }
}

/// <summary>
/// 一个流式的 <c>Content-Length</c> 分帧解码器（上游 <c>MessageDecoder</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 它是**有状态**的，而状态正是这类解码器的全部难点。</b> 喂进去的字节块可以在任何位置断开：
/// 头部中间、头部与分隔符之间、正文中间。所以它必须能"记住"上一块剩下的部分，
/// 并在拿到足够字节时**刚好消费掉一帧**。
/// </para>
/// <para>
/// <b>⚠️ 一次 <c>Push</c> 可能解出多条消息。</b> 上游用 <c>for (;;)</c> 循环直到 <c>next()</c>
/// 报告"字节不够"。漏掉这个循环会让一次读到两条消息时**只处理第一条**，
/// 剩下的留在缓冲区里等下一次读——而如果对端不再发，它就永远留在那里。
/// </para>
/// </remarks>
public sealed class LspMessageDecoder
{
    private readonly int _maxMessageBytes;
    private byte[] _buffer = [];

    /// <summary>构造一个解码器。</summary>
    /// <param name="maxMessageBytes">单条消息体的上限（防内存耗尽）。</param>
    /// <exception cref="ArgumentOutOfRangeException">当上限不为正。</exception>
    /// <remarks>
    /// <b>⚠️ 上限必须为正。</b> 一个 0 上限会让**所有**消息都被判"超限"——
    /// 那看起来像"对端一直在发超长消息"，而真正的原因是配置错了。
    /// </remarks>
    public LspMessageDecoder(int maxMessageBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxMessageBytes);
        _maxMessageBytes = maxMessageBytes;
    }

    /// <summary>当前缓冲区里还未被消费的字节数（测试与诊断用）。</summary>
    public int BufferedBytes => _buffer.Length;

    /// <summary>
    /// 追加一块字节，返回现在已成帧的**所有**消息体。
    /// </summary>
    /// <param name="chunk">从服务端 stdout 读到的原始字节。</param>
    /// <returns>按到达顺序解析出的 JSON 体；可能为空。</returns>
    /// <exception cref="LspFramingException">当头部或消息体非法。</exception>
    public IReadOnlyList<JsonDocument> Push(ReadOnlySpan<byte> chunk)
    {
        _buffer = _buffer.Length == 0 ? chunk.ToArray() : [.. _buffer, .. chunk];

        var messages = new List<JsonDocument>();
        while (true)
        {
            var step = Next();
            if (step is null) break;
            messages.Add(step);
        }

        return messages;
    }

    /// <summary>解析并消费下一条完整的消息；字节不够时返回 <see langword="null"/>。</summary>
    /// <returns>解析出的 JSON 文档；或 <see langword="null"/> 表示还需要更多字节。</returns>
    private JsonDocument? Next()
    {
        var separator = _buffer.AsSpan().IndexOf(LspFraming.HeaderSeparator);
        if (separator < 0)
        {
            if (_buffer.Length > LspFraming.MaxHeaderBytes)
            {
                throw new LspFramingException(
                    $"LSP header exceeded {LspFraming.MaxHeaderBytes} bytes without a terminator");
            }

            return null;
        }

        if (separator > LspFraming.MaxHeaderBytes)
        {
            throw new LspFramingException($"LSP header exceeded {LspFraming.MaxHeaderBytes} bytes");
        }

        var headerText = Encoding.ASCII.GetString(_buffer, 0, separator);
        var contentLength = LspFraming.ParseContentLength(headerText);

        if (contentLength > _maxMessageBytes)
        {
            throw new LspFramingException(
                $"LSP message length {contentLength} exceeds the {_maxMessageBytes}-byte limit");
        }

        var bodyStart = separator + LspFraming.HeaderSeparator.Length;
        var bodyEnd = bodyStart + contentLength;
        if (_buffer.Length < bodyEnd) return null;

        var body = Encoding.UTF8.GetString(_buffer, bodyStart, contentLength);
        _buffer = _buffer[bodyEnd..];

        try
        {
            return JsonDocument.Parse(body);
        }
        catch (JsonException error)
        {
            throw new LspFramingException($"LSP message body was not valid JSON: {error.Message}");
        }
    }
}

/// <summary>LSP 分帧失败（头非法、超限、或正文不是合法 JSON）。</summary>
/// <remarks>
/// <b>⚠️ 它不是 <c>ArgumentException</c>，因为三类失败里有两类是"对端行为不端"</b>
/// （头部超限、正文非法）。用同一个类型让调用方能统一处理"这条连接坏了，得断开"，
/// 而不必分辨是参数错还是对端错。
/// </remarks>
public sealed class LspFramingException : Exception
{
    /// <summary>构造一条分帧失败。</summary>
    /// <param name="message">说明。</param>
    public LspFramingException(string message)
        : base(message)
    {
    }
}
