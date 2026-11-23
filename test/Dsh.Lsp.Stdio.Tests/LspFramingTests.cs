namespace Dsh.Lsp.Stdio.Tests;

using System.Text;
using System.Text.Json;
using Dsh.Lsp.Stdio;

/// <summary>
/// LSP 报文分帧的判据（上游 <c>lsp-stdio/src/framing.ts</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 这组判据的重点是两个内存上限——它们是安全性质，不是可调参数。</b>
/// 上游注释：*"bounding the header and total message size so a hostile or broken
/// server cannot exhaust memory"*。
/// </para>
/// </remarks>
public sealed class LspFramingTests
{
    private static JsonElement Json(string text)
    {
        using var document = JsonDocument.Parse(text);
        return document.RootElement.Clone();
    }

    // ---- 编码 ----

    [Fact]
    public void EncodesWithTheByteLengthNotTheCharacterCount()
    {
        // ⚠️ 本组最要紧的一格。`Content-Length` 数的是**字节数**。
        //    "中文" 是 2 个字符、6 个 UTF-8 字节；写字符数会让对端读到一个被截断的 JSON，
        //    然后报语法错——而那个错看起来像"消息格式不对"。
        var message = Json("""{"text":"中文"}""");

        var framed = LspFraming.EncodeMessage(message);

        var header = Encoding.ASCII.GetString(framed).Split("\r\n\r\n")[0];
        var declared = int.Parse(header.Split(':')[1].Trim(), System.Globalization.CultureInfo.InvariantCulture);
        var actualBodyBytes = framed.Length - Encoding.ASCII.GetByteCount(header + "\r\n\r\n");

        Assert.Equal(actualBodyBytes, declared);
        // 字符数会小于字节数——证明这条判据不是恒真的。
        Assert.True(declared > "{\"text\":\"中文\"}".Length, "the body must be longer in bytes than in characters");
    }

    [Fact]
    public void FramesTheHeaderAndTheBodyConsistently()
    {
        // 两条路径（整帧 / 头体分开）算出的 Content-Length 必须相同。
        var message = Json("""{"a":1}""");

        var whole = LspFraming.EncodeMessage(message);
        var (header, body) = LspFraming.Frame(message);

        Assert.Equal(whole.Length, header.Length + body.Length);
        Assert.Equal(header, whole[..header.Length]);
        Assert.Equal(body, whole[header.Length..]);
    }

    [Fact]
    public void TheHeaderEndsWithTheBlankLineSeparator()
    {
        var (header, _) = LspFraming.Frame(Json("""{"a":1}"""));

        Assert.EndsWith("\r\n\r\n", Encoding.ASCII.GetString(header), StringComparison.Ordinal);
    }

    // ---- Content-Length 解析 ----

    [Fact]
    public void ParsesContentLengthCaseInsensitively()
    {
        // ⚠️ 头名按 HTTP 惯例大小写不敏感。严格按小写比会把规范的 `Content-Length`
        //    判成"缺失"，而那个错看起来像对端不合规。
        Assert.Equal(12, LspFraming.ParseContentLength("Content-Length: 12"));
        Assert.Equal(12, LspFraming.ParseContentLength("content-length: 12"));
        Assert.Equal(12, LspFraming.ParseContentLength("CONTENT-LENGTH: 12"));
    }

    [Fact]
    public void IgnoresOtherHeaders()
    {
        // 只解析这一项，别的头部要忽略（base protocol 允许 Content-Type 等）。
        var header = "Content-Type: application/vscode-jsonrpc; charset=utf-8\r\nContent-Length: 42";

        Assert.Equal(42, LspFraming.ParseContentLength(header));
    }

    [Fact]
    public void ToleratesSurroundingWhitespaceInTheValue()
    {
        Assert.Equal(7, LspFraming.ParseContentLength("Content-Length:    7   "));
    }

    [Fact]
    public void RejectsAMissingContentLength()
    {
        Assert.Throws<LspFramingException>(
            () => LspFraming.ParseContentLength("Content-Type: text/plain"));
    }

    [Fact]
    public void RejectsANonNumericValue()
    {
        Assert.Throws<LspFramingException>(
            () => LspFraming.ParseContentLength("Content-Length: 12abc"));
        Assert.Throws<LspFramingException>(
            () => LspFraming.ParseContentLength("Content-Length: abc"));
    }

    [Fact]
    public void RejectsANegativeValue()
    {
        // ⚠️ 负数会算出负的体长度，而负长度在切片里会变成"从末尾倒数"——
        //    读出来的是一段错位的字节。
        Assert.Throws<LspFramingException>(
            () => LspFraming.ParseContentLength("Content-Length: -1"));
    }

    [Fact]
    public void AcceptsZero()
    {
        // 0 是合法的（空正文的帧）。上游的判定是 `value < 0` 才拒。
        Assert.Equal(0, LspFraming.ParseContentLength("Content-Length: 0"));
    }

    // ---- 解码：单帧 ----

    [Fact]
    public void DecodesASingleFrame()
    {
        var decoder = new LspMessageDecoder(maxMessageBytes: 1 << 20);
        var framed = Frame("""{"jsonrpc":"2.0","id":1}""");

        var messages = decoder.Push(framed);

        var only = Assert.Single(messages);
        Assert.Equal("2.0", only.RootElement.GetProperty("jsonrpc").GetString());
        only.Dispose();
    }

    [Fact]
    public void ReturnsNothingUntilTheFrameIsComplete()
    {
        // ⚠️ 状态机的核心：字节不够时返回空，不能抛也不能返回半条。
        var decoder = new LspMessageDecoder(maxMessageBytes: 1 << 20);
        var framed = Frame("""{"a":1}""");

        // 只喂头部的一半。
        Assert.Empty(decoder.Push(framed[..5]));
        // 再喂到"头完整、体还不够"。
        var headerEnd = IndexOf(framed, "\r\n\r\n"u8.ToArray()) + 4;
        var partial = decoder.Push(framed[5..Math.Min(headerEnd + 1, framed.Length)]);
        Assert.Empty(partial);
    }

    [Fact]
    public void DecodesAFrameSplitAcrossManyChunks()
    {
        // ⚠️ 逐字节喂：每次只给 1 个字节。
        var decoder = new LspMessageDecoder(maxMessageBytes: 1 << 20);
        var framed = Frame("""{"a":1,"b":"hello"}""");

        var collected = new List<JsonDocument>();
        foreach (var b in framed)
        {
            collected.AddRange(decoder.Push([b]));
        }

        var only = Assert.Single(collected);
        Assert.Equal(1, only.RootElement.GetProperty("a").GetInt32());
        only.Dispose();
    }

    [Fact]
    public void DecodesTwoFramesArrivingInOneChunk()
    {
        // ⚠️ 一次 Push 可能解出多条。漏掉循环会让第二条永远留在缓冲区里。
        var decoder = new LspMessageDecoder(maxMessageBytes: 1 << 20);
        byte[] combined = [.. Frame("""{"n":1}"""), .. Frame("""{"n":2}""")];

        var messages = decoder.Push(combined);

        Assert.Equal(2, messages.Count);
        Assert.Equal(1, messages[0].RootElement.GetProperty("n").GetInt32());
        Assert.Equal(2, messages[1].RootElement.GetProperty("n").GetInt32());
        foreach (var m in messages) m.Dispose();
    }

    [Fact]
    public void ConsumesExactlyOneFrameAndLeavesTheRestBuffered()
    {
        // 第二条只有半个身子 ⇒ 解出第一条、缓冲区留下前半条。
        var decoder = new LspMessageDecoder(maxMessageBytes: 1 << 20);
        var second = Frame("""{"n":2}""");
        byte[] combined = [.. Frame("""{"n":1}"""), .. second[..8]];

        var messages = decoder.Push(combined);

        Assert.Single(messages);
        Assert.True(decoder.BufferedBytes > 0, "the partial second frame must stay buffered");
        messages[0].Dispose();
    }

    // ---- 解码：两个上限 ----

    [Fact]
    public void RejectsAMessageLargerThanTheConfiguredLimit()
    {
        // ⚠️ 上限是安全性质：没有它，一个恶意的对端可以用一条超长消息把进程 OOM 掉。
        var decoder = new LspMessageDecoder(maxMessageBytes: 16);
        var framed = Frame("""{"padding":"0123456789012345678901234567890123456789"}""");

        var error = Assert.Throws<LspFramingException>(() => decoder.Push(framed));
        Assert.Contains("exceeds", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RejectsAHeaderThatNeverTerminates()
    {
        // ⚠️ 另一个上限：头部永不结束。没有它，缓冲区会一直被喂大。
        var decoder = new LspMessageDecoder(maxMessageBytes: 1 << 20);
        var endless = new byte[LspFraming.MaxHeaderBytes + 1];
        Array.Fill(endless, (byte)'A');

        var error = Assert.Throws<LspFramingException>(() => decoder.Push(endless));
        Assert.Contains("header exceeded", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AHeaderExactlyAtTheLimitIsStillAcceptedWhenItTerminates()
    {
        // 边界：分隔符正好落在上限处是合法的（上游判的是 `separator > MAX`）。
        var decoder = new LspMessageDecoder(maxMessageBytes: 1 << 20);
        var padding = LspFraming.MaxHeaderBytes - "Content-Length: 2\r\n\r\n".Length;
        var header = "X-Pad: " + new string('p', padding - "X-Pad: ".Length - 2) + "\r\n";
        // 让头部总长恰为上限（含分隔符）。
        header = header[..(LspFraming.MaxHeaderBytes - "Content-Length: 2\r\n\r\n".Length)];
        var framed = Encoding.ASCII.GetBytes(header + "Content-Length: 2\r\n\r\n{}");

        var messages = decoder.Push(framed);

        var only = Assert.Single(messages);
        only.Dispose();
    }

    [Fact]
    public void RejectsANonJsonBody()
    {
        var decoder = new LspMessageDecoder(maxMessageBytes: 1 << 20);
        var framed = Frame("not json at all");

        var error = Assert.Throws<LspFramingException>(() => decoder.Push(framed));
        Assert.Contains("not valid JSON", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RejectsANonPositiveLimitAtConstruction()
    {
        // 0 上限会让所有消息都判"超限"——看起来像对端一直在发超长消息，其实是配置错。
        Assert.Throws<ArgumentOutOfRangeException>(() => new LspMessageDecoder(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new LspMessageDecoder(-1));
    }

    [Fact]
    public void HandlesAMultibyteBody()
    {
        // 中文正文：Content-Length 必须是字节数，解码也必须按字节切。
        var decoder = new LspMessageDecoder(maxMessageBytes: 1 << 20);
        var framed = Frame("""{"text":"中文内容"}""");

        var messages = decoder.Push(framed);

        var only = Assert.Single(messages);
        Assert.Equal("中文内容", only.RootElement.GetProperty("text").GetString());
        only.Dispose();
    }

    // ---- 辅助 ----

    /// <summary>用被测的编码器生成一帧（正文是原样的 UTF-8 文本）。</summary>
    private static byte[] Frame(string body)
    {
        var bodyBytes = Encoding.UTF8.GetBytes(body);
        var header = Encoding.ASCII.GetBytes($"Content-Length: {bodyBytes.Length}\r\n\r\n");
        byte[] framed = [.. header, .. bodyBytes];
        return framed;
    }

    private static int IndexOf(byte[] haystack, byte[] needle)
    {
        for (var i = 0; i <= haystack.Length - needle.Length; i++)
        {
            var hit = true;
            for (var j = 0; j < needle.Length; j++)
            {
                if (haystack[i + j] != needle[j]) { hit = false; break; }
            }

            if (hit) return i;
        }

        return -1;
    }
}
