using Dsh.Schema;

namespace Dsh.Tools;

/// <summary>
/// 终端控制器的配置与其解析入口（上游 <c>TerminalController.Config</c> 的 <c>z</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>声明逐字对应上游 <c>static Config</c> 的 schemastery 链。</b> 逐个字段的
/// <c>.step(1)</c>/<c>.min(...)</c>/<c>.max(...)</c>/<c>.default(...)</c> 都照抄，
/// 因为判据正是按这些边界打红的。
/// </para>
/// <para>
/// <b>⚠️ 三个时长字段的「允许 0」不一致，这是刻意的。</b>
/// <c>unattendedTimeoutMs</c> 的 <c>min</c> 是 <b>0</b>——0 表示"禁用自动回收"，
/// 是一个合法配置；而 <c>activityPollIntervalMs</c>/<c>cleanupRetryMs</c> 的 <c>min</c> 是
/// <b>1</b>——0 间隔会让观察/重试变成忙等，必须拒绝。
/// 把三者写成同一个下限，就会让"禁用回收"无法配置，或者让忙等成为合法值。
/// </para>
/// <para>
/// <b>⚠️ 上界是 <c>MAX_SAFE_INTEGER</c>（2^53−1），不是 <see cref="long.MaxValue"/>。</b>
/// 上游用 <c>Number.MAX_SAFE_INTEGER</c>，比它更大的整数在 JS 里已经不能精确表示；
/// 判据专门用 <c>MAX_SAFE_INTEGER + 1</c> 打红。本仓用 <see cref="int"/> 存这些值
/// （见 <see cref="TerminalRetentionPolicy"/>），所以更小的界在这里同样有效——
/// 但**上界本身的字面量要照抄**，否则"恰好等于 MAX_SAFE_INTEGER"与"大 1"之间就没有分界。
/// </para>
/// </remarks>
/// <param name="Shell">显式的 shell profile；缺席时用执行环境的默认 shell。</param>
/// <param name="ShellCandidates">新建终端时供 shell 选择器检查的可执行名或路径。</param>
/// <param name="MaxTerminals">每个会话最多保留的终端与待分配数。</param>
/// <param name="MaxCols">终端最大列数。</param>
/// <param name="MaxRows">终端最大行数。</param>
/// <param name="Scrollback">为保持重连客户端而保留的屏幕历史行数。</param>
/// <param name="MaxBufferedBytes">每个输出跟随者排队的 UTF-8 帧字节上限。</param>
/// <param name="MaxInputBytes">单条输入命令的原始 UTF-8 字节上限。</param>
/// <param name="DisposeGraceMs">进程终止的宽限期（毫秒）。</param>
/// <param name="UnattendedTimeoutMs">无窗口持有时的连续确认空闲时长；0 表示禁用回收。</param>
/// <param name="ActivityPollIntervalMs">无人附着时观察 shell 与进程的间隔。</param>
/// <param name="CleanupRetryMs">清理失败后的重试延迟。</param>
public sealed record TerminalConfig(
    TerminalShell? Shell,
    IReadOnlyList<string> ShellCandidates,
    int MaxTerminals,
    int MaxCols,
    int MaxRows,
    int Scrollback,
    int MaxBufferedBytes,
    int MaxInputBytes,
    int DisposeGraceMs,
    int UnattendedTimeoutMs,
    int ActivityPollIntervalMs,
    int CleanupRetryMs)
{
    /// <summary>默认的候选 shell 名（上游 <c>.default([...])</c>）。</summary>
    public static IReadOnlyList<string> DefaultShellCandidates { get; } =
        ["zsh", "bash", "fish", "pwsh", "powershell", "cmd"];

    /// <summary>JS 的 <c>Number.MAX_SAFE_INTEGER</c>（2^53−1）。</summary>
    public const double MaxSafeInteger = 9007199254740991d;
}

/// <summary>终端配置的 schema 与解析入口。</summary>
public static class TerminalConfigSchema
{
    /// <summary>上游 <c>static Config</c> 的等价声明。</summary>
    /// <remarks>
    /// <c>shell</c> 是 <c>union([object({...}), const(undefined)])</c>：允许**整个缺席**，
    /// 但一旦出现就必须带 <c>path</c> 与 <c>name</c>（<c>args</c> 有缺省空列表）。
    /// 上游写成 union 而不是 <c>optional(object)</c>，是因为加载器可能显式写入 <c>undefined</c>。
    /// </remarks>
    public static SchemaNode Node { get; } = SchemaNode.Object(new Dictionary<string, SchemaNode>(StringComparer.Ordinal)
    {
        ["shell"] = SchemaNode.Union(
            SchemaNode.Const(null),
            SchemaNode.Object(new Dictionary<string, SchemaNode>(StringComparer.Ordinal)
            {
                ["path"] = SchemaNode.String().Required(),
                ["name"] = SchemaNode.String().Required(),
                ["args"] = SchemaNode.Array(SchemaNode.String()).Default(Array.Empty<string>()),
            })),
        ["shellCandidates"] = SchemaNode.Array(SchemaNode.String())
            .Default(TerminalConfig.DefaultShellCandidates.ToArray()),
        ["maxTerminals"] = SchemaNode.Number().Step(1).Min(1).Default(8),
        ["maxCols"] = SchemaNode.Number().Step(1).Min(2).Default(500),
        ["maxRows"] = SchemaNode.Number().Step(1).Min(1).Default(200),
        ["scrollback"] = SchemaNode.Number().Step(1).Min(0).Default(1000),
        ["maxBufferedBytes"] = SchemaNode.Number().Step(1).Min(1024).Default(2 * 1024 * 1024),
        ["maxInputBytes"] = SchemaNode.Number().Step(1).Min(1).Default(64 * 1024),
        ["disposeGraceMs"] = SchemaNode.Number().Step(1).Min(1).Default(1000),
        ["unattendedTimeoutMs"] = SchemaNode.Number().Step(1).Min(0).Max(TerminalConfig.MaxSafeInteger).Default(7_200_000),
        ["activityPollIntervalMs"] = SchemaNode.Number().Step(1).Min(1).Max(TerminalConfig.MaxSafeInteger).Default(30_000),
        ["cleanupRetryMs"] = SchemaNode.Number().Step(1).Min(1).Max(TerminalConfig.MaxSafeInteger).Default(60_000),
    });

    /// <summary>解析并规范化一份配置。</summary>
    /// <param name="raw">未经验证的加载器输入。</param>
    /// <returns>规范化之后的配置。</returns>
    /// <exception cref="InvalidOperationException">schema 拒绝了它；消息为 <c>invalid config: </c> 加第一条问题。</exception>
    public static TerminalConfig Parse(object? raw)
    {
        var result = Node.Validate(raw);
        if (result.Issues is { Count: > 0 })
        {
            throw new InvalidOperationException($"invalid config: {result.Issues[0].Message}");
        }

        var data = result.Value!;
        return new TerminalConfig(
            Shell: ReadShell(data),
            ShellCandidates: ReadStrings(data, "shellCandidates", TerminalConfig.DefaultShellCandidates),
            MaxTerminals: ReadInt(data, "maxTerminals", 8),
            MaxCols: ReadInt(data, "maxCols", 500),
            MaxRows: ReadInt(data, "maxRows", 200),
            Scrollback: ReadInt(data, "scrollback", 1000),
            MaxBufferedBytes: ReadInt(data, "maxBufferedBytes", 2 * 1024 * 1024),
            MaxInputBytes: ReadInt(data, "maxInputBytes", 64 * 1024),
            DisposeGraceMs: ReadInt(data, "disposeGraceMs", 1000),
            UnattendedTimeoutMs: ReadInt(data, "unattendedTimeoutMs", 7_200_000),
            ActivityPollIntervalMs: ReadInt(data, "activityPollIntervalMs", 30_000),
            CleanupRetryMs: ReadInt(data, "cleanupRetryMs", 60_000));
    }

    private static TerminalShell? ReadShell(object data)
    {
        if (!TryMember(data, "shell", out var shell) || shell is null) return null;
        var path = ReadString(shell, "path") ?? string.Empty;
        var name = ReadString(shell, "name") ?? string.Empty;
        return new TerminalShell(path, ReadStrings(shell, "args", []), name);
    }

    private static bool TryMember(object data, string name, out object? value)
    {
        if (data is IReadOnlyDictionary<string, object?> read)
        {
            return read.TryGetValue(name, out value);
        }

        value = null;
        return false;
    }

    private static string? ReadString(object data, string name)
    {
        if (!TryMember(data, name, out var value) || value is null) return null;
        return value as string ?? Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture);
    }

    private static int ReadInt(object data, string name, int fallback)
    {
        if (!TryMember(data, name, out var value) || value is null) return fallback;
        return value switch
        {
            int integer => integer,
            long wide => (int)wide,
            double real => (int)real,
            _ => fallback,
        };
    }

    private static IReadOnlyList<string> ReadStrings(object data, string name, IReadOnlyList<string> fallback)
    {
        if (!TryMember(data, name, out var value) || value is null) return fallback;
        if (value is System.Collections.IEnumerable items and not string)
        {
            var result = new List<string>();
            foreach (var item in items)
            {
                if (item is string text) result.Add(text);
            }

            return result;
        }

        return fallback;
    }
}
