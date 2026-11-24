namespace Dsh.Commands;

using Dsh.Session;

/// <summary>
/// 一次命令执行的<b>开括号</b>（上游 <c>command/run</c>）。
/// </summary>
/// <param name="CommandId">这次执行的配对 id。</param>
/// <param name="Name">命令名（不含斜杠）。</param>
/// <param name="Arguments">原始输入；命令声明 <c>recordInput: false</c> 时为 <see langword="null"/>。</param>
/// <remarks>
/// <para>
/// <b>⚠️ 这两条记录**不进模型可见表面**。</b> 上游注释：*"Both are direct log-only appends —
/// no turn wraps them"*。命令是用户与宿主之间的事，模型不该看见"用户敲了 /compact"。
/// </para>
/// <para>
/// <b>⚠️ 没有命令能进处理器之前，什么都不记。</b> 上游：*"Admission misses (syntax or unknown name)
/// log nothing — they never entered a handler."* 一个拼错的命令不该在会话日志里留下痕迹。
/// </para>
/// </remarks>
public sealed record CommandRun(
    CommandId CommandId,
    string Name,
    string? Arguments = null)
{
    /// <summary>线上类型标签。</summary>
    public static string EventType => CommandEventTypes.Run;

    /// <summary>转成可追加的会话事件。</summary>
    /// <returns>只进日志的会话事件。</returns>
    public UnknownSessionEvent ToSessionEvent() => new(
        EventType,
        new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["commandId"] = CommandId.Value,
            ["name"] = Name,
            ["args"] = Arguments,
        });
}

/// <summary>
/// 一次命令执行的<b>闭括号</b>（上游 <c>command/done</c>）。
/// </summary>
/// <param name="CommandId">这次执行的配对 id（与 run 一致）。</param>
/// <param name="IsSuccess">成功还是错误。</param>
/// <param name="Text">给人看的文本；可为 <see langword="null"/>。</param>
/// <param name="SourceEventSeq">成功时可能指向一条更早的源事件。</param>
/// <remarks>
/// <b>⚠️ 失败也要写。</b> 只写 run 不写 done 会让日志停在"执行中"——
/// 而那样的记录与"崩在处理器里"无法区分。
/// </remarks>
public sealed record CommandDone(
    CommandId CommandId,
    bool IsSuccess,
    string? Text = null,
    long? SourceEventSeq = null)
{
    /// <summary>线上类型标签。</summary>
    public static string EventType => CommandEventTypes.Done;

    /// <summary>转成可追加的会话事件。</summary>
    /// <returns>只进日志的会话事件。</returns>
    /// <remarks>
    /// <b>⚠️ <see cref="SourceEventSeq"/> 只在成功时写。</b> 一次失败的执行没有"产出了哪条事件"——
    /// 写一个错误的源序号会让 UI 跳到一个毫不相关的位置。
    /// </remarks>
    public UnknownSessionEvent ToSessionEvent() => new(
        EventType,
        new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["commandId"] = CommandId.Value,
            ["kind"] = IsSuccess ? "success" : "error",
            ["text"] = Text,
            ["sourceEventSeq"] = IsSuccess ? SourceEventSeq : null,
        });
}

/// <summary>命令生命周期事件的线上类型标签。</summary>
/// <remarks>
/// <b>⚠️ 常量放在命令域里，不去改 <c>Dsh.Session</c>。</b> 与 §606 的压缩事件同一条理由：
/// 这两个标签在会话的"已知事件类型"清单里，但**定义它们的语义是命令的职责**。
/// </remarks>
public static class CommandEventTypes
{
    /// <summary>一次命令执行开始。</summary>
    public const string Run = "command/run";

    /// <summary>一次命令执行结束（成功或失败）。</summary>
    public const string Done = "command/done";
}
