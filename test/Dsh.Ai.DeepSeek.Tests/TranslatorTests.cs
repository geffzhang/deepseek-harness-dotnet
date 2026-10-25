namespace Dsh.Ai.DeepSeek.Tests;

using System.Text.Json;

/// <summary>流翻译的块序、累计与终态校验。</summary>
public sealed class TranslatorTests
{
    private const string Start = "{\"type\":\"message_start\",\"message\":{\"usage\":{\"input_tokens\":5}}}";
    private const string Stop = "{\"type\":\"message_stop\"}";

    private static string Describe(StreamChunk chunk) => chunk switch
    {
        BlockStartChunk start => $"start:{start.Index}:{start.BlockType}",
        TextDeltaChunk text => $"text:{text.Index}:{text.Text}",
        ReasoningDeltaChunk reasoning => $"reasoning:{reasoning.Index}:{reasoning.Text}",
        ToolCallDeltaChunk call => $"call:{call.Index}:{call.Id.Value}:{call.Name ?? "<none>"}:{call.ArgumentsDelta}",
        BlockEndChunk end => $"end:{end.Index}:{DescribeBlock(end.Block)}",
        UsageChunk usage => $"usage:{usage.Usage.InputTokens}/{usage.Usage.OutputTokens}/{usage.Usage.TotalTokens}",
        FinishChunk finish => $"finish:{finish.Reason.Kind}",
        _ => chunk.Type,
    };

    private static string DescribeBlock(ContentBlock block) => block switch
    {
        TextBlock text => $"text({text.Text})",
        ReasoningBlock reasoning => $"reasoning({reasoning.Text})",
        ToolCallBlock call => $"tool-call({call.Id.Value},{call.Name},{call.Arguments})",
        _ => block.Type,
    };

    private static async Task<List<string>> RunAsync(params string[] events)
    {
        var chunks = await Collect.AllAsync(DeepSeekTranslator.TranslateAsync(
            Events.Of(events),
            Fixtures.Flash));
        return [.. chunks.Select(Describe)];
    }

    private static async Task<LlmError> FailsAsync(params string[] events) =>
        await Assert.ThrowsAsync<LlmError>(() => RunAsync(events));

    [Fact]
    public async Task Translate_EmitsStartDeltaEndUsageFinish()
    {
        var chunks = await RunAsync(
            Start,
            "{\"type\":\"content_block_start\",\"index\":0,\"content_block\":{\"type\":\"text\",\"text\":\"\"}}",
            "{\"type\":\"content_block_delta\",\"index\":0,\"delta\":{\"type\":\"text_delta\",\"text\":\"Hel\"}}",
            "{\"type\":\"content_block_delta\",\"index\":0,\"delta\":{\"type\":\"text_delta\",\"text\":\"lo\"}}",
            "{\"type\":\"content_block_stop\",\"index\":0}",
            "{\"type\":\"message_delta\",\"delta\":{\"stop_reason\":\"end_turn\"},\"usage\":{\"output_tokens\":2}}",
            Stop);

        Assert.Equal(
            ["start:0:text", "text:0:Hel", "text:0:lo", "end:0:text(Hello)", "usage:5/2/7", "finish:stop"],
            chunks);
    }

    [Fact]
    public async Task Translate_UsesArrivalOrderForLocalBlockIndex()
    {
        var chunks = await RunAsync(
            Start,
            "{\"type\":\"content_block_start\",\"index\":7,\"content_block\":{\"type\":\"text\",\"text\":\"a\"}}",
            "{\"type\":\"content_block_stop\",\"index\":7}",
            "{\"type\":\"content_block_start\",\"index\":2,\"content_block\":{\"type\":\"text\",\"text\":\"b\"}}",
            "{\"type\":\"content_block_stop\",\"index\":2}",
            "{\"type\":\"message_delta\",\"delta\":{\"stop_reason\":\"end_turn\"}}",
            Stop);

        // 线上 7 在前、2 在后，本地必须是 0、1。
        Assert.Equal(
            ["start:0:text", "text:0:a", "end:0:text(a)", "start:1:text", "text:1:b", "end:1:text(b)",
             "usage:5/0/5", "finish:stop"],
            chunks);
    }

    [Fact]
    public async Task Translate_EmitsBlockTextImmediatelyAfterStart()
    {
        var chunks = await RunAsync(
            Start,
            "{\"type\":\"content_block_start\",\"index\":0,\"content_block\":{\"type\":\"text\",\"text\":\"seed\"}}",
            "{\"type\":\"content_block_stop\",\"index\":0}",
            "{\"type\":\"message_delta\",\"delta\":{\"stop_reason\":\"end_turn\"}}",
            Stop);

        Assert.Equal(["start:0:text", "text:0:seed", "end:0:text(seed)", "usage:5/0/5", "finish:stop"], chunks);
    }

    [Fact]
    public async Task Translate_EmitsEmptyArgumentsDeltaForToolUse()
    {
        var chunks = await RunAsync(
            Start,
            "{\"type\":\"content_block_start\",\"index\":0,\"content_block\":"
            + "{\"type\":\"tool_use\",\"id\":\"call-1\",\"name\":\"get_weather\",\"input\":{}}}",
            "{\"type\":\"content_block_stop\",\"index\":0}",
            "{\"type\":\"message_delta\",\"delta\":{\"stop_reason\":\"tool_use\"}}",
            Stop);

        Assert.Equal(
            ["start:0:tool-call", "call:0:call-1:get_weather:", "end:0:tool-call(call-1,get_weather,{})",
             "usage:5/0/5", "finish:tool-calls"],
            chunks);
    }

    [Fact]
    public async Task Translate_AccumulatesToolArgumentsIntoBlockEnd()
    {
        var chunks = await RunAsync(
            Start,
            "{\"type\":\"content_block_start\",\"index\":0,\"content_block\":"
            + "{\"type\":\"tool_use\",\"id\":\"call-1\",\"name\":\"get_weather\",\"input\":{}}}",
            "{\"type\":\"content_block_delta\",\"index\":0,\"delta\":"
            + "{\"type\":\"input_json_delta\",\"partial_json\":\"{\\\"city\\\":\"}}",
            "{\"type\":\"content_block_delta\",\"index\":0,\"delta\":"
            + "{\"type\":\"input_json_delta\",\"partial_json\":\"\\\"Paris\\\"}\"}}",
            "{\"type\":\"content_block_stop\",\"index\":0}",
            "{\"type\":\"message_delta\",\"delta\":{\"stop_reason\":\"tool_use\"}}",
            Stop);

        Assert.Equal(
            ["start:0:tool-call", "call:0:call-1:get_weather:", "call:0:call-1:<none>:{\"city\":",
             "call:0:call-1:<none>:\"Paris\"}", "end:0:tool-call(call-1,get_weather,{\"city\":\"Paris\"})",
             "usage:5/0/5", "finish:tool-calls"],
            chunks);
    }

    [Fact]
    public async Task Translate_KeepsDeclaredInputWhenNoArgumentDeltaArrives()
    {
        var chunks = await RunAsync(
            Start,
            "{\"type\":\"content_block_start\",\"index\":0,\"content_block\":"
            + "{\"type\":\"tool_use\",\"id\":\"call-1\",\"name\":\"noop\",\"input\":{\"a\":1}}}",
            "{\"type\":\"content_block_stop\",\"index\":0}",
            "{\"type\":\"message_delta\",\"delta\":{\"stop_reason\":\"tool_use\"}}",
            Stop);

        Assert.Contains("end:0:tool-call(call-1,noop,{\"a\":1})", chunks);
    }

    [Fact]
    public async Task Translate_AccumulatesSignatureWithoutEmittingChunk()
    {
        var chunks = await RunAsync(
            Start,
            "{\"type\":\"content_block_start\",\"index\":0,\"content_block\":"
            + "{\"type\":\"thinking\",\"thinking\":\"\"}}",
            "{\"type\":\"content_block_delta\",\"index\":0,\"delta\":"
            + "{\"type\":\"thinking_delta\",\"thinking\":\"hm\"}}",
            "{\"type\":\"content_block_delta\",\"index\":0,\"delta\":"
            + "{\"type\":\"signature_delta\",\"signature\":\"ab\"}}",
            "{\"type\":\"content_block_delta\",\"index\":0,\"delta\":"
            + "{\"type\":\"signature_delta\",\"signature\":\"cd\"}}",
            "{\"type\":\"content_block_stop\",\"index\":0}",
            "{\"type\":\"message_delta\",\"delta\":{\"stop_reason\":\"end_turn\"}}",
            Stop);

        Assert.Equal(
            ["start:0:reasoning", "reasoning:0:hm", "end:0:reasoning(hm)", "usage:5/0/5", "finish:stop"],
            chunks);
    }

    [Fact]
    public async Task Translate_CarriesSignaturesIntoReplayEnvelope()
    {
        var chunks = await Collect.AllAsync(DeepSeekTranslator.TranslateAsync(
            Events.Of(
                Start,
                "{\"type\":\"content_block_start\",\"index\":0,\"content_block\":"
                + "{\"type\":\"thinking\",\"thinking\":\"hm\",\"signature\":\"sig\"}}",
                "{\"type\":\"content_block_stop\",\"index\":0}",
                "{\"type\":\"message_delta\",\"delta\":{\"stop_reason\":\"end_turn\"}}",
                Stop),
            Fixtures.Flash));

        var finish = Assert.IsType<FinishChunk>(chunks[^1]);
        var envelope = Assert.IsType<ReplayEnvelope>(finish.ReplayState);
        var response = Assert.IsType<DeepSeekReplayResponse>(envelope.Response);
        Assert.Equal(Fixtures.Flash, response.Model);
        Assert.Equal(1, response.Version);
        Assert.Equal("deepseek-messages", response.Kind);
        var block = Assert.IsType<DeepSeekReplayBlock>(Assert.Single(envelope.Blocks!));
        Assert.Equal("sig", block.Signature);
    }

    [Fact]
    public async Task Translate_AccumulatesUsageAndCacheInTotal()
    {
        var chunks = await RunAsync(
            "{\"type\":\"message_start\",\"message\":{\"usage\":{\"input_tokens\":10,\"cache_read_input_tokens\":3}}}",
            "{\"type\":\"content_block_start\",\"index\":0,\"content_block\":{\"type\":\"text\",\"text\":\"x\"}}",
            "{\"type\":\"content_block_stop\",\"index\":0}",
            "{\"type\":\"message_delta\",\"delta\":{\"stop_reason\":\"end_turn\"},"
            + "\"usage\":{\"output_tokens\":4,\"cache_creation_input_tokens\":2}}",
            Stop);

        Assert.Contains("usage:10/4/19", chunks);
    }

    [Theory]
    [InlineData("end_turn", "stop")]
    [InlineData("stop_sequence", "stop")]
    [InlineData("tool_use", "tool-calls")]
    [InlineData("max_tokens", "max-tokens")]
    public async Task Translate_MapsStopReasons(string wire, string kind)
    {
        var chunks = await RunAsync(
            Start,
            "{\"type\":\"content_block_start\",\"index\":0,\"content_block\":{\"type\":\"text\",\"text\":\"x\"}}",
            "{\"type\":\"content_block_stop\",\"index\":0}",
            "{\"type\":\"message_delta\",\"delta\":{\"stop_reason\":\"" + wire + "\"}}",
            Stop);

        Assert.Equal($"finish:{kind}", chunks[^1]);
    }

    [Fact]
    public async Task Translate_RejectsUnknownStopReason()
    {
        var error = await FailsAsync(
            Start,
            "{\"type\":\"content_block_start\",\"index\":0,\"content_block\":{\"type\":\"text\",\"text\":\"x\"}}",
            "{\"type\":\"content_block_stop\",\"index\":0}",
            "{\"type\":\"message_delta\",\"delta\":{\"stop_reason\":\"pause\"}}",
            Stop);

        Assert.Equal(DeepSeekErrorCodes.MalformedResponse, error.Code);
        Assert.Contains("unsupported stop reason", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Translate_RejectsDuplicateMessageStart()
    {
        var error = await FailsAsync(Start, Start, Stop);

        Assert.Contains("duplicate message_start", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Translate_RejectsContentBeforeMessageStart()
    {
        var error = await FailsAsync(
            "{\"type\":\"content_block_start\",\"index\":0,\"content_block\":{\"type\":\"text\",\"text\":\"x\"}}",
            Stop);

        Assert.Contains("event precedes message_start", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Translate_RejectsRepeatedWireIndex()
    {
        var error = await FailsAsync(
            Start,
            "{\"type\":\"content_block_start\",\"index\":0,\"content_block\":{\"type\":\"text\",\"text\":\"a\"}}",
            "{\"type\":\"content_block_start\",\"index\":0,\"content_block\":{\"type\":\"text\",\"text\":\"b\"}}",
            Stop);

        Assert.Contains("repeats an index", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Translate_RejectsDeltaForUnknownBlock()
    {
        var error = await FailsAsync(
            Start,
            "{\"type\":\"content_block_delta\",\"index\":0,\"delta\":{\"type\":\"text_delta\",\"text\":\"x\"}}",
            Stop);

        Assert.Contains("without an open block", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Translate_RejectsDeltaAfterBlockClosed()
    {
        var error = await FailsAsync(
            Start,
            "{\"type\":\"content_block_start\",\"index\":0,\"content_block\":{\"type\":\"text\",\"text\":\"a\"}}",
            "{\"type\":\"content_block_stop\",\"index\":0}",
            "{\"type\":\"content_block_delta\",\"index\":0,\"delta\":{\"type\":\"text_delta\",\"text\":\"b\"}}",
            Stop);

        Assert.Contains("without an open block", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Translate_RejectsMismatchedDeltaKind()
    {
        var error = await FailsAsync(
            Start,
            "{\"type\":\"content_block_start\",\"index\":0,\"content_block\":{\"type\":\"text\",\"text\":\"\"}}",
            "{\"type\":\"content_block_delta\",\"index\":0,\"delta\":"
            + "{\"type\":\"thinking_delta\",\"thinking\":\"x\"}}",
            Stop);

        Assert.Contains("unsupported delta thinking_delta for text", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Translate_RejectsEmptyToolIdentity()
    {
        var error = await FailsAsync(
            Start,
            "{\"type\":\"content_block_start\",\"index\":0,\"content_block\":"
            + "{\"type\":\"tool_use\",\"id\":\"\",\"name\":\"x\",\"input\":{}}}",
            Stop);

        Assert.Contains("empty tool identity", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Translate_RejectsUnsupportedBlockKind()
    {
        var error = await FailsAsync(
            Start,
            "{\"type\":\"content_block_start\",\"index\":0,\"content_block\":{\"type\":\"image\"}}",
            Stop);

        Assert.Equal(DeepSeekErrorCodes.UnsupportedContent, error.Code);
        Assert.Contains("does not support response block image", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Translate_RejectsStopWithoutReason()
    {
        var error = await FailsAsync(
            Start,
            "{\"type\":\"content_block_start\",\"index\":0,\"content_block\":{\"type\":\"text\",\"text\":\"x\"}}",
            "{\"type\":\"content_block_stop\",\"index\":0}",
            Stop);

        Assert.Contains("without settled blocks and stop reason", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Translate_RejectsStopWithOpenBlock()
    {
        var error = await FailsAsync(
            Start,
            "{\"type\":\"content_block_start\",\"index\":0,\"content_block\":{\"type\":\"text\",\"text\":\"x\"}}",
            "{\"type\":\"message_delta\",\"delta\":{\"stop_reason\":\"end_turn\"}}",
            Stop);

        Assert.Contains("without settled blocks and stop reason", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Translate_RaisesEmptyResponseForZeroBlocksAndStop()
    {
        var error = await FailsAsync(
            Start,
            "{\"type\":\"message_delta\",\"delta\":{\"stop_reason\":\"end_turn\"}}",
            Stop);

        Assert.Equal(LlmErrorCodes.EmptyResponse, error.Code);
    }

    [Fact]
    public async Task Translate_DoesNotRaiseEmptyResponseForToolCallsReason()
    {
        var chunks = await RunAsync(
            Start,
            "{\"type\":\"message_delta\",\"delta\":{\"stop_reason\":\"tool_use\"}}",
            Stop);

        Assert.Equal(["usage:5/0/5", "finish:tool-calls"], chunks);
    }

    [Fact]
    public async Task Translate_RejectsInvalidToolJsonAtStop()
    {
        var error = await FailsAsync(
            Start,
            "{\"type\":\"content_block_start\",\"index\":0,\"content_block\":"
            + "{\"type\":\"tool_use\",\"id\":\"call-1\",\"name\":\"t\",\"input\":{}}}",
            "{\"type\":\"content_block_delta\",\"index\":0,\"delta\":"
            + "{\"type\":\"input_json_delta\",\"partial_json\":\"{oops\"}}",
            "{\"type\":\"content_block_stop\",\"index\":0}",
            "{\"type\":\"message_delta\",\"delta\":{\"stop_reason\":\"tool_use\"}}",
            Stop);

        Assert.Contains("tool input is invalid JSON", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Translate_SkipsToolJsonValidationWhenTruncated()
    {
        // 截断的回合允许留下半截参数：装配器会统一丢掉这些块。
        var chunks = await RunAsync(
            Start,
            "{\"type\":\"content_block_start\",\"index\":0,\"content_block\":"
            + "{\"type\":\"tool_use\",\"id\":\"call-1\",\"name\":\"t\",\"input\":{}}}",
            "{\"type\":\"content_block_delta\",\"index\":0,\"delta\":"
            + "{\"type\":\"input_json_delta\",\"partial_json\":\"{oops\"}}",
            "{\"type\":\"content_block_stop\",\"index\":0}",
            "{\"type\":\"message_delta\",\"delta\":{\"stop_reason\":\"max_tokens\"}}",
            Stop);

        Assert.Equal("finish:max-tokens", chunks[^1]);
    }

    [Theory]
    [InlineData("-1")]
    [InlineData("1.5")]
    [InlineData("\"0\"")]
    public async Task Translate_RejectsInvalidBlockIndex(string index)
    {
        var error = await FailsAsync(
            Start,
            "{\"type\":\"content_block_start\",\"index\":" + index
            + ",\"content_block\":{\"type\":\"text\",\"text\":\"x\"}}",
            Stop);

        Assert.Contains("invalid block index", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Translate_RejectsNegativeUsage()
    {
        var error = await FailsAsync(
            "{\"type\":\"message_start\",\"message\":{\"usage\":{\"input_tokens\":-1}}}",
            Stop);

        Assert.Contains("invalid input_tokens", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Translate_RejectsMissingUsageAtMessageStart()
    {
        var error = await FailsAsync(
            "{\"type\":\"message_start\",\"message\":{}}",
            Stop);

        Assert.Contains("expected a JSON object", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Translate_ThrowsStreamClosedWhenMessageStopIsMissing()
    {
        var error = await FailsAsync(
            Start,
            "{\"type\":\"content_block_start\",\"index\":0,\"content_block\":{\"type\":\"text\",\"text\":\"x\"}}",
            "{\"type\":\"content_block_stop\",\"index\":0}");

        Assert.Equal(DeepSeekErrorCodes.StreamClosed, error.Code);
    }

    [Fact]
    public async Task Translate_IgnoresUnknownEventTypes()
    {
        var chunks = await RunAsync(
            Start,
            "{\"type\":\"ping\"}",
            "{\"type\":\"content_block_start\",\"index\":0,\"content_block\":{\"type\":\"text\",\"text\":\"x\"}}",
            "{\"type\":\"content_block_stop\",\"index\":0}",
            "{\"type\":\"message_delta\",\"delta\":{\"stop_reason\":\"end_turn\"}}",
            Stop);

        Assert.Equal(["start:0:text", "text:0:x", "end:0:text(x)", "usage:5/0/5", "finish:stop"], chunks);
    }
}
