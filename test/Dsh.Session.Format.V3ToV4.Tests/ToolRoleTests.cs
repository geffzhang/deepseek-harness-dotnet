namespace Dsh.Session.Format.V3ToV4.Tests;

using Dsh.Session.Format;
using Dsh.Session.Format.V3ToV4;
using Xunit;

/// <summary>一等 tool 角色消息的提升与校验（上游 <c>tool-role.spec.ts</c>，40 条）。</summary>
public sealed class ToolRoleTests
{
    private static SessionJsonObject WrapperMessage(string callId = "call-1", string text = "result") => V4.O(
        $$"""
        {"id":"tool-result-{{callId}}","role":"user","source":{"kind":"tool","callId":"{{callId}}"},
         "content":[{"type":"tool-result","toolCallId":"{{callId}}","isError":false,
                     "content":[{"type":"text","text":"{{text}}"}]}]}
        """);

    private static SessionJsonObject FirstClassMessage(string callId = "call-1", string text = "result") => V4.O(
        $$"""
        {"id":"tool-result-{{callId}}","role":"tool","source":{"kind":"tool","callId":"{{callId}}"},
         "toolCallId":"{{callId}}","content":[{"type":"text","text":"{{text}}"}],"isError":false}
        """);

    /// <summary>同一条一等消息，但按上游写者（<c>createToolResultMessage</c>）的键序。</summary>
    /// <remarks>
    /// 上游那两条 <c>lifts a released wrapper…</c> 用的是 <c>toEqual</c>，**不判键序**；
    /// 键序由 <c>serializes lifted result fields in current writer order</c> 单独守。
    /// 本仓的比较是渲染成文本再比，天然带键序，所以期望值只能取写者序——
    /// 这是把上游两条断言合到一条里的唯一诚实写法。
    /// </remarks>
    private static SessionJsonObject LiftedMessage(string callId = "call-1", string text = "result") => V4.O(
        $$"""
        {"role":"tool","source":{"kind":"tool","callId":"{{callId}}"},"toolCallId":"{{callId}}",
         "content":[{"type":"text","text":"{{text}}"}],"isError":false,"id":"tool-result-{{callId}}"}
        """);

    /// <summary>把一段消息字面量包进 <c>tool/result</c> 事件。</summary>
    /// <remarks>
    /// 这里刻意用拼接而不是 <c>$$"""…{{message}}}"""</c>：消息本身几乎都以 <c>}</c> 收尾，
    /// 内插结束的 <c>}}</c> 会和它连成一段纯右大括号，编译器会把它读成内容而报 CS9007。
    /// </remarks>
    private static SessionFormatEvent Row(string message) =>
        V4.Event("tool/result", 0, V4.O("""{"turn":1,"step":1,"message":""" + message + "}"));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SerializesLiftedResultFieldsInCurrentWriterOrder(bool isError)
    {
        // 上游 `createToolResultMessage` 的键序是 role, source, toolCallId, content, isError, id
        // （`createMessage` 先摊开输入、再把 id 放到最后）。
        var content = """[{"type":"text","text":"result"}]""";
        var expected = V4.O($$"""
            {"role":"tool","source":{"kind":"tool","callId":"call-1"},"toolCallId":"call-1",
             "content":{{content}},"isError":{{(isError ? "true" : "false")}},"id":"tool-result-call-1"}
            """);
        var row = Row($$"""
            {"id":"tool-result-call-1","role":"user","source":{"kind":"tool","callId":"call-1"},
             "content":[{"type":"tool-result","toolCallId":"call-1","content":{{content}},"isError":{{(isError ? "true" : "false")}}}]}
            """);
        var target = (SessionJsonObject)((SessionJsonObject)V4ToolRole.LiftToolResult(row).Data).Get("message")!;
        Assert.Equal(SessionJsonText.Render(expected), SessionJsonText.Render(target));
    }

    [Theory]
    [InlineData("undefined")]
    [InlineData("false")]
    [InlineData("true")]
    public void PreservesOuterFieldsWithoutActivatingTheirTargetNames(string isError)
    {
        var flag = isError == "undefined" ? string.Empty : $$""","isError":{{isError}}""";
        // 注意 `{{flag}}}]`：内插之后要先关掉 tool-result 对象、再关掉外层 content 数组。
        var message = $$"""
            {"__proto__":{"saved":"prototype"},"constructor":{"saved":"constructor"},"extension":{"saved":true},
             "id":"tool-result-call-1","role":"user","source":{"kind":"tool","callId":"call-1"},
             "content":[{"type":"tool-result","toolCallId":"call-1","content":[{"type":"text","text":"result"}]{{flag}}}],
             "toolCallId":"call-1"{{flag}}}
            """;
        var row = V4.Event("tool/result", 0, V4.O("""{"turn":1,"step":1,"message":""" + message + "}"), V4.Append());
        var before = SessionJsonText.Render(row);
        var lifted = V4ToolRole.LiftToolResult(row);
        var target = (SessionJsonObject)((SessionJsonObject)lifted.Data).Get("message")!;

        Assert.Equal("tool-result-call-1", ((SessionJsonString)target.Get("id")!).Value);
        Assert.Equal("tool", ((SessionJsonString)target.Get("role")!).Value);
        Assert.Equal("call-1", ((SessionJsonString)target.Get("toolCallId")!).Value);
        Assert.Equal(V4.O("""{"kind":"tool","callId":"call-1"}"""), target.Get("source"));
        Assert.Equal(V4.Arr(V4.O("""{"type":"text","text":"result"}""")), target.Get("content"));
        Assert.Equal("call-1", ((SessionJsonString)target.Get("plugin:message:toolCallId")!).Value);
        Assert.Equal(V4.O("""{"saved":"prototype"}"""), target.Get("plugin:message:__proto__"));
        Assert.Equal(V4.O("""{"saved":"constructor"}"""), target.Get("plugin:message:constructor"));
        Assert.Equal(V4.O("""{"saved":true}"""), target.Get("plugin:message:extension"));
        Assert.Equal(isError != "undefined", target.ContainsKey("plugin:message:isError"));
        Assert.Equal(isError != "undefined", target.ContainsKey("isError"));
        if (isError != "undefined")
        {
            Assert.Equal(V4.J(isError), target.Get("isError"));
            Assert.Equal(V4.J(isError), target.Get("plugin:message:isError"));
        }

        Assert.Equal(before, SessionJsonText.Render(row));
        Assert.Equal(
            SessionJsonText.Render(lifted),
            SessionJsonText.Render(ReleasedV4SessionFormatCodec.Instance.EncodeEvent(lifted)));
    }

    // 上游的第三个参数是 JS 值（`false` / `undefined`），不是字符串；这里用 JSON 片段表达，
    // `null` 表示"这条消息根本没有 isError"。第一个参数同理，`'other-call'` 是字符串值。
    [Theory]
    [InlineData("toolCallId", "\"other-call\"", "false")]
    [InlineData("isError", "true", "false")]
    [InlineData("isError", "true", null)]
    [InlineData("isError", "\"false\"", "false")]
    public void KeepsOuterDataSeparateFromTheInterpretedResult(string field, string value, string? isErrorJson)
    {
        var flag = isErrorJson is null ? string.Empty : ",\"isError\":" + isErrorJson;
        var message = """
            {"id":"tool-result-call-1","role":"user","source":{"kind":"tool","callId":"call-1"},
             "content":[{"type":"tool-result","toolCallId":"call-1","content":[]@flag@}],
             "@field@":@value@}
            """
            .Replace("@flag@", flag, StringComparison.Ordinal)
            .Replace("@field@", field, StringComparison.Ordinal)
            .Replace("@value@", value, StringComparison.Ordinal);
        var row = Row(message);
        var before = SessionJsonText.Render(row);
        var target = (SessionJsonObject)((SessionJsonObject)V4ToolRole.LiftToolResult(row).Data).Get("message")!;
        Assert.Equal(V4.J(value), target.Get($"plugin:message:{field}"));
        Assert.Equal("call-1", ((SessionJsonString)target.Get("toolCallId")!).Value);
        if (isErrorJson is null)
        {
            Assert.False(target.ContainsKey("isError"));
        }
        else
        {
            Assert.Equal(V4.J(isErrorJson), target.Get("isError"));
        }

        Assert.Equal(before, SessionJsonText.Render(row));
    }

    [Fact]
    public void PreservesAnOuterFlagWithoutAddingAnAbsentResultFlag()
    {
        var row = Row("""
            {"id":"tool-result-call-1","role":"user","source":{"kind":"tool","callId":"call-1"},
             "content":[{"type":"tool-result","toolCallId":"call-1","content":[]}],"isError":false}
            """);
        var target = (SessionJsonObject)((SessionJsonObject)V4ToolRole.LiftToolResult(row).Data).Get("message")!;
        Assert.Equal("tool", ((SessionJsonString)target.Get("role")!).Value);
        Assert.False(target.ContainsKey("isError"));
        Assert.Equal(V4.Bool(false), target.Get("plugin:message:isError"));
    }

    [Theory]
    [InlineData("extension")]
    [InlineData("__proto__")]
    [InlineData("constructor")]
    public void PreservesResultOwnedFieldsWithoutAddingACoreField(string field)
    {
        // 这条内容本身以 `}}` 收尾，写成 `$$"""…{{field}}":{"saved":true}}]}…"""` 会被当成
        // "内插结束符后面还有多余的右大括号"，所以改用占位替换。
        var row = Row("""
            {"id":"tool-result-call-1","role":"user","source":{"kind":"tool","callId":"call-1"},
             "content":[{"type":"tool-result","toolCallId":"call-1","content":[],"@field@":{"saved":true}}]}
            """.Replace("@field@", field, StringComparison.Ordinal));
        var before = SessionJsonText.Render(row);
        var target = (SessionJsonObject)((SessionJsonObject)V4ToolRole.LiftToolResult(row).Data).Get("message")!;
        Assert.True(target.ContainsKey($"plugin:result:{field}"));
        Assert.Equal(V4.O("""{"saved":true}"""), target.Get($"plugin:result:{field}"));
        Assert.False(target.ContainsKey(field));
        Assert.Equal(before, SessionJsonText.Render(row));
    }

    [Fact]
    public void KeepsRepeatedOwnerNamesAndAlreadyPrefixedFieldNamesDistinct()
    {
        var row = Row("""
            {"id":"tool-result-call-1","role":"user","source":{"kind":"tool","callId":"call-1"},
             "content":[{"type":"tool-result","toolCallId":"call-1","content":[],
                          "note":"inner","plugin:message:note":"inner prefixed"}],
             "note":"outer","plugin:result:note":"outer prefixed"}
            """);
        var target = (SessionJsonObject)((SessionJsonObject)V4ToolRole.LiftToolResult(row).Data).Get("message")!;
        static string Text(SessionJsonObject source, string key) => ((SessionJsonString)source.Get(key)!).Value;
        Assert.Equal("outer", Text(target, "plugin:message:note"));
        Assert.Equal("outer prefixed", Text(target, "plugin:message:plugin:result:note"));
        Assert.Equal("inner", Text(target, "plugin:result:note"));
        Assert.Equal("inner prefixed", Text(target, "plugin:result:plugin:message:note"));
    }

    [Fact]
    public void LiftsAReleasedWrapperIntoTheNativeToolRoleMessage()
    {
        var row = V4.Event("tool/result", 0, V4.O("""{"turn":1,"step":1,"message":""" + SessionJsonText.Render(WrapperMessage()) + "}"), V4.Append());
        var lifted = V4ToolRole.LiftToolResult(row);
        var expected = V4.O("""{"turn":1,"step":1,"message":""" + SessionJsonText.Render(LiftedMessage()) + "}");
        Assert.Equal(SessionJsonText.Render(expected), SessionJsonText.Render(lifted.Data));
    }

    [Fact]
    public void OmitsIsErrorWhenAReleasedWrapperDidNotPersistTheFlag()
    {
        var row = Row("""
            {"id":"tool-result-call-1","role":"user","source":{"kind":"tool","callId":"call-1"},
             "content":[{"type":"tool-result","toolCallId":"call-1","content":[{"type":"text","text":"result"}]}]}
            """);
        var target = (SessionJsonObject)((SessionJsonObject)V4ToolRole.LiftToolResult(row).Data).Get("message")!;
        Assert.False(target.ContainsKey("isError"));
        Assert.Equal(V4.Arr(V4.O("""{"type":"text","text":"result"}""")), target.Get("content"));
    }

    [Fact]
    public void RejectsAReleasedWrapperWithANonBooleanIsErrorFlag()
    {
        var row = Row("""
            {"id":"tool-result-call-1","role":"user","source":{"kind":"tool","callId":"call-1"},
             "content":[{"type":"tool-result","toolCallId":"call-1","isError":"yes","content":[]}]}
            """);
        var error = Assert.Throws<SessionFormatException>(() => V4ToolRole.LiftToolResult(row));
        Assert.Contains("tool-result isError must be boolean", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void PassesNonToolRowsThroughTheWrapperConversion()
    {
        var row = V4.Event("user/message", 0, V4.O("""{"content":[],"source":{"kind":"user"},"role":"user","id":"u"}"""));
        Assert.Same(row, V4ToolRole.LiftToolResult(row));
    }

    [Fact]
    public void PreservesIsErrorAndRepairIdentityAcrossTheLift()
    {
        var row = V4.Event("tool/result", 0, V4.O("""
            {"turn":1,"step":1,"message":{"id":"interrupted-tool-result-call-1-0","role":"user",
             "source":{"kind":"tool","callId":"call-1"},
             "content":[{"type":"tool-result","toolCallId":"call-1","isError":true,
                          "content":[{"type":"text","text":"The tool call was interrupted before the Harness recorded it as started. Retry it if it is still needed."}]}]},
             "error":{"name":"ToolNotStartedError","code":"TOOL_NOT_STARTED"}}
            """));
        var data = (SessionJsonObject)V4ToolRole.LiftToolResult(row).Data;
        var message = (SessionJsonObject)data.Get("message")!;
        Assert.Equal("tool", ((SessionJsonString)message.Get("role")!).Value);
        Assert.Equal("call-1", ((SessionJsonString)message.Get("toolCallId")!).Value);
        Assert.Equal(V4.Bool(true), message.Get("isError"));
        Assert.Equal("interrupted-tool-result-call-1-0", ((SessionJsonString)message.Get("id")!).Value);
        Assert.Equal(V4.O("""{"name":"ToolNotStartedError","code":"TOOL_NOT_STARTED"}"""), data.Get("error"));
    }

    [Fact]
    public void RefusesNestedReleasedResultsWithoutDiscardingTheirIdentity()
    {
        var row = Row("""
            {"id":"tool-result-call-1","role":"user","source":{"kind":"tool","callId":"call-1"},
             "content":[{"type":"tool-result","toolCallId":"call-1","isError":false,
                          "content":[{"type":"tool-result","toolCallId":"nested-call","isError":true,
                                       "content":[{"type":"text","text":"hidden"}]}]}]}
            """);
        var before = SessionJsonText.Render(row);
        Assert.Throws<SessionFormatUnsupportedMigrationException>(() => V4ToolRole.LiftToolResult(row));
        var error = Assert.Throws<SessionFormatUnsupportedMigrationException>(() => V4ToolRole.LiftToolResult(row));
        Assert.Contains("unsupported by this converter", error.Message, StringComparison.Ordinal);
        Assert.Equal(before, SessionJsonText.Render(row));
    }

    [Fact]
    public void RejectsAReleasedWrapperWithExtraTopLevelContentBlocks()
    {
        var row = Row("""
            {"id":"tool-result-call-1","role":"user","source":{"kind":"tool","callId":"call-1"},
             "content":[{"type":"tool-result","toolCallId":"call-1","isError":false,"content":[{"type":"text","text":"result"}]},
                        {"type":"text","text":"extra"}]}
            """);
        var error = Assert.Throws<SessionFormatException>(() => V4ToolRole.LiftToolResult(row));
        Assert.Contains("exactly one tool-result wrapper", error.Message, StringComparison.Ordinal);
    }

    /// <summary>编码与解码一条一等工具结果，字节不变。</summary>
    [Fact]
    public void EncodesAndDecodesAFirstClassToolResultUnchanged()
    {
        var row = V4.Event("tool/result", 0, V4.O("""{"turn":1,"step":1,"message":""" + SessionJsonText.Render(FirstClassMessage()) + "}"), V4.Append());
        var codec = ReleasedV4SessionFormatCodec.Instance;
        Assert.Equal(SessionJsonText.Render(row), SessionJsonText.Render(codec.EncodeEvent(row)));
        var collector = new SessionFormatEventCollector();
        codec.CreateDecoder(V4.Physical(V4.Header(id: "tool-role")), SessionFormatRecovery.Strict).DecodeRow(row, collector);
        Assert.Equal(SessionJsonText.Render(V4.Arr(row)), SessionJsonText.Render(V4.Arr([.. collector.Values])));
    }

    [Fact]
    public void RejectsAReleasedWrapperRowInTheCurrentDecoder()
    {
        var row = V4.Event("tool/result", 0, V4.O("""{"turn":1,"step":1,"message":""" + SessionJsonText.Render(WrapperMessage()) + "}"), V4.Append());
        var decoder = ReleasedV4SessionFormatCodec.Instance.CreateDecoder(
            V4.Physical(V4.Header(id: "tool-role")),
            SessionFormatRecovery.Strict);
        var error = Assert.Throws<SessionFormatException>(() =>
            decoder.DecodeRow(row, new SessionFormatEventCollector()));
        Assert.Contains("requires a tool-role message", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void KeepsNativeSemanticFailuresHardEvenInRecoverableMode()
    {
        var row = V4.Event("tool/result", 0, V4.O("""
            {"turn":1,"step":1,"message":{"id":"tool-result-call-1","role":"tool",
             "source":{"kind":"tool","callId":"call-1"},"toolCallId":"call-1",
             "content":[{"type":"text","text":"result"}],"isError":"yes"}}
            """), V4.Append());
        var decoder = ReleasedV4SessionFormatCodec.Instance.CreateDecoder(
            V4.Physical(V4.Header(id: "tool-role")),
            SessionFormatRecovery.Recoverable);
        var error = Assert.Throws<SessionFormatException>(() =>
            decoder.DecodeRow(row, new SessionFormatEventCollector()));
        Assert.Contains("isError must be boolean", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RefusesANativeRowWhoseErrorMetadataLacksTheMessageIsErrorFlag()
    {
        var bad = V4.Event("tool/result", 0, V4.O("""
            {"turn":1,"step":1,"message":{"id":"tool-result-call-1","role":"tool",
             "source":{"kind":"tool","callId":"call-1"},"toolCallId":"call-1",
             "content":[{"type":"text","text":"result"}],"isError":false},
             "error":{"name":"ToolNotStartedError","code":"TOOL_NOT_STARTED"}}
            """));
        var error = Assert.Throws<SessionFormatException>(() =>
            ReleasedV4SessionFormatCodec.Instance.EncodeEvent(bad));
        Assert.Contains("error metadata for a non-error tool result", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RestoresAFirstClassArtifactThroughTheReleasedRelationshipRules()
    {
        var events = V4.Dense(
        [
            V4.Event("turn/start", 0, V4.O("""{"turn":1}""")),
            V4.Event("step/start", 1, V4.O("""{"turn":1,"step":1}""")),
            V4.Event("assistant/message", 2, V4.O("""
                {"turn":1,"step":1,"message":{"id":"a-1","role":"assistant",
                 "content":[{"type":"tool-call","id":"call-1","name":"bash","arguments":"{}"}],
                 "source":{"kind":"model","provider":"mock","model":"mock"}},"stream":[]}
                """), V4.Append()),
            V4.Event("tool/call", 3, V4.O("""{"turn":1,"step":1,"callId":"call-1","name":"bash","arguments":"{}"}""")),
            V4.Event("tool/result", 4, V4.O("""
                {"turn":1,"step":1,"message":{"id":"tool-result-call-1","role":"tool",
                 "source":{"kind":"tool","callId":"call-1"},"toolCallId":"call-1",
                 "content":[{"type":"text","text":"result"}],"isError":false}}
                """), V4.Append()),
            V4.Event("step/end", 5, V4.O("""{"turn":1,"step":1}""")),
            V4.Event("turn/end", 6, V4.O("""{"turn":1,"reason":{"kind":"completed"}}""")),
        ]);
        var artifact = V4.Artifact(events);
        Assert.Same(artifact, ReleasedV4Validation.RestoreReleasedV4Artifact(artifact, V4.TypesOf(events)));
        var message = (SessionJsonObject)((SessionJsonObject)events[4].Data).Get("message")!;
        Assert.Equal("tool", ((SessionJsonString)message.Get("role")!).Value);
        Assert.Equal("call-1", ((SessionJsonString)message.Get("toolCallId")!).Value);
    }

    [Fact]
    public void LiftsAReleasedWrapperToolResultIntoTheNativeMessage()
    {
        var rows = V4.Dense(
        [
            V4.Event("turn/start", 0, V4.O("""{"turn":1}""")),
            V4.Event("step/start", 1, V4.O("""{"turn":1,"step":1}""")),
            V4.Event("tool/result", 2, V4.O("""{"turn":1,"step":1,"message":""" + SessionJsonText.Render(WrapperMessage()) + "}"), V4.Append()),
        ]);
        var output = V4.Migrate(rows);
        Assert.Equal(
            SessionJsonText.Render(V4.O("""{"turn":1,"step":1,"message":""" + SessionJsonText.Render(LiftedMessage()) + "}")),
            SessionJsonText.Render(output.Events[2].Data));
    }

    [Fact]
    public void KeepsNonToolRowsIntactAndExpandsRunsThroughTheSameTransform()
    {
        var row = V4.Event("turn/start", 0, V4.O("""{"turn":1}"""));
        var (stage, _) = V4.Start();
        var emitted = new List<SessionFormatEvent>();
        stage.TransformRun(new IdentityRun([row]), new Recording(emitted));
        Assert.Equal(SessionJsonText.Render(V4.Arr(row)), SessionJsonText.Render(V4.Arr([.. emitted])));
    }

    [Fact]
    public void AcceptsANativeMessageAndIgnoresRowsOfOtherEventTypes()
    {
        V4ToolRole.AssertV4ToolResultMessage(Row(SessionJsonText.Render(FirstClassMessage())));
        V4ToolRole.AssertV4ToolResultMessage(V4.Event("user/message", 0, V4.O("""{"role":"user","content":[]}""")));
    }

    [Fact]
    public void RefusesDataAndMessagesThatAreNotObjects()
    {
        var data = Assert.Throws<SessionFormatException>(() =>
            V4ToolRole.AssertV4ToolResultMessage(V4.Event("tool/result", 0, V4.Str("nope"))));
        Assert.Contains("data must be an object", data.Message, StringComparison.Ordinal);
        var message = Assert.Throws<SessionFormatException>(() =>
            V4ToolRole.AssertV4ToolResultMessage(V4.Event("tool/result", 0, V4.O("""{"message":"nope"}"""))));
        Assert.Contains("message must be an object", message.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("\"\"")]
    [InlineData("7")]
    public void RefusesIdsThatAreNotNonEmptyStrings(string id)
    {
        var error = Assert.Throws<SessionFormatException>(() =>
            V4ToolRole.AssertV4ToolResultMessage(Native($$"""{"id":{{id}}}""")));
        Assert.Contains("string id", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RefusesAMessageThatIsNotTheToolRole()
    {
        var error = Assert.Throws<SessionFormatException>(() =>
            V4ToolRole.AssertV4ToolResultMessage(Native("""{"role":"user"}""")));
        Assert.Contains("tool-role message", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{"toolCallId":"other"}""")]
    [InlineData("""{"toolCallId":""}""")]
    [InlineData("""{"source":{"kind":"tool","callId":"other"}}""")]
    [InlineData("""{"source":"nope"}""")]
    public void RefusesAToolCallIdThatDoesNotMatchTheToolSource(string overrides)
    {
        var error = Assert.Throws<SessionFormatException>(() =>
            V4ToolRole.AssertV4ToolResultMessage(Native(overrides)));
        Assert.Contains("matching its tool source", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RefusesASourceThatIsNotTheToolSource()
    {
        var error = Assert.Throws<SessionFormatException>(() =>
            V4ToolRole.AssertV4ToolResultMessage(Native("""{"source":{"kind":"model","callId":"call-1"}}""")));
        Assert.Contains("requires a tool source", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RefusesContentThatIsNotAnArray()
    {
        var error = Assert.Throws<SessionFormatException>(() =>
            V4ToolRole.AssertV4ToolResultMessage(Native("""{"content":"nope"}""")));
        Assert.Contains("array content", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RefusesAnIsErrorFlagThatIsNotBoolean()
    {
        var error = Assert.Throws<SessionFormatException>(() =>
            V4ToolRole.AssertV4ToolResultMessage(Native("""{"isError":"yes"}""")));
        Assert.Contains("isError must be boolean", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RoundTripsANativeMessageWithoutAnIsErrorFlag()
    {
        var row = V4.Event("tool/result", 0, V4.O("""
            {"turn":1,"step":1,"message":{"id":"tool-result-call-1","role":"tool",
             "source":{"kind":"tool","callId":"call-1"},"toolCallId":"call-1",
             "content":[{"type":"text","text":"result"}]}}
            """), V4.Append());
        Assert.Same(row, V4ToolRole.LiftToolResult(row));
    }

    [Fact]
    public void RefusesAReleasedWrapperWithoutItsWrapperBlock()
    {
        var row = Row("""{"id":"x","role":"user","source":{"kind":"tool","callId":"call-1"},"content":[]}""");
        var error = Assert.Throws<SessionFormatException>(() => V4ToolRole.LiftToolResult(row));
        Assert.Contains("exactly one tool-result wrapper", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RefusesWrapperRowsWithInvalidSourceOrContentFields()
    {
        var source = Assert.Throws<SessionFormatException>(() => V4ToolRole.LiftToolResult(
            Row("""{"id":"x","role":"user","source":"nope","content":[]}""")));
        Assert.Contains("exactly one tool-result wrapper", source.Message, StringComparison.Ordinal);

        var content = Assert.Throws<SessionFormatException>(() => V4ToolRole.LiftToolResult(
            Row("""{"id":"x","role":"user","source":{"kind":"tool","callId":"call-1"},"content":"nope"}""")));
        Assert.Contains("exactly one tool-result wrapper", content.Message, StringComparison.Ordinal);

        var nested = Assert.Throws<SessionFormatException>(() => V4ToolRole.LiftToolResult(Row("""
            {"id":"tool-result-call-1","role":"user","source":{"kind":"tool","callId":"call-1"},
             "content":[{"type":"tool-result","toolCallId":"call-1","content":"nope"}]}
            """)));
        Assert.Contains("tool-result content must be an array", nested.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RefusesANativeMessageThatStillContainsAReleasedWrapper()
    {
        var error = Assert.Throws<SessionFormatException>(() => V4ToolRole.AssertV4ToolResultMessage(
            Native("""{"content":[{"type":"tool-result","toolCallId":"call-1","content":[]}]}""")));
        Assert.Contains("must not contain a released tool-result wrapper", error.Message, StringComparison.Ordinal);
    }

    /// <summary>一条合法的一等消息，按上游 <c>native()</c> 覆盖若干字段。</summary>
    private static SessionFormatEvent Native(string overrides)
    {
        var baseMessage = """
            {"id":"tool-result-call-1","role":"tool","source":{"kind":"tool","callId":"call-1"},
             "toolCallId":"call-1","content":[{"type":"text","text":"result"}],"isError":false}
            """;
        var merged = Merge(baseMessage, overrides);
        return V4.Event("tool/result", 0, V4.O("""{"turn":1,"step":1,"message":""" + merged + "}"));
    }

    /// <summary>按 JS 的 <c>{...base, ...overrides}</c> 合并两份对象字面量。</summary>
    internal static string Merge(string baseJson, string overridesJson)
    {
        var target = V4.O(baseJson);
        foreach (var (key, value) in V4.O(overridesJson).Entries)
        {
            target = target.With(key, value);
        }

        return SessionJsonText.Render(target);
    }

    private sealed class IdentityRun(IReadOnlyList<SessionFormatEvent> events) : ISessionFormatEventRun
    {
        public string RunType => "identity";

        public long FirstSeq => events[0].Seq;

        public long EventCount => events.Count;

        public IEnumerable<SessionFormatEvent> Expand() => events;
    }

    private sealed class Recording(List<SessionFormatEvent> emitted) : ISessionFormatMigrationContext
    {
        public void EmitEvent(SessionFormatEvent @event) => emitted.Add(@event);

        public void EmitRun(ISessionFormatEventRun run) => throw new InvalidOperationException("unexpected run emission");
    }
}
