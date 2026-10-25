namespace Dsh.Session.Tests;

using Dsh.Ai;
using Dsh.Session;

/// <summary>
/// 「不可序列化的载荷在源头被拒」（`C115`/`C168`）。
/// </summary>
/// <remarks>
/// <para>
/// <b>判据只有一个方向：能构造出来但写不进日志的值，必须在 append 之前被拒。</b>
/// 上游在 <c>Session.append</c> 用 <c>isJsonValue</c> 对全部事件数据做运行时校验；
/// 本仓只有两个出口能装进任意对象（<c>ToolResultEvent.Meta</c>、<c>UnknownSessionEvent.Data</c>），
/// 所以判据就落在这两处。
/// </para>
/// <para>
/// <b>这里用 <see cref="SessionEventValidation.ValidateEventData"/> 直接判</b>，
/// 而不是造一个 <see cref="Session"/> 再 append：判据在这一个函数里，
/// 走会话还要经过重入/发布两条无关的路径，失败时不易分清是谁拒的。
/// </para>
/// </remarks>
public sealed class JsonSerializableTests
{
    private const string Subject = "session event \"tool/result\" at seq 0";

    private static ToolResultEvent WithMeta(object? meta) =>
        new(
            1,
            1,
            Messages.CreateToolResultMessage(new ToolCallId("call-1"), [new TextBlock("ok")], isError: false),
            Meta: meta)
        {
            SurfaceOp = SurfaceOp.Append,
            Seq = new SessionSeq(0),
            Time = 0,
        };

    [Fact]
    public void AcceptsPlainJsonMeta()
    {
        // 字典 + 列表 + 基本值：这就是"JSON 树"在本仓能用的表达方式。
        var meta = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["path"] = "/work/a.txt",
            ["added"] = 12,
            ["ratio"] = 0.5,
            ["ok"] = true,
            ["nothing"] = null,
            ["lines"] = new List<object?> { 1, "two", false, null },
        };

        SessionEventValidation.ValidateEventData(WithMeta(meta), Subject);
    }

    [Fact]
    public void RejectsAnOpaqueObjectAsMeta()
    {
        var failure = Assert.Throws<InvalidOperationException>(
            () => SessionEventValidation.ValidateEventData(WithMeta(new object()), Subject));

        // 点名到字段：只说"不可序列化"而不说是哪个字段，用户没法定位。
        Assert.Contains("data.meta", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RejectsACyclicMeta()
    {
        var list = new List<object?>();
        list.Add(list);

        _ = Assert.Throws<InvalidOperationException>(
            () => SessionEventValidation.ValidateEventData(WithMeta(list), Subject));
    }

    [Fact]
    public void RejectsValuesJsonCannotCarry()
    {
        // 日期、非有限数：都能构造出来，但序列化之后**读不回来同一个值**。
        _ = Assert.Throws<InvalidOperationException>(
            () => SessionEventValidation.ValidateEventData(WithMeta(DateTime.UtcNow), Subject));
        _ = Assert.Throws<InvalidOperationException>(
            () => SessionEventValidation.ValidateEventData(WithMeta(double.NaN), Subject));
        _ = Assert.Throws<InvalidOperationException>(
            () => SessionEventValidation.ValidateEventData(WithMeta(double.PositiveInfinity), Subject));
    }

    [Fact]
    public void RejectsANestedUnserializableValue()
    {
        // 深处的坏值也要抓：只看顶层会让"包一层字典就过关"。
        var meta = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["outer"] = new List<object?> { new Dictionary<string, object?>(StringComparer.Ordinal) { ["x"] = new object() } },
        };

        _ = Assert.Throws<InvalidOperationException>(
            () => SessionEventValidation.ValidateEventData(WithMeta(meta), Subject));
    }

    [Fact]
    public void RejectsAnOpaqueUnknownEventData()
    {
        var unknown = new UnknownSessionEvent("vendor/custom", new object())
        {
            Seq = new SessionSeq(0),
            Time = 0,
        };

        var failure = Assert.Throws<InvalidOperationException>(
            () => SessionEventValidation.ValidateEventData(unknown, "session event \"vendor/custom\" at seq 0"));

        Assert.Contains("data", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AcceptsAPlainUnknownEventData()
    {
        var unknown = new UnknownSessionEvent("vendor/custom", new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["kind"] = "thing",
            ["count"] = 2,
        })
        {
            Seq = new SessionSeq(0),
            Time = 0,
        };

        SessionEventValidation.ValidateEventData(unknown, "session event \"vendor/custom\" at seq 0");
    }
}
