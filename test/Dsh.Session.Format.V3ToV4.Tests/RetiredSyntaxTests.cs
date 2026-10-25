namespace Dsh.Session.Format.V3ToV4.Tests;

using Dsh.Session.Format;
using Dsh.Session.Format.V3ToV4;
using Xunit;

/// <summary>已退役语法的硬拒收（上游 <c>retired-syntax.spec.ts</c>）。</summary>
/// <remarks>
/// <para>
/// 上游这条用例的关键不是"抛不抛"，而是**三条通道都抛**：写出侧（<c>encodeCurrentEvent</c>）、
/// 严格读取、以及可恢复模式的尾部扫描。第三条最容易被漏掉——可恢复模式会把读不懂的行
/// 当成"尾部损坏"丢掉，而退役语法是**读懂了并且拒绝**，丢掉它就等于把一件该报的事故
/// 变成了一次静默截断。
/// </para>
/// <para>
/// 上游那条用例走的是会话格式目录（<c>N013</c>）；这里换成同一位置的三个入口：
/// <see cref="ReleasedV4SessionFormatCodec.AssertV4RowAdmission"/>（写出侧与读入侧共用）、
/// 可恢复解码器、以及 <see cref="ReleasedV4Validation.RestoreReleasedV4Artifact"/>。
/// </para>
/// </remarks>
public sealed class RetiredSyntaxTests
{
    private static SessionFormatEvent Turn { get; } = V4.Event("turn/start", 0, V4.Obj(("turn", V4.Num(1))));

    private static SessionFormatEvent Request(SessionJsonValue? data) => V4.Event("request/header", 1, 1, data);

    [Fact]
    public void RejectsRetiredHeadersAndPtcTagsInStrictReadsEncodingAndRecoverableSuffixes()
    {
        var invalid = new SessionFormatEvent[]
        {
            Request(V4.Null),
            Request(V4.Obj(("header", V4.Null))),
            Request(V4.Obj(("header", V4.Obj(
                ("config", V4.Obj(("provider", V4.Str("mock")), ("model", V4.Str("mock")))),
                ("system", V4.Str(string.Empty)))))),
            V4.Event("tool/code-dispatch-start", 1, V4.Obj()),
            V4.Event("tool/code-dispatch", 1, V4.Obj()),
        };
        foreach (var @event in invalid)
        {
            var codec = ReleasedV4SessionFormatCodec.Instance;
            Assert.ThrowsAny<Exception>(() => codec.EncodeEvent(@event));

            var strict = codec.CreateDecoder(V4.Physical(V4.Header(id: "native-syntax")), SessionFormatRecovery.Strict);
            Assert.ThrowsAny<Exception>(() => strict.DecodeRow(@event, new SessionFormatEventCollector()));

            var scanner = codec.CreateDecoder(V4.Physical(V4.Header(id: "native-syntax")), SessionFormatRecovery.Recoverable);
            Assert.ThrowsAny<Exception>(() => scanner.DecodeRow(@event, new SessionFormatEventCollector()));

            SessionFormatEvent[] events = [Turn, @event];
            var artifact = V4.Artifact(events);
            Assert.ThrowsAny<Exception>(() =>
                ReleasedV4Validation.RestoreReleasedV4Artifact(artifact, V4.TypesOf(events)));
        }
    }

    [Fact]
    public void KeepsKnownRequestFieldsOpenAndObsoleteIgnorableTagsOpaque()
    {
        var rows = new SessionFormatEvent[]
        {
            Turn,
            Request(V4.Obj(
                ("reason", V4.Str("initial")),
                ("header", V4.Obj(
                    ("config", V4.Obj(("provider", V4.Str("mock")), ("model", V4.Str("mock")))),
                    ("extra", V4.Bool(true)))))),
            V4.Event("tool/code-dispatch-start", 2, 1, V4.Obj(("unknown", V4.Bool(true))), ("ignorable", V4.Bool(true))),
            V4.Event("tool/code-dispatch", 3, 1, V4.Null, ("ignorable", V4.Bool(true))),
        };
        var codec = ReleasedV4SessionFormatCodec.Instance;
        var collector = new SessionFormatEventCollector();
        var decoder = codec.CreateDecoder(V4.Physical(V4.Header(id: "native-syntax")), SessionFormatRecovery.Strict);
        foreach (var @event in rows)
        {
            decoder.DecodeRow(codec.EncodeEvent(@event), collector);
        }

        Assert.Equal(SessionJsonText.Render(V4.Arr(rows)), SessionJsonText.Render(V4.Arr([.. collector.Values])));
    }
}
