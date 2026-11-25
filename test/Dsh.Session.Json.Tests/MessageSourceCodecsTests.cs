namespace Dsh.Session.Json.Tests;

using Dsh.Ai;
using Dsh.Session.Format;

/// <summary>
/// <see cref="MessageSourceCodecs"/> 的判据：插件自带的来源类型能作为**自己的强类型**
/// 往返（写盘 → 读回），未注册的 kind 仍然保形回落到 <see cref="OpaqueMessageSource"/>。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 这是 <c>N035</c> 的强类型路径，与事件层的 <c>OpaqueMessageSource</c> 回落互补：</b>
/// 回落保住字节与 kind，但消费方只能按字符串判；注册表让消费方继续用
/// <c>is ProbeSource</c> 这种静态判别，等价于上游 <c>declare module MessageSourceMap</c>
/// 往开放表里加一条 kind 的效果。
/// </para>
/// <para>
/// <b>⚠️ 注册表是可变静态面</b>（与 <c>CmdlineInternals</c> 同族），所以本类用完即
/// <see cref="MessageSourceCodecs.Reset"/>（见 <see cref="Dispose"/>）；
/// 注册的 kind 全仓唯一，不与其它判据的 kind 相撞。
/// </para>
/// </remarks>
public sealed class MessageSourceCodecsTests : IDisposable
{
    /// <summary>插件自带的来源类型（本仓若不注册编解码，它根本落不了盘）。</summary>
    private sealed record ProbeSource(string Payload) : MessageSource
    {
        public const string KindValue = "probe-plugin-source-649";

        public override string Kind => KindValue;
    }

    public void Dispose() => MessageSourceCodecs.Reset();

    /// <summary>注册一对编解码，让插件来源以强类型往返。</summary>
    private static void RegisterProbe() =>
        MessageSourceCodecs.Register(
            ProbeSource.KindValue,
            static source => SessionJson.Object(
                ("kind", new SessionJsonString(ProbeSource.KindValue)),
                ("payload", new SessionJsonString(((ProbeSource)source).Payload))),
            static (declared, _) => declared.Get("payload") is SessionJsonString payload
                ? new ProbeSource(payload.Value)
                : null);

    private static MessageSource Read(string row) =>
        MessageReader.ReadSource(
            (SessionJsonObject)SessionJsonText.Parse("{\"source\":" + row + "}"),
            "test");

    // ── ① 强类型往返 ────────────────────────────────────────────────────────

    [Fact]
    public void ARegisteredSourceRoundTripsAsItsOwnStrongType()
    {
        RegisterProbe();
        var original = new ProbeSource("payload-649");

        var row = SessionJsonText.Render(MessageJson.EncodeSource(original));
        Assert.Equal(
            "{\"kind\":\"probe-plugin-source-649\",\"payload\":\"payload-649\"}",
            row);

        var read = Assert.IsType<ProbeSource>(Read(row));
        Assert.Equal("payload-649", read.Payload);

        // ⚠️ 再编码逐字节一致：注册的编码器与解码器互为逆。
        Assert.Equal(row, SessionJsonText.Render(MessageJson.EncodeSource(read)));
    }

    // ── ② 未注册时的回落 ────────────────────────────────────────────────────

    [Fact]
    public void AnUnregisteredKindStillFallsBackToAnOpaqueSource()
    {
        const string Row = "{\"kind\":\"unregistered-649\",\"payload\":\"p\"}";

        var read = Assert.IsType<OpaqueMessageSource>(Read(Row));
        Assert.Equal("unregistered-649", read.Kind);
        Assert.Equal(Row, read.RawJson);
        Assert.Equal(Row, SessionJsonText.Render(MessageJson.EncodeSource(read)));
    }

    [Fact]
    public void ADecoderThatDoesNotRecognizeTheShapeFallsBackToOpaque()
    {
        // 注册了 kind，但解码器认不出这份载荷 ⇒ 回落，而不是写入一个半造的来源。
        MessageSourceCodecs.Register(
            ProbeSource.KindValue,
            static _ => SessionJson.Object(("kind", new SessionJsonString(ProbeSource.KindValue))),
            static (_, _) => null);

        var read = Assert.IsType<OpaqueMessageSource>(
            Read("{\"kind\":\"probe-plugin-source-649\",\"payload\":\"p\"}"));
        Assert.Equal(ProbeSource.KindValue, read.Kind);
    }

    // ── ③ 注册表的契约 ──────────────────────────────────────────────────────

    [Fact]
    public void RegisteringTheSameKindTwiceFailsLoud()
    {
        RegisterProbe();

        var failure = Assert.Throws<ArgumentException>(RegisterProbe);
        Assert.Contains("already registered", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ResetClearsTheRegistrations()
    {
        RegisterProbe();
        MessageSourceCodecs.Reset();

        var read = Assert.IsType<OpaqueMessageSource>(
            Read("{\"kind\":\"probe-plugin-source-649\",\"payload\":\"p\"}"));
        Assert.Equal(ProbeSource.KindValue, read.Kind);
    }

    [Fact]
    public void AnUnregisteredStrongTypeStillCannotBeEncoded()
    {
        // ⚠️ 没有注册时，封闭 switch 依旧拒绝陌生子类（fail-loud）——
        //    注册表是"可选增强"，不是把封闭集合悄悄变成允许任何子类。
        Assert.Throws<NotSupportedException>(
            () => MessageJson.EncodeSource(new ProbeSource("p")));
    }
}
