namespace Dsh.Session.Json.Tests;

using Dsh.Session;
using Dsh.Session.Format;

/// <summary>
/// §403：上游 <c>SessionEventMap['working-directory/change']</c>
/// （<c>packages/session/working-directory/src/index.ts:36-39</c>，载荷 <c>{ cwd: string }</c>）
/// 在本仓的强类型事件臂与线格式。
/// </summary>
/// <remarks>
/// <para>
/// ⚠️ **这一格此前由 <see cref="UnknownSessionEvent"/> 兜底**：事件名早在
/// <c>KnownSessionEventTypes</c> 里，但编解码只当它是原样 JSON。本片把它提升为封闭集里
/// 的一员，判据因此按格钉住「写出去的字节」「读回来的强类型」「畸形载荷当场拒」三件事，
/// 而不是只判 <c>Type</c> 这一个恒真字符串（§198「结构恒真 ≠ 没得判」）。
/// </para>
/// <para>
/// ⚠️ **读侧是另一个实现，必须单独判**：会话内存里存的是 record，折叠拿到的也是 record，
/// <see cref="SessionEventReader"/> 一次都不会被调到；只判写一侧的话
/// 「今天写的日志明天读不回来」没有任何东西会红。
/// </para>
/// <para>
/// ⚠️ 期望值只抄上游字面量整句；不引用生产常量。每条失败方向都配成功路径正对照。
/// </para>
/// </remarks>
public sealed class WorkingDirectoryChangeJsonTests
{
    private const string Cwd = "/work/project";
    private const string Written =
        "{\"type\":\"working-directory/change\",\"seq\":3,\"time\":4,\"data\":{\"cwd\":\"/work/project\"}}";

    /// <summary>写盘逐字：<c>data</c> 只有 <c>cwd</c>，没有可选键、没有 null。</summary>
    [Fact]
    public void Encode_WritesOnlyTheCwdKey()
    {
        Assert.Equal(Written, Bridge.Text(Change()));
        Assert.Equal(SessionEventTypes.WorkingDirectoryChange, Change().Type);
    }

    /// <summary>读回来仍是强类型、<c>Cwd</c> 逐字；再写一次字节不变。</summary>
    /// <remarks>
    /// <b>「字节不变」比「字段相等」更严</b>，而这一层要的正是前者：同一段历史两次落盘
    /// 不同字节，检查点与日志就对不上账。若新臂没登记进读侧，这里会读成
    /// <see cref="UnknownSessionEvent"/> 而当场红。
    /// </remarks>
    [Fact]
    public void RoundTrip_PreservesTheExactBytesAndTheStrongType()
    {
        var read = Rows.RoundTrip(Change());

        var changed = Assert.IsType<WorkingDirectoryChangeEvent>(read);
        Assert.Equal(Cwd, changed.Cwd);
        Assert.Equal(Written, Bridge.Text(read));
    }

    /// <summary>缺 <c>cwd</c> 在读侧抛，不落回空字符串。</summary>
    [Fact]
    public void Decode_RejectsAMissingCwd()
    {
        var error = Assert.Throws<SessionFormatException>(
            () => DecodePayload("{}"));

        Assert.Contains("cwd", error.Message, StringComparison.Ordinal);

        // 正对照：同一条记录补上 cwd 就能读回来，证明拒绝来自载荷而不是整条链被废掉。
        var healthy = DecodePayload("{\"cwd\":\"/work/project\"}");
        Assert.Equal(Cwd, Assert.IsType<WorkingDirectoryChangeEvent>(healthy).Cwd);
    }

    /// <summary><c>cwd</c> 不是字符串也抛；上游类型写不出这种形状，只能从字节读进来。</summary>
    [Fact]
    public void Decode_RejectsANonStringCwd()
    {
        var error = Assert.Throws<SessionFormatException>(
            () => DecodePayload("{\"cwd\":3}"));

        Assert.Contains("cwd", error.Message, StringComparison.Ordinal);

        var healthy = DecodePayload("{\"cwd\":\"/work/other\"}");
        Assert.Equal("/work/other", Assert.IsType<WorkingDirectoryChangeEvent>(healthy).Cwd);
    }

    /// <summary>新增的 case 没有把 default 吞掉：未知名仍走原样 JSON 出口。</summary>
    /// <remarks>
    /// <b>这是「只有这一遍才走的后果」</b>：把 <c>default</c> 改成强类型构造、
    /// 或把新 case 写成兜底，都会让这一条红；只判前面四条的话那种改法全绿。
    /// </remarks>
    [Fact]
    public void Decode_LeavesUnknownTypesOpaque()
    {
        var opaque = Rows.Decode(Rows.Raw(
            ("type", new SessionJsonString("vendor/custom-event")),
            ("seq", SessionJsonNumber.Of(3)),
            ("time", SessionJsonNumber.Of(4)),
            ("data", SessionJsonText.Parse("{\"payload\":1}"))));

        Assert.IsType<UnknownSessionEvent>(opaque);
        Assert.Equal("vendor/custom-event", opaque.Type);
    }

    private static WorkingDirectoryChangeEvent Change() =>
        new(Cwd) { Seq = Bridge.Seq, Time = 4 };

    /// <summary>手搓一条 <c>working-directory/change</c> 记录并读回来。</summary>
    /// <param name="payload">载荷 JSON；畸形载荷编码器永远产不出，只能直接拼记录。</param>
    /// <returns>读回来的事件。</returns>
    private static SessionEvent DecodePayload(string payload) =>
        Rows.Decode(Rows.Raw(
            ("type", new SessionJsonString(SessionEventTypes.WorkingDirectoryChange)),
            ("seq", SessionJsonNumber.Of(3)),
            ("time", SessionJsonNumber.Of(4)),
            ("data", SessionJsonText.Parse(payload))));
}
