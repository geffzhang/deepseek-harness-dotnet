namespace Dsh.Session.Format.V3ToV4.Tests;

using Dsh.Session.Format;
using Dsh.Session.Format.V3ToV4;
using Xunit;

/// <summary>v4 里 <c>system/message</c> 的字段形状（上游 <c>system-message.spec.ts</c>）。</summary>
/// <remarks>
/// <para>
/// <b>这条校验只管 <c>system/message</c>，且只管"解释过的"块类型。</b> <c>text</c>/<c>reasoning</c>
/// 要 <c>text</c> 是字符串，<c>tool-call</c> 要 id/name/arguments 齐，<c>image</c> 要那份
/// 附件描述自洽；而 <c>file</c> 与带未知 <c>type</c> 的块**整个放行**——它们没有被解释过，
/// 多出来的键一律不动。
/// </para>
/// <para>
/// <b>上游的 <c>source</c> 是"跑一遍 v3→v4 得到的那份"。</b> 这里照做：先真的把
/// <c>plugin/@deepseek-ai/dsh-system-prompt</c> 迁成 <c>system-prompt</c>，再用它构造消息，
/// 而不是把 <c>{kind:'system-prompt'}</c> 硬写一遍。
/// </para>
/// </remarks>
public sealed class SystemMessageTests
{
    private static SessionFormatEvent Turn { get; } = V4.Event("turn/start", 0, V4.Obj(("turn", V4.Num(1))));

    private static SessionFormatEvent Step { get; } = V4.Event("step/start", 1, V4.Obj(("turn", V4.Num(1)), ("step", V4.Num(1))));

    /// <summary>跑一遍 v3→v4 拿到的 <c>system-prompt</c> 来源。</summary>
    private static SessionJsonValue Source { get; } = MigratedSource();

    private static SessionJsonObject Attachment { get; } = V4.O(
        """{"attachmentId":"sha256:image","mediaType":"image/png","bytes":1,"width":1,"height":1}""");

    private static SessionJsonObject Message(SessionJsonValue? content) => V4.Obj(
        ("id", V4.Str("system")),
        ("role", V4.Str("system")),
        ("source", Source),
        ("content", content ?? V4.Null));

    private static SessionFormatEvent Row(SessionJsonValue? data) =>
        V4.Event("system/message", 2, 1, data, V4.Append());

    /// <summary>编码 → 严格解码 → 恢复校验，返回读到的事件（上游 <c>restored()</c>）。</summary>
    private static IReadOnlyList<SessionFormatEvent> Restored(SessionJsonValue? data)
    {
        var codec = ReleasedV4SessionFormatCodec.Instance;
        var collector = new SessionFormatEventCollector();
        var decoder = codec.CreateDecoder(V4.Physical(V4.Header(id: "system-fields")), SessionFormatRecovery.Strict);
        foreach (var @event in new[] { Turn, Step, Row(data) })
        {
            decoder.DecodeRow(codec.EncodeEvent(@event), collector);
        }

        var values = collector.Values;
        ReleasedV4Validation.RestoreReleasedV4Artifact(V4.Artifact(values), V4.TypesOf(values));
        return values;
    }

    private static SessionJsonValue MigratedSource()
    {
        var migrated = V4.Migrate(
        [
            Turn,
            Step,
            V4.Event(
                "system/message",
                2,
                1,
                V4.Obj(
                    ("turn", V4.Num(1)),
                    ("step", V4.Num(1)),
                    ("message", V4.Obj(
                        ("id", V4.Str("system")),
                        ("role", V4.Str("system")),
                        ("source", V4.Obj(
                            ("kind", V4.Str("plugin")),
                            ("plugin", V4.Str("@deepseek-ai/dsh-system-prompt")))),
                        ("content", V4.Arr())))),
                V4.Append()),
        ]);
        return ((SessionJsonObject)((SessionJsonObject)migrated.Events[2].Data!).Get("message")!).Get("source")!;
    }

    [Fact]
    public void PreservesRequiredFieldsAndExtraJsonOnKnownAndExtensibleBlockTypes()
    {
        var content = V4.J("""
            [{"type":"text","text":"","extension":{"keep":true}},{"type":"reasoning","text":"reasoning"},
             {"type":"tool-call","id":"call","name":"read","arguments":"{}"},{"type":"file","extension":true},
             {"type":"image","attachment":@attachment@},
             {"type":"image","attachment":@named@}]
            """
            .Replace("@attachment@", SessionJsonText.Render(Attachment), StringComparison.Ordinal)
            .Replace("@named@", SessionJsonText.Render(Attachment
                .With("name", V4.Str("name"))
                .With("originalDimensions", V4.Obj(("width", V4.Num(1)), ("height", V4.Num(2))))
                .With("extension", V4.Bool(true))), StringComparison.Ordinal));
        var data = V4.Obj(
            ("turn", V4.Num(1)),
            ("step", V4.Num(1)),
            ("message", Message(content)),
            ("extra", V4.Bool(true)));
        Assert.Equal(SessionJsonText.Render(data), SessionJsonText.Render(Restored(data)[2].Data));
    }

    [Fact]
    public void RejectsMalformedFieldsBeforeARecoverableScannerCanDiscardTheRow()
    {
        var invalid = new List<SessionJsonValue?>
        {
            V4.Null,
            V4.Obj(("turn", V4.Num(0)), ("step", V4.Num(1))),
            V4.Obj(("turn", V4.Num(1)), ("step", V4.Num(0))),
            V4.Obj(("turn", V4.Num(1)), ("step", V4.Num(1)), ("message", V4.Null)),
            Envelope(Message(V4.Arr()).With("id", V4.Str(string.Empty))),
            Envelope(Message(V4.Arr()).With("role", V4.Str("user"))),
        };

        var contents = new List<SessionJsonValue?>
        {
            V4.Null,
            V4.Arr(V4.Null),
            V4.Arr(V4.Obj()),
            V4.Arr(V4.Obj(("type", V4.Str(string.Empty)))),
            V4.Arr(V4.Obj(("type", V4.Str("text")), ("text", V4.Num(1)))),
            V4.Arr(V4.Obj(("type", V4.Str("tool-call")), ("id", V4.Str(string.Empty)))),
            V4.Arr(V4.Obj(("type", V4.Str("tool-call")), ("id", V4.Str("id")), ("name", V4.Str(string.Empty)))),
            V4.Arr(V4.Obj(("type", V4.Str("tool-call")), ("id", V4.Str("id")), ("name", V4.Str("name")), ("arguments", V4.Null))),
            V4.Arr(V4.Obj(("type", V4.Str("tool-result")), ("toolCallId", V4.Str("call")), ("content", V4.Arr()))),
        };
        contents.AddRange(new SessionJsonValue?[]
        {
            V4.Null,
            Attachment.With("mediaType", V4.Str("text/plain")),
            Attachment.With("attachmentId", V4.Str(string.Empty)),
            Attachment.With("bytes", V4.Num(-1)),
            Attachment.With("width", V4.Num(0)),
            Attachment.With("height", V4.Num(0)),
            Attachment.With("name", V4.Num(1)),
            Attachment.With("originalDimensions", V4.Null),
            Attachment.With("originalDimensions", V4.Obj(("width", V4.Num(0)), ("height", V4.Num(1)))),
            Attachment.With("originalDimensions", V4.Obj(("width", V4.Num(1)), ("height", V4.Num(0)))),
        }.Select(attachment => (SessionJsonValue?)V4.Arr(V4.Obj(
            ("type", V4.Str("image")),
            ("attachment", attachment ?? V4.Null)))));

        foreach (var content in contents)
        {
            invalid.Add(Envelope(Message(content)));
        }

        foreach (var data in invalid)
        {
            Assert.ThrowsAny<Exception>(() => Restored(data));

            var scanner = ReleasedV4SessionFormatCodec.Instance.CreateDecoder(
                V4.Physical(V4.Header(id: "system-fields")),
                SessionFormatRecovery.Recoverable);
            Assert.ThrowsAny<Exception>(() => scanner.DecodeRow(Row(data), new SessionFormatEventCollector()));
        }
    }

    private static SessionJsonObject Envelope(SessionJsonObject message) => V4.Obj(
        ("turn", V4.Num(1)),
        ("step", V4.Num(1)),
        ("message", message));
}
