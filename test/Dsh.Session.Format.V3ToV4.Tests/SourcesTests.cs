namespace Dsh.Session.Format.V3ToV4.Tests;

using Dsh.Session.Format;
using Dsh.Session.Format.V3ToV4;
using Xunit;

/// <summary>生产者归属的改写与遍历（上游 <c>sources.spec.ts</c> 与 <c>message-sources.spec.ts</c>）。</summary>
/// <remarks>
/// <para>
/// <b><c>mapEventMessages</c> 只认那张"声明的消息槽"表。</b> 五条用例里有一条专门守它：
/// <c>turn/start</c> 这种跟消息无关的事件必须**同一个实例**返回；而
/// <c>tool/call.arguments</c>、<c>request/header.parameters</c> 这类"长得像消息"的载荷
/// 从头到尾都不在表里，谁都不许去改写里面的 <c>source</c>。
/// </para>
/// <para>
/// <b><c>message-sources.spec.ts</c> 有一半走的是"会话格式目录"（
/// <c>createSessionFormatCatalogWithChildren</c> 的 <c>createRestore</c> /
/// <c>encodeCurrentEvent</c>），那个包还没移植（见 <c>N013</c>）。</b> 这里把它的语义
/// 换成两条等价通道：迁入侧用 <see cref="V4MessageSources.AssertV4MessageSources"/>
/// （正是目录 <c>restore</c> 最后跑的那一道），迁出侧用 v4 编解码往返
/// （<see cref="V4.RoundTrip"/>）——"迁移出来的形状恰好等于本地 v4 写出的形状"这个
/// 性质本身就是上游那两条 <c>JSON.stringify(restore(a)) === JSON.stringify(migrated)</c> 的意思。
/// </para>
/// </remarks>
public sealed class SourcesTests
{
    private static SessionJsonObject MessageSource(string sourceJson) => V4.O(sourceJson);

    private static SessionFormatEvent UserRow(SessionJsonValue source, string id = "u") => V4.Event(
        "user/message",
        0,
        V4.Obj(
            ("id", V4.Str(id)),
            ("role", V4.Str("user")),
            ("source", source),
            ("content", V4.Arr(V4.Obj(("type", V4.Str("text")), ("text", V4.Str("hello")))))),
        V4.Append());

    [Fact]
    public void ReturnsEventsWhoseDataIsNotAnObject()
    {
        var row = V4.Event("turn/start", 0, V4.Str("nope"));
        Assert.Same(row, V4Sources.MapEventMessages(row, message => message));
    }

    [Fact]
    public void TransformsTheUserMessagePayloadAndPreservesIdentityWhenUnchanged()
    {
        var message = V4.O("""{"id":"u","role":"user","source":{"kind":"user"},"content":[]}""");
        var row = V4.Event("user/message", 0, message);
        Assert.Same(row, V4Sources.MapEventMessages(row, value => value));
        Assert.Equal(
            SessionJsonText.Render(message.With("id", V4.Str("u2"))),
            SessionJsonText.Render(V4Sources.MapEventMessages(row, value => value.With("id", V4.Str("u2"))).Data));
    }

    [Theory]
    [InlineData("system/message")]
    [InlineData("assistant/message")]
    [InlineData("tool/result")]
    [InlineData("developer/message")]
    public void TransformsTheMessagePayloadOfCarriedMessageRows(string type)
    {
        var message = V4.O("""{"id":"s","role":"system","source":{"kind":"system-prompt"},"content":[]}""");
        var row = V4.Event(type, 0, V4.Obj(("turn", V4.Num(1)), ("step", V4.Num(1)), ("message", message)));
        Assert.Same(row, V4Sources.MapEventMessages(row, value => value));
        var mapped = V4Sources.MapEventMessages(row, value => value.With("id", V4.Str("s2")));
        Assert.Equal(
            SessionJsonText.Render(message.With("id", V4.Str("s2"))),
            SessionJsonText.Render(((SessionJsonObject)mapped.Data!).Get("message")!));
    }

    [Fact]
    public void RefusesAMessagePayloadThatIsNotAnObject()
    {
        var row = V4.Event("system/message", 0, V4.Obj(("message", V4.Str("nope"))));
        var error = Assert.Throws<SessionFormatException>(() =>
            V4Sources.MapEventMessages(row, message => message));
        Assert.Contains("requires a message", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("agent/inbox/spliced", "inserted")]
    [InlineData("session/title-llm-request", "messages")]
    public void TransformsMessageArraysOnSplicedAndTitleRequestRows(string type, string key)
    {
        var message = V4.O("""{"id":"u","role":"user","source":{"kind":"user"},"content":[]}""");
        var row = V4.Event(type, 0, type == "agent/inbox/spliced"
            ? V4.Obj(("target", V4.Str("next-turn")), ("start", V4.Num(0)), (key, V4.Arr(message)))
            : V4.Obj((key, V4.Arr(message))));
        Assert.Same(row, V4Sources.MapEventMessages(row, value => value));
        var mapped = V4Sources.MapEventMessages(row, value => value.With("id", V4.Str("u2")));
        Assert.Equal(
            SessionJsonText.Render(V4.Arr(message.With("id", V4.Str("u2")))),
            SessionJsonText.Render(((SessionJsonObject)mapped.Data!).Get(key)!));
    }

    [Fact]
    public void RefusesAMessageArrayThatIsNotAnArrayAndMembersThatAreNotObjects()
    {
        var notArray = Assert.Throws<SessionFormatException>(() =>
            V4Sources.MapEventMessages(V4.Event("agent/inbox/spliced", 0, V4.Obj(("inserted", V4.Str("nope")))), message => message));
        Assert.Contains("requires message array", notArray.Message, StringComparison.Ordinal);
        var notObject = Assert.Throws<SessionFormatException>(() =>
            V4Sources.MapEventMessages(V4.Event("agent/inbox/spliced", 0, V4.Obj(("inserted", V4.Arr(V4.Str("nope"))))), message => message));
        Assert.Contains("requires message objects", notObject.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ReturnsUnrelatedEventsUnchanged()
    {
        var row = V4.Event("turn/start", 0, V4.Obj(("turn", V4.Num(1))));
        Assert.Same(row, V4Sources.MapEventMessages(row, message => message));
    }

    [Fact]
    public void RewritesRenamedAndRoleSensitiveProducersDroppingThePluginField()
    {
        Assert.Equal(
            SessionJsonText.Render(V4.O("""{"kind":"ptc-mode"}""")),
            SessionJsonText.Render(V4Sources.RewritePluginSource(V4.O("""{"kind":"plugin","plugin":"tools-ptc"}"""), 1, V4.Str("user"))));
        Assert.Equal(
            SessionJsonText.Render(V4.O("""{"kind":"ptc-mode"}""")),
            SessionJsonText.Render(V4Sources.RewritePluginSource(V4.O("""{"kind":"plugin","plugin":"tools-code-mode"}"""), 1, V4.Str("user"))));
        Assert.Equal(
            SessionJsonText.Render(V4.O("""{"kind":"system-prompt"}""")),
            SessionJsonText.Render(V4Sources.RewritePluginSource(V4.O("""{"kind":"plugin","plugin":"@deepseek-ai/dsh-system-prompt"}"""), 1, V4.Str("system"))));
        Assert.Equal(
            SessionJsonText.Render(V4.O("""{"kind":"runtime-context"}""")),
            SessionJsonText.Render(V4Sources.RewritePluginSource(V4.O("""{"kind":"plugin","plugin":"@deepseek-ai/dsh-system-prompt"}"""), 1, V4.Str("user"))));
        Assert.Equal(
            SessionJsonText.Render(V4.O("""{"kind":"plugin:external","extra":true}""")),
            SessionJsonText.Render(V4Sources.RewritePluginSource(V4.O("""{"kind":"plugin","plugin":"external","extra":true}"""), 1, V4.Str("user"))));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("7")]
    public void RefusesAPluginFieldThatIsNotAString(string plugin)
    {
        var source = MessageSource("""{"kind":"plugin","plugin":@plugin@}"""
            .Replace("@plugin@", plugin, StringComparison.Ordinal));
        var error = Assert.Throws<SessionFormatException>(() =>
            V4Sources.RewritePluginSource(source, 3, V4.Str("user")));
        Assert.Contains("not canonical", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("plugin")]
    [InlineData("user")]
    [InlineData("model")]
    [InlineData("tool")]
    [InlineData("system-prompt")]
    [InlineData("runtime-context")]
    [InlineData("compact-checkpoint")]
    [InlineData("ptc-mode")]
    [InlineData("compact-basic")]
    [InlineData("auto-review")]
    public void NamespacesExternalPluginNamesWhileRetainingReleasedFirstPartyProducers(string plugin)
    {
        var source = MessageSource("""{"kind":"plugin","plugin":"@plugin@"}"""
            .Replace("@plugin@", plugin, StringComparison.Ordinal));
        Assert.Equal(V4.Str("plugin:" + plugin), V4Sources.RewritePluginSource(source, 3, V4.Str("user")).Get("kind"));
    }

    [Fact]
    public void RetainsReleasedFirstPartyProducersWithTheirPayload()
    {
        Assert.Equal(
            SessionJsonText.Render(V4.O("""{"kind":"agent-instructions","form":"instructions","changes":[]}""")),
            SessionJsonText.Render(V4Sources.RewritePluginSource(
                V4.O("""{"kind":"plugin","plugin":"agent-instructions","form":"instructions","changes":[]}"""),
                3,
                V4.Str("user"))));
        Assert.Equal(
            SessionJsonText.Render(V4.O("""{"kind":"tool-jobs"}""")),
            SessionJsonText.Render(V4Sources.RewritePluginSource(V4.O("""{"kind":"plugin","plugin":"tool-jobs"}"""), 3, V4.Str("user"))));
        Assert.Equal(
            SessionJsonText.Render(V4.O("""{"kind":"system-prompt"}""")),
            SessionJsonText.Render(V4Sources.RewritePluginSource(
                V4.O("""{"kind":"plugin","plugin":"@deepseek-ai/dsh-system-prompt"}"""),
                3,
                V4.Str("system"))));
    }

    [Theory]
    [InlineData("")]
    [InlineData("acme")]
    [InlineData("plugin:x")]
    [InlineData("source:x")]
    [InlineData("message")]
    [InlineData("x/y")]
    [InlineData("\uD800")]
    [InlineData("__proto__")]
    public void PrefixesTheCompletePluginName(string name)
    {
        var source = V4.Obj(("kind", V4.Str("plugin")), ("plugin", V4.Str(name)));
        var converted = V4Sources.RewritePluginSource(source, 1, V4.Str("user"));
        Assert.Equal(V4.Str("plugin:" + name), converted.Get("kind"));
        Assert.False(converted.ContainsKey("plugin"));
    }

    [Theory]
    [InlineData("acme")]
    [InlineData("plugin:acme")]
    [InlineData("source:acme")]
    [InlineData("message")]
    [InlineData("x/y")]
    [InlineData("\uD800")]
    [InlineData("__proto__")]
    public void PreservesDirectSourceKindAndItsMetadata(string kind)
    {
        var source = V4.Obj(
            ("kind", V4.Str(kind)),
            ("payload", V4.Obj(("kind", V4.Str("plugin")), ("plugin", V4.Str(kind)))));
        Assert.Same(source, V4Sources.RewriteV3MessageSource(source, 1, V4.Str("user")));
    }

    [Fact]
    public void PreservesNativeV3SourcesAndConvertsPluginWrappers()
    {
        var source = V4.O("""{"kind":"tool","callId":"call","extra":true}""");
        Assert.Same(source, V4Sources.RewriteV3MessageSource(source, 1, V4.Str("user")));
        Assert.Equal(
            SessionJsonText.Render(V4.O("""{"kind":"compact-checkpoint"}""")),
            SessionJsonText.Render(V4Sources.RewriteV3MessageSource(
                V4.O("""{"kind":"plugin","plugin":"compact"}"""),
                1,
                V4.Str("user"))));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("0")]
    [InlineData("\"\"")]
    public void RejectsTypeInvalidSourceKind(string kind)
    {
        var source = MessageSource("""{"kind":@kind@}""".Replace("@kind@", kind, StringComparison.Ordinal));
        var error = Assert.Throws<SessionFormatException>(() =>
            V4Sources.RewriteV3MessageSource(source, 1, V4.Str("user")));
        Assert.Contains("requires a nonempty kind", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("constructor")]
    [InlineData("toString")]
    [InlineData("__proto__")]
    public void MigratesExternalProducerWithoutInterpretingInheritedObjectKeys(string plugin)
    {
        var source = MessageSource("""
            {"kind":"plugin","plugin":"@plugin@","__proto__":{"tag":"metadata"},
             "nested":{"kind":"plugin","plugin":"opaque"}}
            """.Replace("@plugin@", plugin, StringComparison.Ordinal));
        var expected = MessageSource("""
            {"kind":"plugin:@plugin@","__proto__":{"tag":"metadata"},
             "nested":{"kind":"plugin","plugin":"opaque"}}
            """.Replace("@plugin@", plugin, StringComparison.Ordinal));

        var migrated = V4.Migrate([UserRow(source)]).Events[0];
        // `user/message` 的消息就是 `data` 本身（不像 system/assistant 那样包一层 `message`）。
        var migratedSource = ((SessionJsonObject)migrated.Data!).Get("source")!;
        Assert.Equal(SessionJsonText.Render(expected), SessionJsonText.Render(migratedSource));
        Assert.True(((SessionJsonObject)migratedSource).ContainsKey("__proto__"));

        // 迁出来的形状必须恰好是本地 v4 写出的形状（上游 `restore(expected)` 的等价通道）。
        var round = V4.RoundTrip(V4.Artifact([migrated]));
        Assert.Equal(SessionJsonText.Render(V4.Arr([migrated])), SessionJsonText.Render(V4.Arr([.. round.Events])));
        Assert.Equal("plugin", ((SessionJsonString)source.Get("kind")!).Value);
    }

    [Theory]
    [InlineData("acme")]
    [InlineData("plugin:acme")]
    [InlineData("source:acme")]
    [InlineData("__proto__")]
    public void RetainsDirectSourceKindThroughMigrationAndNativeRestore(string kind)
    {
        var source = MessageSource("""{"kind":"@kind@","extra":{"kind":"plugin","plugin":"opaque"}}"""
            .Replace("@kind@", kind, StringComparison.Ordinal));
        var migrated = V4.Migrate([UserRow(source)]).Events[0];
        // `user/message` 的消息就是 `data` 本身（不像 system/assistant 那样包一层 `message`）。
        var migratedSource = ((SessionJsonObject)migrated.Data!).Get("source")!;
        Assert.Equal(SessionJsonText.Render(source), SessionJsonText.Render(migratedSource));

        var round = V4.RoundTrip(V4.Artifact([migrated]));
        Assert.Equal(SessionJsonText.Render(V4.Arr([migrated])), SessionJsonText.Render(V4.Arr([.. round.Events])));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("""{"kind":""}""")]
    [InlineData("""{"kind":1}""")]
    [InlineData("""{"kind":"plugin","plugin":"compact"}""")]
    public void RejectsMissingMalformedEmptyAndRetiredSourceKinds(string sourceJson)
    {
        var source = V4.J(sourceJson);
        var error = Assert.Throws<SessionFormatException>(() =>
            V4MessageSources.AssertV4MessageSources(UserRow(source)));
        Assert.Contains("producer-owned source kind", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RejectsRetiredWrappersInEveryDeclaredMessageSlotBeforeRecoveryCanDiscardThem()
    {
        var message = (SessionJsonObject)UserRow(V4.O("""{"kind":"plugin","plugin":"compact"}""")).Data!;
        var rows = new SessionFormatEvent[]
        {
            UserRow(V4.O("""{"kind":"plugin","plugin":"compact"}""")),
            V4.Event("system/message", 0, V4.Obj(("message", message))),
            V4.Event("assistant/message", 0, V4.Obj(("message", message))),
            V4.Event("tool/result", 0, V4.Obj(("message", message))),
            V4.Event("agent/inbox/spliced", 0, V4.Obj(("inserted", V4.Arr(message)))),
            V4.Event("session/title-llm-request", 0, V4.Obj(("messages", V4.Arr(message)))),
        };
        foreach (var row in rows)
        {
            var decoder = ReleasedV4SessionFormatCodec.Instance.CreateDecoder(
                V4.Physical(V4.Header(id: "sources")),
                SessionFormatRecovery.Recoverable);
            var error = Assert.Throws<SessionFormatException>(() =>
                decoder.DecodeRow(row, new SessionFormatEventCollector()));
            Assert.Contains("producer-owned source kind", error.Message, StringComparison.Ordinal);

            // 写出侧同一道判据（上游走 `sessionFormatCatalog.encodeCurrentEvent`，见 N013）。
            var encode = Assert.Throws<SessionFormatException>(() =>
                V4MessageSources.AssertV4MessageSources(row));
            Assert.Contains("producer-owned source kind", encode.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void LeavesMalformedIncompleteRowsForNormalScannerCorruptionHandling()
    {
        var user = (SessionJsonObject)UserRow(V4.Str("user"), id: "u").Data!;
        var rows = new SessionJsonValue[]
        {
            V4.Null,
            V4.Obj(("type", V4.Str("user/message")), ("data", V4.Null)),
            V4.Obj(("type", V4.Str("system/message")), ("data", V4.Obj())),
            V4.Obj(("type", V4.Str("agent/inbox/spliced")), ("data", V4.Obj(("inserted", V4.Bool(false))))),
            V4.Obj(("type", V4.Str("agent/inbox/spliced")), ("data", V4.Obj(("inserted", V4.Arr(V4.Null))))),
            V4.Obj(
                ("type", V4.Str("session/title-llm-request")),
                ("data", V4.Obj(("messages", V4.Arr(V4.Obj(
                    ("id", V4.Str("u")),
                    ("role", V4.Str("user")),
                    ("source", V4.Obj(("kind", V4.Str("user")))),
                    ("content", user.Get("content")!))))))),
            V4.Obj(("type", V4.Str("external/event")), ("data", V4.Obj(("source", V4.Obj(("kind", V4.Str("plugin"))))))),
        };
        foreach (var row in rows)
        {
            V4MessageSources.AssertV4SourceRowAdmission(row);
        }
    }
}
