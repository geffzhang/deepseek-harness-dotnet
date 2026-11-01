namespace Dsh.Session.Json.Tests;

using Dsh.Ai;
using Dsh.Session;
using Dsh.Session.Format;
using Dsh.Session.Format.V1ToV2;

/// <summary>信封与标量载荷：键集、键序、以及那几处"存在即 true"的方向。</summary>
public sealed class SessionEventJsonTests
{
    [Fact]
    public void Encode_WritesTheEnvelopeInTheUpstreamOrder()
    {
        Assert.Equal(
            "{\"type\":\"turn/start\",\"seq\":3,\"time\":4,\"data\":{\"turn\":2}}",
            Bridge.Text(Bridge.TurnStart()));
    }

    [Fact]
    public void Encode_OmitsIgnorableWhenFalse()
    {
        // 上游的类型是字面量 true；写出 "ignorable":false 会被 v2 解码器硬拒（C154）。
        Assert.DoesNotContain("ignorable", Bridge.Text(Bridge.TurnStart(ignorable: false)));
    }

    [Fact]
    public void Encode_WritesIgnorableLastWhenTrue()
    {
        Assert.Equal(
            "{\"type\":\"turn/start\",\"seq\":3,\"time\":4,\"data\":{\"turn\":2},\"ignorable\":true}",
            Bridge.Text(Bridge.TurnStart(ignorable: true)));
    }

    [Fact]
    public void Encode_StepStartAndStepEndCarryTurnThenStep()
    {
        Assert.Equal(
            "{\"type\":\"step/start\",\"seq\":3,\"time\":4,\"data\":{\"turn\":2,\"step\":5}}",
            Bridge.Text(Bridge.StepStart()));
        Assert.Equal(
            "{\"type\":\"step/end\",\"seq\":3,\"time\":4,\"data\":{\"turn\":2,\"step\":5}}",
            Bridge.Text(Bridge.StepEnd()));
    }

    [Fact]
    public void Encode_EndSeedWithoutInheritedIsAnEmptyObject()
    {
        // 上游 { inherited?: true }：false 不是合法值，所以只能写成 {}。
        // 写成 {"inherited":false} 的后果不是报错，而是把活工作误判成种子历史。
        Assert.Equal(
            "{\"type\":\"session/end-seed\",\"seq\":3,\"time\":4,\"data\":{}}",
            Bridge.Text(Bridge.EndSeed(inherited: false)));
    }

    [Fact]
    public void Encode_EndSeedWithInheritedWritesTheMarker()
    {
        Assert.Equal(
            "{\"type\":\"session/end-seed\",\"seq\":3,\"time\":4,\"data\":{\"inherited\":true}}",
            Bridge.Text(Bridge.EndSeed(inherited: true)));
    }

    /// <summary><c>sandbox/mode</c> 的两个形态：委派标记按**在不在场**写，而不是写成布尔。</summary>
    /// <remarks>
    /// 上游的类型是 <c>source?: 'delegation'</c>——只有一个合法值，所以它只有"在"与"不在"两种
    /// 形态。写成 <c>{"source":true}</c> 是本仓唯一可能犯的错（把"只有一个值的枚举"折成布尔时
    /// 很容易顺手写出去），而它的后果不是报错，是**跨版本重放**时被判成认不出的 source。
    /// 三个模式的拼法也在这一条里一起钉住：落盘拼法是契约，写歪一个字符，日志自己读不回来。
    /// </remarks>
    [Fact]
    public void Encode_SandboxModeWritesTheWireSpellingAndOnlyTheDelegationMarker()
    {
        Assert.Equal(
            "{\"type\":\"sandbox/mode\",\"seq\":3,\"time\":4,\"data\":{\"mode\":\"read-only\"}}",
            Bridge.Text(Bridge.SandboxModeChange(SandboxMode.ReadOnly)));
        Assert.Equal(
            "{\"type\":\"sandbox/mode\",\"seq\":3,\"time\":4,\"data\":{\"mode\":\"workspace-write\",\"source\":\"delegation\"}}",
            Bridge.Text(Bridge.SandboxModeChange(SandboxMode.WorkspaceWrite, delegation: true)));
        Assert.Equal(
            "{\"type\":\"sandbox/mode\",\"seq\":3,\"time\":4,\"data\":{\"mode\":\"danger-full-access\"}}",
            Bridge.Text(Bridge.SandboxModeChange(SandboxMode.DangerFullAccess)));
    }

    [Fact]
    public void Encode_TurnEndCompletedHasOnlyKind()
    {
        Assert.Equal(
            "{\"type\":\"turn/end\",\"seq\":3,\"time\":4,\"data\":{\"turn\":2,\"reason\":{\"kind\":\"completed\"}}}",
            Bridge.Text(Bridge.TurnEnd(new CompletedTurnEnd())));
    }

    [Theory]
    [InlineData("blocked")]
    [InlineData("max-tokens")]
    [InlineData("interrupted")]
    [InlineData("forked")]
    public void Encode_TurnEndBareKindsHaveNoPayload(string expected)
    {
        TurnEndReason reason = expected switch
        {
            "blocked" => new BlockedTurnEnd(),
            "max-tokens" => new MaxTokensTurnEnd(),
            "interrupted" => new InterruptedTurnEnd(),
            _ => new ForkedTurnEnd(),
        };

        Assert.Contains($"\"reason\":{{\"kind\":\"{expected}\"}}", Bridge.Text(Bridge.TurnEnd(reason)));
    }

    [Fact]
    public void Encode_TurnEndAbortedCarriesTheDurableCause()
    {
        Assert.Equal(
            "{\"type\":\"turn/end\",\"seq\":3,\"time\":4,\"data\":{\"turn\":2,\"reason\":"
            + "{\"kind\":\"aborted\",\"reason\":{\"kind\":\"user\"}}}}",
            Bridge.Text(Bridge.TurnEnd(new AbortedTurnEnd(new UserAgentCancel()))));

        Assert.Equal(
            "{\"type\":\"turn/end\",\"seq\":3,\"time\":4,\"data\":{\"turn\":2,\"reason\":"
            + "{\"kind\":\"aborted\",\"reason\":{\"kind\":\"hook\",\"reason\":\"stop\"}}}}",
            Bridge.Text(Bridge.TurnEnd(new AbortedTurnEnd(new HookAgentCancel("stop")))));
    }

    [Fact]
    public void Encode_TurnEndErrorCarriesTheStructuredFailure()
    {
        Assert.Equal(
            "{\"type\":\"turn/end\",\"seq\":3,\"time\":4,\"data\":{\"turn\":2,\"reason\":"
            + "{\"kind\":\"error\",\"error\":{\"message\":\"boom\",\"code\":\"UNKNOWN\"}}}}",
            Bridge.Text(Bridge.TurnEnd(new ErrorTurnEnd(new LlmFailure("boom", "UNKNOWN")))));
    }

    [Fact]
    public void Encode_FailureWritesOnlyTheFieldsThatExist()
    {
        var bare = new ErrorTurnEnd(new LlmFailure("m", "QUOTA"));
        Assert.Contains("\"error\":{\"message\":\"m\",\"code\":\"QUOTA\"}}", Bridge.Text(Bridge.TurnEnd(bare)));

        var full = new ErrorTurnEnd(new LlmFailure(
            "m",
            "RATE_LIMIT",
            Status: 429,
            ProviderRetryAfterMs: 1.5,
            RequestId: new ProviderRequestId("req-1"),
            OffloadImages: 2));

        Assert.Contains(
            "\"error\":{\"message\":\"m\",\"code\":\"RATE_LIMIT\",\"status\":429,"
            + "\"providerRetryAfterMs\":1.5,\"requestId\":\"req-1\",\"offloadImages\":2}}",
            Bridge.Text(Bridge.TurnEnd(full)));
    }

    [Fact]
    public void Encode_ToolCallKeepsTheRawArgumentsString()
    {
        // arguments 是**未解析**的原始串：截断的半个工具调用也是合法输入。
        Assert.Equal(
            "{\"type\":\"tool/call\",\"seq\":3,\"time\":4,\"data\":"
            + "{\"turn\":2,\"step\":5,\"callId\":\"call-0\",\"name\":\"bash\",\"arguments\":\"{\\\"a\\\":1}\"}}",
            Bridge.Text(Bridge.ToolCall()));
    }

    [Fact]
    public void Encode_UserMessageDataIsTheMessageItself()
    {
        // 上游 'user/message': UserMessage —— data **就是**消息，没有 turn/step 外壳。
        // 照着"都包一层"的直觉写会得到一份读不回来的日志。
        Assert.Equal(
            "{\"type\":\"user/message\",\"seq\":3,\"time\":4,\"data\":"
            + "{\"content\":[{\"type\":\"text\",\"text\":\"hi\"}],"
            + "\"source\":{\"kind\":\"user\"},\"role\":\"user\",\"id\":\"mid\"},"
            + "\"surfaceOp\":\"append\"}",
            Bridge.Text(Bridge.UserMessage()));
    }

    [Fact]
    public void Encode_SourceEventSeqsComeBeforeSurfaceOp()
    {
        var @event = Bridge.UserMessage(sourceSeqs: [new SessionSeq(1), new SessionSeq(2)]);

        Assert.Equal(
            "{\"type\":\"user/message\",\"seq\":3,\"time\":4,\"data\":"
            + "{\"content\":[{\"type\":\"text\",\"text\":\"hi\"}],"
            + "\"source\":{\"kind\":\"user\"},\"role\":\"user\",\"id\":\"mid\"},"
            + "\"sourceEventSeqs\":[1,2],\"surfaceOp\":\"append\"}",
            Bridge.Text(@event));
    }

    [Fact]
    public void Encode_SourceEventSeqsStayFlatForTheEncoderToCompress()
    {
        // 压缩发生在物理编码器里（encodeSourceEventRanges）。在这一层先压一遍，
        // 就会对着已经压过的结构再压一次 —— 那是"两次落盘字节不同"的来源。
        var @event = Bridge.UserMessage(
            sourceSeqs: [new SessionSeq(1), new SessionSeq(2), new SessionSeq(3)]);

        var encoded = SessionEventJson.Encode(@event);
        Assert.Equal(
            "[1,2,3]",
            SessionJsonText.Render(encoded.Get("sourceEventSeqs")!));

        var physical = ReleasedV2SessionFormatCodec.Instance.EncodeEvent(encoded);
        Assert.Equal("[[1,3]]", SessionJsonText.Render(physical.Get("sourceEventSeqs")!));
    }

    [Fact]
    public void Encode_EmptySourceEventSeqsIsStillWritten()
    {
        // 上游的判据是 `=== undefined`，空数组照样写出 —— 它表示"引用了零个源事件"，
        // 与"没有这个字段"不同。
        Assert.Contains("\"sourceEventSeqs\":[]", Bridge.Text(Bridge.UserMessage(sourceSeqs: [])));
    }

    [Fact]
    public void Encode_ReplaceSurfaceOpIsAnObjectNotAString()
    {
        // SurfaceOp 是 readonly record struct，default 就是 Append。
        // 直接序列化结构体会得到 {"isReplace":false,...} —— 那不是上游认得的值。
        var @event = Bridge.UserMessage(
            sourceSeqs: [new SessionSeq(1)],
            op: SurfaceOp.Replace(new SessionSeq(1), new SessionSeq(1)));

        Assert.Equal(
            "{\"type\":\"user/message\",\"seq\":3,\"time\":4,\"data\":"
            + "{\"content\":[{\"type\":\"text\",\"text\":\"hi\"}],"
            + "\"source\":{\"kind\":\"user\"},\"role\":\"user\",\"id\":\"mid\"},"
            + "\"sourceEventSeqs\":[1],\"surfaceOp\":{\"op\":\"replace\",\"startSeq\":1,\"endSeq\":1}}",
            Bridge.Text(@event));
    }

    [Fact]
    public void Encode_DeveloperMessageWrapsTurnStepMessage()
    {
        Assert.Equal(
            "{\"type\":\"developer/message\",\"seq\":3,\"time\":4,\"data\":"
            + "{\"turn\":2,\"step\":5,\"message\":{\"content\":[{\"type\":\"tool-removal\","
            + "\"toolName\":\"bash\"}],\"source\":{\"kind\":\"user\"},\"role\":\"developer\","
            + "\"id\":\"dmid\"}},\"surfaceOp\":\"append\"}",
            Bridge.Text(Bridge.DeveloperMessage()));
    }

    [Fact]
    public void Encode_DeveloperMessageHeaderSeqOnlyWhenPresent()
    {
        Assert.Contains(
            "\"message\":{",
            Bridge.Text(Bridge.DeveloperMessage()));
        Assert.DoesNotContain("headerSeq", Bridge.Text(Bridge.DeveloperMessage()));

        Assert.Contains(
            "\"id\":\"dmid\"},\"headerSeq\":7}",
            Bridge.Text(Bridge.DeveloperMessage(new SessionSeq(7))));
    }

    [Fact]
    public void Encode_SystemMessageKeepsTheEmptyContentList()
    {
        // 空渲染 = "不发系统提示词"，内容块列表是空的而不是一个空文本块。
        Assert.Equal(
            "{\"type\":\"system/message\",\"seq\":3,\"time\":4,\"data\":"
            + "{\"turn\":2,\"step\":5,\"message\":{\"role\":\"system\",\"content\":[],"
            + "\"source\":{\"kind\":\"system-prompt\"},\"id\":\"smid\"}},\"surfaceOp\":\"append\"}",
            Bridge.Text(Bridge.SystemMessage(text: string.Empty)));
    }

    [Fact]
    public void Encode_ToolResultAlwaysWritesIsError()
    {
        // isError 是上游的**反例**：类型上可选，运行时必写。
        Assert.Contains(
            "\"role\":\"tool\",\"source\":{\"kind\":\"tool\",\"callId\":\"call-0\"},"
            + "\"toolCallId\":\"call-0\",\"content\":[{\"type\":\"text\",\"text\":\"done\"}],"
            + "\"isError\":false,\"id\":\"tmid\"",
            Bridge.Text(Bridge.ToolResult()));
    }

    [Fact]
    public void Encode_ToolResultOmitsErrorAndMetaWhenAbsent()
    {
        var text = Bridge.Text(Bridge.ToolResult());

        Assert.DoesNotContain("\"error\"", text);
        Assert.DoesNotContain("\"meta\"", text);
    }

    [Fact]
    public void Encode_ToolResultCarriesErrorAndMeta()
    {
        var text = Bridge.Text(Bridge.ToolResult(
            isError: true,
            error: new ToolResultError("ToolOutcomeUnknownError", "TOOL_OUTCOME_UNKNOWN"),
            meta: new Dictionary<string, object?> { ["diff"] = "--- a\n+++ b" }));

        Assert.Contains(
            "\"error\":{\"name\":\"ToolOutcomeUnknownError\",\"code\":\"TOOL_OUTCOME_UNKNOWN\"}",
            text);
        Assert.Contains("\"meta\":{\"diff\":\"--- a\\n+++ b\"}", text);
    }

    [Fact]
    public void Encode_ToolResultErrorOmitsAbsentReason()
    {
        Assert.Contains(
            "\"error\":{\"name\":\"E\",\"code\":\"C\"}",
            Bridge.Text(Bridge.ToolResult(error: new ToolResultError("E", "C"))));

        Assert.Contains(
            "\"error\":{\"name\":\"E\",\"code\":\"C\",\"reason\":\"r\"}",
            Bridge.Text(Bridge.ToolResult(error: new ToolResultError("E", "C", "r"))));
    }

    [Fact]
    public void Encode_RefusesEventSubclassesItDoesNotKnow()
    {
        // 十五种有具体 record 的事件已全部编完（h1b–h1e）；剩下 47 种插件事件走
        // UnknownSessionEvent（见 RequestJsonTests）。落到这里的只有"从别的程序集加进来的子类"，
        // 它的形状没人定义过 —— 拒绝，而不是猜一个形状写进日志。
        var plugin = new PluginEvent { Seq = Bridge.Seq, Time = 4 };

        Assert.Throws<NotSupportedException>(() => SessionEventJson.Encode(plugin));
    }

    [Fact]
    public void Encode_RejectsNull()
    {
        Assert.Throws<ArgumentNullException>(() => SessionEventJson.Encode(null!));
    }

    private sealed record PluginEvent : SessionEvent
    {
        public override string Type => "plugin/x";
    }
}
