namespace Dsh.TestSupport.Fixtures;

using Dsh.TestSupport.Json;

/// <summary>
/// 一次模型调用的回放条目。
/// </summary>
/// <remarks>
/// 对应上游 <c>llm-replay</c> 的 <c>ReplayEntry</c> 联合类型。三种形态各有明确的来路：
/// </remarks>
public abstract record DshReplayEntry
{
    private DshReplayEntry()
    {
    }

    /// <summary>
    /// 正常流：按顺序吐出的 chunk。
    /// </summary>
    /// <param name="Stream">chunk 序列，最后一个是 <c>finish</c>。</param>
    public sealed record Chunks(IReadOnlyList<JsonValue> Stream) : DshReplayEntry;

    /// <summary>
    /// 吐完前缀 chunk 后失败。
    /// </summary>
    /// <param name="Stream">失败前已吐出的 chunk（可以是空）。</param>
    /// <param name="Message">错误消息。</param>
    /// <param name="Code">错误码。</param>
    /// <param name="Accepted">
    /// 失败是否被算作"已接受"。决定重试计数怎么走，因此不是诊断字段而是行为字段。
    /// </param>
    /// <remarks>
    /// <b>从会话日志派生不出这一种。</b>日志里"抛过"的痕迹是"流没有 <c>finish</c>"，
    /// 而那是不可回放的——上游为此要求场景补一份 <c>replay.override.json</c> sidecar。
    /// 详见 <see cref="DshSessionFixtureImporter"/> 的拒绝逻辑。
    /// </remarks>
    public sealed record Fails(
        IReadOnlyList<JsonValue> Stream,
        string Message,
        string Code,
        bool Accepted = false) : DshReplayEntry;

    /// <summary>
    /// 挂住不返回，用来演练取消。
    /// </summary>
    /// <param name="ReadyFile">前缀 chunk 消费完、开始等待取消时写出的标记文件；可为空。</param>
    public sealed record Hang(string? ReadyFile = null) : DshReplayEntry;
}
