namespace Dsh.TestSupport.Fixtures;

/// <summary>
/// 一个录制会话的回放夹具。
/// </summary>
/// <remarks>
/// <para>
/// 形状是照着上游 <c>SessionScript</c> 定的，但有两处**刻意的取舍**，写在这里免得后来者当作疏漏：
/// </para>
/// <para>
/// <b>① 不含 prompt。</b> 上游的 <c>SessionScript</c> 里没有提示词——提示词由场景**现场**给，
/// 夹具只回答"模型会怎么回"。把 prompt 抄进夹具会制造一种静默不一致：改了 prompt、忘了改夹具，
/// 测试仍然绿，因为夹具自己的 prompt 跟着一起变。宁可让 prompt 只有一个来源。
/// </para>
/// <para>
/// <b>② 不含时间。</b> 录制里的 <c>time</c> / <c>time0</c> / <c>dt</c> 只用于重建"每个 delta 原来的
/// 时间戳"，而回放的节奏由 <c>paceMs</c> 现定。把录制时间带进夹具，等于把"机器快慢"写进期望值。
/// 所以展开时**丢掉时间、只留 chunk 边界**——注意丢的是时间，不是边界：
/// 每个 delta 仍然是一次独立的 chunk，这一点必须保住（见下）。
/// </para>
/// <para>
/// <b>关于"chunk 粗化"（<c>N005</c>）：</b> 从会话日志派生**是无损的**。
/// 日志里的 packed 行（<c>text-chunks</c> / <c>reasoning-chunks</c> / <c>tool-call-chunks</c>）
/// 用 <c>dt[]</c> + <c>texts[]</c> 把每一个 delta 原样存下来，展开就逐条还原。
/// 粗化只发生在**手写**的 override 夹具上——那种情况由 <see cref="DshReplayEntry.Fails"/>
/// 和 sidecar 显式承担，不会静默发生。
/// </para>
/// </remarks>
public sealed record DshSessionFixture
{
    /// <summary>录制的会话 id。<b>仅用于诊断</b>——实际运行的 id 一定不同。</summary>
    public required string RecordedSessionId { get; init; }

    /// <summary>会话创建时间。它是父/子脚本的**确定性排序键**（父早于子）。</summary>
    public required long CreatedAt { get; init; }

    /// <summary>是否为父会话。用于打破 <see cref="CreatedAt"/> 相等时的平局——父会话总先发第一次模型调用。</summary>
    public required bool Primary { get; init; }

    /// <summary>按录制顺序排列的、每次 <c>stream()</c> 调用对应的回放条目。</summary>
    public required IReadOnlyList<DshReplayEntry> Entries { get; init; }

    /// <summary>来源日志声明的会话格式代次。</summary>
    public required int SourceFormatVersion { get; init; }
}
