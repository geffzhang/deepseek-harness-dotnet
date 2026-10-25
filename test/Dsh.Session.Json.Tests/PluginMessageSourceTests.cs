namespace Dsh.Session.Json.Tests;

using Dsh.Ai;
using Dsh.Session.Format;

/// <summary>`plugin:&lt;name&gt;` 的桥接边界（`C153` 收窄之后）。</summary>
/// <remarks>
/// <para>
/// <b>这一对用例守的是"只多认识一个形状"。</b> §98 给桥加了 `plugin:` 前缀的读法，
/// 理由是它是**本仓迁移自己产出**的合法 v4 形状（`V3ToV4/Sources.cs` 写 `"plugin:" + plugin`）。
/// 但"多认识一个"与"什么都认"只差一条边界——下面第二条就是那条边界。
/// </para>
/// </remarks>
public sealed class PluginMessageSourceTests
{
    [Fact]
    public void ReadsAPluginSourceByStrippingItsPrefix()
    {
        var source = MessageReader.ReadSource(
            (SessionJsonObject)SessionJsonText.Parse("{\"source\":{\"kind\":\"plugin:summary-fixture\"}}"),
            "test");

        var plugin = Assert.IsType<PluginMessageSource>(source);
        Assert.Equal("summary-fixture", plugin.Plugin);
        Assert.Equal("plugin:summary-fixture", plugin.Kind);
    }

    [Fact]
    public void StillRefusesAKindThePortDoesNotProduce()
    {
        // **这条是边界**：`plugin:` 是认识的，别的不是。去掉它，
        // "只多认识一个形状"就退化成"什么都认"（方案 B），而写侧会开始写半懂得的来源。
        var failure = Assert.Throws<NotSupportedException>(() => MessageReader.ReadSource(
            (SessionJsonObject)SessionJsonText.Parse("{\"source\":{\"kind\":\"aliens\"}}"),
            "test"));

        Assert.Contains("C153", failure.Message, StringComparison.Ordinal);
    }
}
