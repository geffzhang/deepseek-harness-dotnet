namespace Dsh.Infra;

using System.Text.RegularExpressions;

/// <summary>重连策略的部分输入。</summary>
public sealed record McpReconnectInput
{
    public bool? Enabled { get; init; }
    public long? InitialDelayMs { get; init; }
    public long? MaxDelayMs { get; init; }
    public long? MaxAttempts { get; init; }
}

/// <summary>已解析的重连策略。</summary>
public sealed record McpReconnectPolicy(
    bool Enabled,
    long InitialDelayMs,
    long MaxDelayMs,
    long MaxAttempts);

/// <summary>mcp-client 的 serverName 校验与重连配置解析。</summary>
public static class McpClientConfigRules
{
    private const long MaxTimerDelayMs = int.MaxValue;
    private const string ServerNamePattern = "^[A-Za-z0-9_-]{1,32}$";

    private static readonly Regex ServerNameRegex = new(
        ServerNamePattern, RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>serverName 必须是 1–32 位 ASCII 名字字符。</summary>
    public static bool IsValidServerName(string? name) =>
        name is not null && ServerNameRegex.IsMatch(name);

    /// <summary>已给的重连字段按默认值合并，并逐项校验范围。</summary>
    public static McpReconnectPolicy ResolveReconnect(McpReconnectInput? input)
    {
        input ??= new McpReconnectInput();
        var policy = new McpReconnectPolicy(
            input.Enabled ?? true,
            input.InitialDelayMs ?? 500,
            input.MaxDelayMs ?? 30_000,
            input.MaxAttempts ?? 10);

        Require(policy.InitialDelayMs is >= 1 and <= MaxTimerDelayMs, "initialDelayMs is out of range");
        Require(policy.MaxDelayMs is >= 1 and <= MaxTimerDelayMs, "maxDelayMs is out of range");
        Require(policy.MaxAttempts is >= 1 and <= long.MaxValue, "maxAttempts is out of range");
        return policy;
    }

    /// <summary>按 transport 校验必填的端点字段。</summary>
    public static void ValidateEndpoint(string transport, string? command, string? url)
    {
        switch (transport)
        {
            case "stdio":
                Require(!string.IsNullOrEmpty(command), "stdio requires a command");
                break;
            case "streamable-http":
                Require(!string.IsNullOrEmpty(url), "streamable-http requires a url");
                break;
            default:
                throw new ArgumentException($"unsupported transport {transport}");
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new ArgumentException(message);
    }
}
