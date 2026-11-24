namespace Dsh.Compaction;

using Dsh.Commands;
using Dsh.Session;

/// <summary>
/// 压缩事务的<b>开括号</b>（上游 <c>session.append('compaction/start', lifecycle)</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 它是强类型的包装，落盘时是 <see cref="UnknownSessionEvent"/>。</b>
/// `compaction/start` 已经在会话的"已知事件类型"清单里，但**没有强类型的事件子类**——
/// 会话层不认识压缩域的 <see cref="CompactionId"/>（依赖方向不允许），所以那四个
/// <c>compaction/*</c> 类型在会话日志里都是以"不透明 JSON 树"的形式存在的。
/// </para>
/// <para>
/// <b>⚠️ 这不是偷懒，是依赖方向的必然结果。</b> 上游用 TypeScript 的模块增强
/// （<c>declare module</c>）把载荷类型留在各自的包里；本仓没有那个机制，
/// 于是选择"会话层存不透明树 + 压缩层提供强类型读写"——
/// **类型安全留在需要它的那一侧，日志格式保持中立。**
/// </para>
/// </remarks>
/// <param name="CompactionId">这次事务的身份。</param>
/// <param name="Turn">所属回合；人工压缩（空闲时）为 <see langword="null"/>。</param>
/// <param name="SourceCommandId">发起它的命令身份（<c>/compact</c> 时有值）。</param>
public sealed record CompactionStart(
    CompactionId CompactionId,
    long? Turn = null,
    string? SourceCommandId = null)
{
    /// <summary>线上类型标签。</summary>
    public static string EventType => CompactionEventTypes.Start;

    /// <summary>转成可追加的会话事件。</summary>
    /// <returns>带不透明载荷的会话事件。</returns>
    /// <remarks>
    /// <b>⚠️ 载荷是一个有序的标量字典，不是任意对象。</b> 会话层只保证"能持久化、能复制"；
    /// 压缩层负责解释它。用字典（而不是序列化成一段字符串）保留了"字段名可读"这一点——
    /// 一段裸 JSON 字符串在日志里没办法快速扫读。
    /// </remarks>
    public UnknownSessionEvent ToSessionEvent() => new(
        EventType,
        new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["compactionId"] = CompactionId.Value,
            ["turn"] = Turn,
            ["sourceCommandId"] = SourceCommandId,
        });
}

/// <summary>
/// 压缩事务的<b>闭括号</b>（上游 <c>session.append('compaction/end', …)</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 失败也要写，而且要把错误带进去。</b> 只写 start 不写 end 会让日志永远停在
/// "进行中"——恢复时无法区分"崩在压缩途中"与"压缩跑完了但记录丢了"，
/// 而这两种情况的处理完全不同（前者要重做，后者不能重做）。
/// </para>
/// </remarks>
/// <param name="CompactionId">这次事务的身份（与 start 一致）。</param>
/// <param name="Turn">所属回合；人工压缩为 <see langword="null"/>。</param>
/// <param name="SourceCommandId">发起它的命令身份。</param>
/// <param name="Error">失败时的错误链摘要；成功时为 <see langword="null"/>。</param>
public sealed record CompactionEnd(
    CompactionId CompactionId,
    long? Turn = null,
    string? SourceCommandId = null,
    string? Error = null)
{
    /// <summary>线上类型标签。</summary>
    public static string EventType => CompactionEventTypes.End;

    /// <summary>这次事务是否成功收尾。</summary>
    /// <remarks>
    /// <b>⚠️ "没有错误"就是成功。</b> 不要再引入一个 <c>ok</c> 布尔——两者可能矛盾
    /// （<c>ok: true</c> 且带 error），而那时没有任何依据判断哪个为准。
    /// </remarks>
    public bool Succeeded => Error is null;

    /// <summary>转成可追加的会话事件。</summary>
    /// <returns>带不透明载荷的会话事件。</returns>
    public UnknownSessionEvent ToSessionEvent() => new(
        EventType,
        new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["compactionId"] = CompactionId.Value,
            ["turn"] = Turn,
            ["sourceCommandId"] = SourceCommandId,
            ["error"] = Error,
        });
}

/// <summary>从会话事件里读回压缩事件（强类型侧）。</summary>
/// <remarks>
/// <b>⚠️ 读回时"缺失的字段"要如实给出 <see langword="null"/>，不能猜。</b>
/// 一条只写了 <c>compactionId</c> 的 start 记录（旧版本写的）仍应能读出来——
/// **它只是缺少可选取值，不是畸形**。
/// </remarks>
public static class CompactionEventReader
{
    /// <summary>尝试把一条会话事件读成压缩开始。</summary>
    /// <param name="evt">会话事件。</param>
    /// <param name="start">读出的开始记录。</param>
    /// <returns>这条事件是压缩开始时为 <see langword="true"/>。</returns>
    public static bool TryReadStart(SessionEvent? evt, out CompactionStart start)
    {
        start = null!;
        if (evt is not UnknownSessionEvent unknown || unknown.Type != CompactionEventTypes.Start)
        {
            return false;
        }

        var fields = Fields(unknown);
        if (!fields.TryGetValue("compactionId", out var id) || id is not string value) return false;

        start = new CompactionStart(
            new CompactionId(value),
            AsLong(fields, "turn"),
            AsString(fields, "sourceCommandId"));
        return true;
    }

    /// <summary>尝试把一条会话事件读成压缩结束。</summary>
    /// <param name="evt">会话事件。</param>
    /// <param name="end">读出的结束记录。</param>
    /// <returns>这条事件是压缩结束时为 <see langword="true"/>。</returns>
    public static bool TryReadEnd(SessionEvent? evt, out CompactionEnd end)
    {
        end = null!;
        if (evt is not UnknownSessionEvent unknown || unknown.Type != CompactionEventTypes.End)
        {
            return false;
        }

        var fields = Fields(unknown);
        if (!fields.TryGetValue("compactionId", out var id) || id is not string value) return false;

        end = new CompactionEnd(
            new CompactionId(value),
            AsLong(fields, "turn"),
            AsString(fields, "sourceCommandId"),
            AsString(fields, "error"));
        return true;
    }

    /// <summary>把不透明载荷读成字段字典。</summary>
    /// <param name="evt">事件。</param>
    /// <returns>字段字典；载荷不是字典时为空字典。</returns>
    /// <remarks>
    /// <b>⚠️ 载荷为空是合法的</b>（一条只有类型没有字段的记录）。返回空字典让上层按"缺字段"处理，
    /// 而不是抛——抛会让一条存在但信息不全的记录变成"读日志失败"。
    /// </remarks>
    private static IReadOnlyDictionary<string, object?> Fields(UnknownSessionEvent evt) =>
        evt.Data as IReadOnlyDictionary<string, object?>
        ?? (IReadOnlyDictionary<string, object?>)new Dictionary<string, object?>();

    /// <summary>从字段字典取一个可空字符串。</summary>
    /// <param name="fields">字段。</param>
    /// <param name="name">字段名。</param>
    /// <returns>字符串；缺失或类型不符时为 <see langword="null"/>。</returns>
    private static string? AsString(IReadOnlyDictionary<string, object?> fields, string name) =>
        fields.TryGetValue(name, out var value) ? value as string : null;

    /// <summary>从字段字典取一个可空整数。</summary>
    /// <param name="fields">字段。</param>
    /// <param name="name">字段名。</param>
    /// <returns>整数；缺失或类型不符时为 <see langword="null"/>。</returns>
    /// <remarks>
    /// <b>⚠️ 同时接受 <see cref="int"/> 与 <see cref="long"/>。</b> 载荷进出的路上可能被
    /// JSON 层规范化成其中一种，只认一种会让"读回来是 null"变成一个很难查的问题。
    /// </remarks>
    private static long? AsLong(IReadOnlyDictionary<string, object?> fields, string name) =>
        fields.TryGetValue(name, out var value)
            ? value switch
            {
                int i => i,
                long l => l,
                _ => null,
            }
            : null;
}

/// <summary>
/// 压缩事件的线上类型标签。
/// </summary>
/// <remarks>
/// <b>⚠️ 常量放在压缩域里，不去改 <c>Dsh.Session</c>。</b> 这两个标签在会话的
/// "已知事件类型"清单里（回放要认它们），但**定义它们的语义是压缩的职责**——
/// 与 <c>checkpoint</c> 的来源标记（<c>compact-checkpoint</c>）同一类。
/// </remarks>
public static class CompactionEventTypes
{
    /// <summary>一次压缩事务开始。</summary>
    public const string Start = "compaction/start";

    /// <summary>一次压缩事务结束（成功或失败）。</summary>
    public const string End = "compaction/end";
}
