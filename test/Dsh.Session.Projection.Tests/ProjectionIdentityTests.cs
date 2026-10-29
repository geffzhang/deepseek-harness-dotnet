namespace Dsh.Session.Projection.Tests;

using System.Text.Json;
using System.Text.Json.Nodes;

/// <summary><see cref="ProjectionIdentity.Same"/> 的三档语义（上游 <c>Object.is</c>）。</summary>
/// <remarks>
/// <para>
/// <b>为什么单独判它。</b> "变没变"是整片的地基：状态身份决定算不算视图，视图身份决定发不发通知。
/// 这一层判错的症状是**静默的少一条通知**，而注册表那一层的用例全都用对象做状态，
/// 于是数字那一档没人碰——`C233` 记的就是这格。
/// </para>
/// <para>
/// <b>三档与 JS 逐条对齐：</b>同一引用 ⇒ 相等；两个都是数字 ⇒ 比值（<c>NaN</c> 等于自己、
/// <c>+0</c> 不等于 <c>-0</c>）；其余 ⇒ 不等（对象永远比引用，形状一样也不算）。
/// </para>
/// <para>
/// ⚠️ <b>数字那一档必须两种表示都读得出来。</b> 本仓的 <see cref="JsonValue"/> 至少有两种背书：
/// <c>JsonValue.Create(1L)</c> 给的是 <see cref="long"/>，<c>JsonNode.Parse("1")</c> 给的是
/// <see cref="JsonElement"/>；而 <see cref="JsonValue.TryGetValue{T}"/> 是**精确类型**匹配，
/// 不是数值提升。只按其中一种读，另一种就退化成 <c>NaN</c>——于是"两个不同的整数"被判成相等。
/// </para>
/// </remarks>
public sealed class ProjectionIdentityTests
{
    /// <summary>同一引用恒相等，<c>null</c> 与 <c>null</c> 也是。</summary>
    [Fact]
    public void SameReferenceIsAlwaysIdentical()
    {
        var node = new JsonObject { ["marks"] = new JsonArray() };

        Assert.True(ProjectionIdentity.Same(node, node));
        Assert.True(ProjectionIdentity.Same(null, null));
    }

    /// <summary>形状一样的两个对象也**不**相等：对象比的是引用。</summary>
    [Fact]
    public void DistinctObjectsAreNeverIdentical()
    {
        Assert.False(ProjectionIdentity.Same(
            new JsonObject { ["marks"] = new JsonArray("a") },
            new JsonObject { ["marks"] = new JsonArray("a") }));

        Assert.False(ProjectionIdentity.Same(new JsonObject(), null));
        Assert.False(ProjectionIdentity.Same(null, new JsonObject()));
    }

    /// <summary>两个数字按值比：相等就是相等，不相等就是不相等（两种背书都要读得出来）。</summary>
    /// <remarks>
    /// <b>这一条是"静默少一条通知"的第一道闸。</b> 判据必须同时有"相等"与"不相等"两个方向：
    /// 只判"相等"时，把数字一律读成 <c>NaN</c> 也照样绿（<c>NaN</c> 等于 <c>NaN</c>）。
    /// </remarks>
    [Fact]
    public void NumbersCompareByValueAcrossBothBackings()
    {
        // 两种背书：Create 给 long，Parse 给 JsonElement。
        JsonNode[] three = [JsonValue.Create(3L)!, JsonNode.Parse("3")!];
        JsonNode[] four = [JsonValue.Create(4L)!, JsonNode.Parse("4")!];

        foreach (var left in three)
        {
            foreach (var right in three)
            {
                Assert.True(ProjectionIdentity.Same(left, right));
            }
        }

        foreach (var left in three)
        {
            foreach (var right in four)
            {
                Assert.False(ProjectionIdentity.Same(left, right));
            }
        }

        // 整数与浮点的同一份值：JS 里只有一个 number 类型。
        Assert.True(ProjectionIdentity.Same(JsonValue.Create(3L), JsonValue.Create(3d)));
    }

    /// <summary><c>+0</c> 与 <c>-0</c> 不相等——<c>Object.is</c> 与 <c>===</c> 的唯一分歧。</summary>
    [Fact]
    public void PositiveAndNegativeZeroAreNotIdentical()
    {
        Assert.False(ProjectionIdentity.Same(JsonValue.Create(0d), JsonValue.Create(-0d)));
        Assert.True(ProjectionIdentity.Same(JsonValue.Create(0d), JsonValue.Create(0L)));
        Assert.True(ProjectionIdentity.Same(JsonValue.Create(0d), JsonValue.Create(0d)));
    }

    /// <summary>一个数字与一个对象永不相等（哪怕 JSON 文本读起来"像"）。</summary>
    [Fact]
    public void ANumberNeverMatchesANonNumber()
    {
        Assert.False(ProjectionIdentity.Same(JsonValue.Create(1L), new JsonArray()));
        Assert.False(ProjectionIdentity.Same(new JsonArray(), JsonValue.Create(1L)));
    }
}
