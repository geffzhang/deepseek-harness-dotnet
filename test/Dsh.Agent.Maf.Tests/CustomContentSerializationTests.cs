namespace Dsh.Agent.Maf.Tests;

using System.Text.Json;
using Microsoft.Extensions.AI;

/// <summary>
/// §328 / 差异账 <c>N006</c>：自定义 <c>AIContent</c> 子类在 AOT 源生成下的三条判据。
/// </summary>
/// <remarks>
/// <para>
/// 验收 <c>03-acceptance.md:300</c>：「<c>tool-addition</c> / <c>tool-removal</c> 在
/// <c>aot</c> 车道序列化往返无损」。⚠️ **判重**：全仓既有 <c>tool-addition</c>／
/// <c>tool-removal</c> 判据都在 <c>Dsh.Session.Format.*</c>／<c>Dsh.Session.Json.*</c>
/// 的会话格式编解码层，那是 dsh 自己的闭合 <c>ContentBlock</c> 联合；
/// **没有**跨 <c>AIContent</c> 多态边界、且靠源生成契约（非反射）的往返判据。
/// </para>
/// <para>
/// ⚠️ **探针先行**（§305）：临时探针实测 10.11.0 公开面没有
/// <c>AIJsonUtilities.CreateDefaultOptions</c>（<c>CS0117</c>），
/// <c>new JsonSerializerOptions(AIJsonUtilities.DefaultOptions)</c> 才是可写副本；
/// <c>AddAIContentType</c> 在 <c>IsAotCompatible=true</c> ＋ Trim/AOT 分析器下
/// 0 警告 0 错误，discriminator 落在 <c>$type</c> 上，往返后仍是两个具体子类。
/// 探针跑完即删，不入库。
/// </para>
/// <para>
/// ⚠️ **三条按观察点拆开**（§326/§327 教训）：T1 只钉往返类型与 <c>ToolName</c>、
/// T2 只钉线上 <c>$type</c> 字面量、T3 只钉「构造期注册完即只读」的 AOT 契约。
/// 每条都配成功路径的正对照，不把「零异常」当判据。
/// </para>
/// </remarks>
public sealed class CustomContentSerializationTests
{
    [Fact]
    public void CustomBlocksRoundTripWithoutFallingBackToText()
    {
        var options = DshAgentContentOptions.Create();
        var json = JsonSerializer.Serialize(Contents(), options);
        var back = JsonSerializer.Deserialize<List<AIContent>>(json, options)!;

        // 本条**只钉往返无损**：块数、具体类型、工具名逐位。
        // 正对照：跨 AIContent 声明类型反序列化回来仍是两个自定义子类，
        // 没有降级成 TextContent，也没有静默少一块。
        Assert.Equal(2, back.Count);
        Assert.IsType<ToolAdditionContent>(back[0]);
        Assert.IsType<ToolRemovalContent>(back[1]);
        Assert.Equal("grep", ((ToolAdditionContent)back[0]).ToolName);
        Assert.Equal("bash", ((ToolRemovalContent)back[1]).ToolName);
    }

    [Fact]
    public void TheWireDiscriminatorsAreToolAdditionAndToolRemoval()
    {
        var options = DshAgentContentOptions.Create();
        var json = JsonSerializer.Serialize(Contents(), options);
        using var doc = JsonDocument.Parse(json);
        var types = doc.RootElement.EnumerateArray()
            .Select(element => element.GetProperty("$type").GetString() ?? "<null>")
            .ToArray();

        // 本条**只钉线上形状**：逐字抄上游内容块词表，不用常量自证。
        // 正对照：两个 $type 都在，说明序列化真的走了多态表而不是写成了裸对象。
        Assert.Equal(new[] { "tool-addition", "tool-removal" }, types);
    }

    [Fact]
    public void TheRegisteredOptionsAreReadOnlyAndStillRoundTrip()
    {
        var options = DshAgentContentOptions.Create();

        // 本条**只钉构造期注册完即只读**：AOT 下多态表不许在运行期被临时改动。
        Assert.True(options.IsReadOnly);
        Assert.NotNull(options.TypeInfoResolver);
        Assert.Throws<InvalidOperationException>(() =>
        {
            AIJsonUtilities.AddAIContentType<ToolAdditionContent>(options, "late-registration");
        });

        // 正对照：只读之后源生成契约仍能往返，不是把序列化能力一起锁掉。
        // ⚠️ 这里故意用**内置** TextContent：若复用 Contents()，T3 会跟着 T1/T2
        // 一起被「少注册一个自定义块」打红，等于三条判据又串回同一观察面（§326 教训）。
        var json = JsonSerializer.Serialize(
            new List<AIContent> { new TextContent("ok") }, options);
        var back = JsonSerializer.Deserialize<List<AIContent>>(json, options)!;
        Assert.Single(back);
        Assert.IsType<TextContent>(back[0]);
    }

    private static List<AIContent> Contents() =>
        [new ToolAdditionContent("grep"), new ToolRemovalContent("bash")];
}
