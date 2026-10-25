namespace Dsh.Ai.DeepSeek.Tests;

using System.Text;
using System.Text.Json;

/// <summary>SSE 分帧与解码的边界测试。</summary>
public sealed class SseTests
{
    private static async Task<List<JsonElement>> ParseAsync(
        Stream body,
        Action? activity = null,
        CancellationToken cancellationToken = default)
    {
        var events = new List<JsonElement>();
        await foreach (var item in DeepSeekSse.ParseAsync(body, activity, cancellationToken))
        {
            events.Add(item);
        }

        return events;
    }

    private static Stream Bytes(string text) => new MemoryStream(Encoding.UTF8.GetBytes(text));

    [Fact]
    public async Task Parse_HandlesLineFeedFrames()
    {
        var events = await ParseAsync(Bytes("data: {\"type\":\"ping\"}\n\n"));

        Assert.Equal("ping", Assert.Single(events).GetProperty("type").GetString());
    }

    [Fact]
    public async Task Parse_HandlesCarriageReturnLineFeedFrames()
    {
        var events = await ParseAsync(Bytes("data: {\"type\":\"ping\"}\r\n\r\n"));

        Assert.Single(events);
    }

    [Fact]
    public async Task Parse_HandlesBareCarriageReturnFrames()
    {
        var events = await ParseAsync(Bytes("data: {\"type\":\"ping\"}\r\r"));

        Assert.Single(events);
    }

    [Fact]
    public async Task Parse_DoesNotSplitCarriageReturnFromFollowingLineFeedAcrossReads()
    {
        // 每个块只有一个字节：`\r` 与紧随其后的 `\n` 必然落在不同块里。
        // 判错的话会多出一个空行，从而提前派发一个不完整的事件。
        var payload = Encoding.UTF8.GetBytes("data: {\"type\":\"ping\"}\r\n\r\n");
        var events = await ParseAsync(new ChunkedStream(payload, chunkSize: 1));

        Assert.Single(events);
    }

    [Fact]
    public async Task Parse_JoinsMultipleDataLinesWithLineFeed()
    {
        var events = await ParseAsync(Bytes("data: {\"type\":\"ping\",\ndata: \"n\":1}\n\n"));

        Assert.Equal(1, Assert.Single(events).GetProperty("n").GetInt32());
    }

    [Fact]
    public async Task Parse_StripsExactlyOneLeadingSpaceAfterColon()
    {
        var events = await ParseAsync(Bytes("data:  {\"type\":\"ping\"}\n\n"));

        // 去掉一个空格之后还剩一个，于是 JSON 前面有一个空格——`JsonDocument` 允许前导空白。
        Assert.Single(events);
    }

    [Fact]
    public async Task Parse_DispatchesNothingForUnterminatedTail()
    {
        var events = await ParseAsync(Bytes("data: {\"type\":\"ping\"}\n"));

        Assert.Empty(events);
    }

    [Fact]
    public async Task Parse_PulsesOnHeartbeatComments()
    {
        var pulses = 0;
        var events = await ParseAsync(Bytes(": ping\n\ndata: {\"type\":\"ping\"}\n\n"), () => pulses++);

        Assert.Single(events);
        // 一个心跳注释 + 一个已派发的帧。
        Assert.Equal(2, pulses);
    }

    [Fact]
    public async Task Parse_AcceptsMatchingEventName()
    {
        var events = await ParseAsync(Bytes("event: ping\ndata: {\"type\":\"ping\"}\n\n"));

        Assert.Single(events);
    }

    [Fact]
    public async Task Parse_RejectsEventNameMismatch()
    {
        var error = await Assert.ThrowsAsync<LlmError>(() => ParseAsync(
            Bytes("event: other\ndata: {\"type\":\"ping\"}\n\n")));

        Assert.Equal(DeepSeekErrorCodes.MalformedResponse, error.Code);
        Assert.Contains("event type mismatch", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Parse_RejectsInvalidJson()
    {
        var error = await Assert.ThrowsAsync<LlmError>(() => ParseAsync(Bytes("data: {oops\n\n")));

        Assert.Equal(DeepSeekErrorCodes.MalformedResponse, error.Code);
        Assert.Contains("invalid JSON", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Parse_RejectsNonObjectPayload()
    {
        var error = await Assert.ThrowsAsync<LlmError>(() => ParseAsync(Bytes("data: [1,2]\n\n")));

        Assert.Equal(DeepSeekErrorCodes.MalformedResponse, error.Code);
        Assert.Contains("expected a JSON object", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Parse_RejectsMissingType()
    {
        var error = await Assert.ThrowsAsync<LlmError>(() => ParseAsync(Bytes("data: {\"n\":1}\n\n")));

        Assert.Equal(DeepSeekErrorCodes.MalformedResponse, error.Code);
    }

    [Fact]
    public async Task Parse_RaisesInBandErrorAsProviderFailure()
    {
        var error = await Assert.ThrowsAsync<LlmError>(() => ParseAsync(
            Bytes("data: {\"type\":\"error\",\"error\":{\"type\":\"rate_limit_error\",\"message\":\"slow down\"}}\n\n")));

        Assert.Equal(DeepSeekErrorCodes.RateLimit, error.Code);
        Assert.Equal("slow down", error.Message);
        // 带内错误没有 HTTP 状态，也没有响应头。
        Assert.Null(error.Failure.Status);
    }

    [Fact]
    public async Task Parse_StripsLeadingByteOrderMark()
    {
        var payload = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes("data: {\"type\":\"ping\"}\n\n")).ToArray();
        var events = await ParseAsync(new MemoryStream(payload));

        Assert.Single(events);
    }

    [Fact]
    public async Task Parse_SurvivesMultiByteCharactersSplitAcrossReads()
    {
        // 「🌤」是 4 字节；逐字节切块会把代理对拆开。
        var payload = Encoding.UTF8.GetBytes("data: {\"type\":\"ping\",\"text\":\"🌤 晴\"}\n\n");
        var events = await ParseAsync(new ChunkedStream(payload, chunkSize: 1));

        Assert.Equal("🌤 晴", Assert.Single(events).GetProperty("text").GetString());
    }

    [Fact]
    public async Task Parse_IgnoresUnknownFieldsAndRetryHints()
    {
        var events = await ParseAsync(Bytes("id: 7\nretry: 100\ndata: {\"type\":\"ping\"}\n\n"));

        Assert.Single(events);
    }

    [Fact]
    public async Task Parse_HonoursCancellation()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ParseAsync(
            Bytes("data: {\"type\":\"ping\"}\n\n"),
            cancellationToken: cts.Token));
    }
}
