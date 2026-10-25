namespace Dsh.Session.Format.V3ToV4.Tests;

using Dsh.Session.Format;
using Dsh.Session.Format.V3ToV4;
using Xunit;

/// <summary>未被安装的生产者归属信息原样穿过编解码与恢复（上游 <c>attribution.spec.ts</c>）。</summary>
/// <remarks>
/// <para>
/// <b>消息的 <c>source</c> 是生产者的名片，不是本构建的枚举。</b> <c>{kind:'external-attribution',
/// location:{file,lines}, enabled:false}</c> 这种形状本构建一个字段都不认识，但"不认识"不等于
/// "可以改"——它必须一个字节不动地穿过编码、解码与恢复。
/// </para>
/// <para>
/// <b>两条断言里有一条只能到格式层。</b> 上游最后取 <c>deriveMessages()</c>，要的是"折叠之后
/// 那条消息连同它的 source 还在"。折叠属于 <c>Dsh.Session</c>，跨语言地基要到 B3.1h。
/// 这里保留的是同一份事实在格式层的两半：恢复出来的事件逐条等于输入，以及**再编码回去
/// 与第一次的物理字节逐条一致**——后者比 <c>toEqual</c> 更硬，它连键序都锁住了。
/// </para>
/// </remarks>
public sealed class AttributionTests
{
    private static SessionFormatHeader Header => V4.Header(id: "unknown-attribution", createdAt: 1);

    private static SessionJsonValue Message(string role) => V4.Obj(
        ("id", V4.Str("attributed-message")),
        ("role", V4.Str(role)),
        ("source", V4.Obj(
            ("kind", V4.Str("external-attribution")),
            ("location", V4.Obj(("file", V4.Str("notes.txt")), ("lines", V4.Arr(V4.Num(2), V4.Num(5))))),
            ("enabled", V4.Bool(false)))),
        ("content", V4.Arr(V4.Obj(("type", V4.Str("text")), ("text", V4.Str("Retain this context."))))));

    private static SessionFormatEvent[] Input(string role) =>
    [
        V4.Event("turn/start", 0, 1, V4.Obj(("turn", V4.Num(1)))),
        V4.Event("step/start", 1, 2, V4.Obj(("turn", V4.Num(1)), ("step", V4.Num(1)))),
        role == "user"
            ? V4.Event("user/message", 2, 3, Message(role), V4.Append())
            : V4.Event(
                "developer/message",
                2,
                3,
                V4.Obj(("turn", V4.Num(1)), ("step", V4.Num(1)), ("message", Message(role))),
                V4.Append()),
        V4.Event("step/end", 3, 4, V4.Obj(("turn", V4.Num(1)), ("step", V4.Num(1)))),
        V4.Event("turn/end", 4, 5, V4.Obj(("turn", V4.Num(1)), ("reason", V4.Obj(("kind", V4.Str("completed")))))),
    ];

    [Theory]
    [InlineData("user")]
    [InlineData("developer")]
    public void PreservesSourceMetadataThroughDecodingAndRestoration(string role)
    {
        var input = Input(role);
        var codec = ReleasedV4SessionFormatCodec.Instance;
        var physical = input.Select(@event => SessionJsonText.Render(codec.EncodeEvent(@event))).ToArray();

        var output = new SessionFormatEventCollector();
        var decoder = codec.CreateDecoder(codec.EncodeHeader(Header, 0), SessionFormatRecovery.Strict);
        foreach (var row in physical)
        {
            decoder.DecodeRow(V4.J(row), output);
        }

        var restored = ReleasedV4Validation.RestoreReleasedV4Artifact(
            new SessionFormatArtifact(Header, decoder.Finish(output), output.Values),
            V4.TypesOf(input));

        V4.SameEvents(input, restored.Events);

        // 再编码回去必须与第一次的物理字节逐条一致：不认识的东西不许因为"经了一手"而被重排。
        Assert.Equal(
            physical,
            restored.Events.Select(@event => SessionJsonText.Render(codec.EncodeEvent(@event))));

        // 缺口（B3.1h）：上游最后一步是 Session.fromRestore + deriveMessages，断言折叠之后
        // 仍然只有这一条消息、并且它的 source 一点没变。折叠在 `Dsh.Session` 自己的套件里覆盖。
    }
}
