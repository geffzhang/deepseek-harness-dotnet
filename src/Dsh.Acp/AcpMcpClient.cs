namespace Dsh.Acp;

using System.Collections;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dsh.Tools;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

/// <summary>断线自动重连策略（上游 <c>dsh-mcp-client::ReconnectConfig</c>）。</summary>
/// <param name="Enabled">连接断开后是否自动重连（默认 <see langword="true"/>）。</param>
/// <param name="InitialDelayMs">首次重连等待毫秒；每次连续失败翻倍（默认 500）。</param>
/// <param name="MaxDelayMs">退避上限毫秒；也是"连接稳定到足以重置预算"的窗口（默认 30000）。</param>
/// <param name="MaxAttempts">一次断线里允许的连续失败次数（默认 10）。</param>
public sealed record AcpMcpReconnectConfig(
    bool? Enabled = null,
    int? InitialDelayMs = null,
    int? MaxDelayMs = null,
    int? MaxAttempts = null);

/// <summary>补齐默认值后的重连策略（上游 <c>ResolvedReconnectPolicy</c>）。</summary>
/// <param name="Enabled">是否自动重连。</param>
/// <param name="InitialDelayMs">首次重连等待毫秒。</param>
/// <param name="MaxDelayMs">退避上限毫秒。</param>
/// <param name="MaxAttempts">一次断线里的最大连续失败次数。</param>
public sealed record AcpMcpResolvedReconnectPolicy(
    bool Enabled,
    int InitialDelayMs,
    int MaxDelayMs,
    int MaxAttempts)
{
    /// <summary>上游 <c>RECONNECT_DEFAULTS</c>：启用、500ms 起步、30s 封顶、最多 10 次。</summary>
    public static AcpMcpResolvedReconnectPolicy Defaults { get; } = new(true, 500, 30_000, 10);
}

/// <summary>一条已发现 MCP 工具的身份（原始名 ＋ 模型可见公开名 ＋ 契约 schema）。</summary>
/// <param name="RawName">服务端自己的工具名（只在 <c>tools/call</c> 线上发送）。</param>
/// <param name="PublicName"><see cref="AcpMcpClient.PublicToolName"/> 派生的模型可见名。</param>
/// <param name="Description">模型可见描述；服务端未给出时为空串。</param>
/// <param name="InputSchema">入参 JSON Schema（原始 wire 树）。</param>
/// <param name="OutputSchema">声明的结构化输出 schema；未声明时为 <see langword="null"/>。</param>
public sealed record AcpMcpTool(
    string RawName,
    string PublicName,
    string Description,
    JsonElement InputSchema,
    JsonElement? OutputSchema)
{
    /// <summary>
    /// 上游工具是否要求任务式执行（<c>execution.taskSupport === "required"</c>）。
    /// </summary>
    /// <remarks>
    /// 官方 C# SDK 2.5.0 的 <c>Tool</c> 不暴露 <c>execution</c>（反序列化时丢弃），
    /// 因此 <see cref="AcpMcpConnection.ListToolsAsync"/> 填出的这一格恒为
    /// <see langword="false"/>；保留它是为了让工具桥的 <c>taskRequired</c> 拒绝路径
    /// 在 SDK 补齐该字段后能直接接上。
    /// </remarks>
    public bool TaskRequired { get; init; }
}

/// <summary>
/// 真 MCP 客户端：用官方 C# SDK（<c>ModelContextProtocol</c>）的 stdio／Streamable HTTP
/// 传输连接一个 MCP 服务端，并把发现到的工具按稳定公开名暴露给上层。
/// </summary>
/// <remarks>
/// <para>
/// <b>§1082：本片只收"传输 ＋ 连接 ＋ 工具发现"这一格。</b> 上游
/// <c>@deepseek-ai/dsh-mcp-client</c> 的 1,209 行里，<c>transport.ts</c>（构造两种传输）、
/// <c>tools.ts::publicToolName</c>（公开名派生）、<c>connection.ts::resolveReconnectPolicy</c>
/// （重连策略校验）与 <c>index.ts</c> 的初始连接/指令归属在本片落地；工具注册进
/// <c>ToolRuntime</c>、<c>AcpMcpPlugin</c> 真挂载、断线重连监督循环与
/// <c>mcpResources</c>／<c>systemPrompt</c> 服务上下文留后续刀。
/// </para>
/// <para>
/// <b>形状差（按 §198 改钉等价后果、不新增差异号）：</b>
/// 上游 <c>object</c> 键未知时由 zod 静默剥离，本仓记录类型在编译期就不接受未知键；
/// 上游 setTimeout 上限是 <c>2^31-1</c>，本仓用同名常量
/// <see cref="MaxTimerDelayMs"/> 并把 <c>int?</c> 的越界检查落成同一句错误；
/// SDK 的 <c>McpClient</c> 是 2.5.0 的客户端类型（上游用 2.2.0 的 <c>Client</c>），
/// 两者都是同一协议传输层。
/// </para>
/// </remarks>
public static class AcpMcpClient
{
    /// <summary>JavaScript <c>setTimeout</c> 可接受的最大毫秒数（<c>2^31 - 1</c>）。</summary>
    public const int MaxTimerDelayMs = 2_147_483_647;

    /// <summary>模型可见工具名长度上限（DeepSeek function-name 契约）。</summary>
    private const int MaxPublicNameLength = 64;

    /// <summary>派生名里 SHA-256 身份摘要取的十六进制字符数。</summary>
    private const int IdentityHashLength = 12;

    /// <summary>
    /// 把原始 <c>reconnect</c> 配置解析成运行的策略；省略的键用默认值，
    /// 每一项界都在这里重判一次（上游 <c>resolveReconnectPolicy</c>）。
    /// </summary>
    /// <param name="config">原始重连配置；<see langword="null"/> 表示全部用默认值。</param>
    /// <param name="path">错误消息里的配置定位前缀。</param>
    /// <returns>补齐默认值并校验过的策略。</returns>
    public static AcpMcpResolvedReconnectPolicy ResolveReconnectPolicy(
        AcpMcpReconnectConfig? config,
        string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        var defaults = AcpMcpResolvedReconnectPolicy.Defaults;
        var enabled = config?.Enabled ?? defaults.Enabled;
        var initialDelayMs = config?.InitialDelayMs ?? defaults.InitialDelayMs;
        var maxDelayMs = config?.MaxDelayMs ?? defaults.MaxDelayMs;
        var maxAttempts = config?.MaxAttempts ?? defaults.MaxAttempts;

        if (initialDelayMs <= 0 || initialDelayMs > MaxTimerDelayMs)
        {
            throw new ArgumentException(
                $"{path}.initialDelayMs must be a positive finite number no greater than {MaxTimerDelayMs}");
        }

        if (maxDelayMs <= 0 || maxDelayMs > MaxTimerDelayMs)
        {
            throw new ArgumentException(
                $"{path}.maxDelayMs must be a positive finite number no greater than {MaxTimerDelayMs}");
        }

        if (initialDelayMs > maxDelayMs)
        {
            throw new ArgumentException(
                $"{path}.initialDelayMs must be less than or equal to maxDelayMs");
        }

        if (maxAttempts < 1)
        {
            throw new ArgumentException($"{path}.maxAttempts must be a positive integer");
        }

        return new AcpMcpResolvedReconnectPolicy(enabled, initialDelayMs, maxDelayMs, maxAttempts);
    }

    /// <summary>
    /// 派生一个 MCP 工具的模型可见公开名（上游 <c>tools.ts::publicToolName</c>）。
    /// </summary>
    /// <param name="serverName">稳定服务命名空间。</param>
    /// <param name="rawName">服务端原始工具名。</param>
    /// <returns>
    /// 干净输入（<c>mcp__&lt;serverName&gt;__&lt;rawName&gt;</c> 只含
    /// <c>[A-Za-z0-9_-]</c> 且不超过 64 字符）逐字返回；否则把非法字符换成
    /// <c>_</c>，末尾补 12 位 SHA-256 身份摘要（身份是
    /// <c>serverName + NUL + rawName</c>），总长保持 64 以内。
    /// </returns>
    public static string PublicToolName(string serverName, string rawName)
    {
        ArgumentNullException.ThrowIfNull(serverName);
        ArgumentNullException.ThrowIfNull(rawName);

        var joined = $"mcp__{serverName}__{rawName}";
        var normalized = NormalizePublicName(joined);
        if (string.Equals(normalized, joined, StringComparison.Ordinal)
            && normalized.Length <= MaxPublicNameLength)
        {
            return normalized;
        }

        var digest = Encoding.UTF8.GetBytes($"{serverName}\0{rawName}");
        var hash = Convert.ToHexString(SHA256.HashData(digest))
            .AsSpan(0, IdentityHashLength)
            .ToString()
            .ToLowerInvariant();
        var prefixLength = Math.Min(normalized.Length, MaxPublicNameLength - IdentityHashLength - 1);
        return $"{normalized[..prefixLength]}_{hash}";
    }

    /// <summary>
    /// 把父环境脱敏后叠上显式条目（上游 <c>transport.ts::buildChildEnv</c>）。
    /// </summary>
    /// <param name="parent">父环境快照；值为 <see langword="null"/> 的条目视为缺席。</param>
    /// <param name="extra">配置里显式写的环境变量；<b>在脱敏之后</b>合入并覆盖同名项。</param>
    /// <returns>可以交给 stdio 传输的完整环境字典。</returns>
    public static IReadOnlyDictionary<string, string> MergeChildEnvironment(
        IReadOnlyDictionary<string, string?> parent,
        IReadOnlyDictionary<string, string> extra)
    {
        ArgumentNullException.ThrowIfNull(parent);
        ArgumentNullException.ThrowIfNull(extra);

        var merged = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, value) in ScrubbedEnvironment.Scrub(parent))
        {
            merged[name] = value;
        }

        foreach (var (name, value) in extra)
        {
            merged[name] = value;
        }

        return merged;
    }

    /// <summary>取当前进程环境快照，脱敏后叠上配置里的显式条目。</summary>
    /// <param name="extra">配置里显式写的环境变量。</param>
    /// <returns>stdio 子进程环境。</returns>
    public static IReadOnlyDictionary<string, string> BuildChildEnvironment(
        IReadOnlyDictionary<string, string> extra)
    {
        ArgumentNullException.ThrowIfNull(extra);

        var parent = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            if (entry.Key is string name)
            {
                parent[name] = entry.Value as string;
            }
        }

        return MergeChildEnvironment(parent, extra);
    }

    /// <summary>把一条已校验的 stdio 配置映射成官方 SDK 的传输选项。</summary>
    /// <param name="config">stdio 客户端配置。</param>
    /// <returns>交给 <see cref="StdioClientTransport"/> 的选项。</returns>
    public static StdioClientTransportOptions CreateStdioOptions(AcpMcpStdioConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);

        var environment = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var (name, value) in BuildChildEnvironment(config.Env))
        {
            environment[name] = value;
        }

        return new StdioClientTransportOptions
        {
            Name = $"mcp-client({config.ServerName})",
            Command = config.Command,
            Arguments = [.. config.Args],
            WorkingDirectory = config.Cwd.Length == 0 ? null : config.Cwd,
            EnvironmentVariables = environment,
            // 已自备脱敏后的完整父环境；SDK 的默认继承会把凭据形状变量原样带进子进程。
            InheritEnvironmentVariables = false,
        };
    }

    /// <summary>把一条已校验的 Streamable HTTP 配置映射成官方 SDK 的传输选项。</summary>
    /// <param name="config">HTTP 客户端配置。</param>
    /// <returns>交给 <see cref="HttpClientTransport"/> 的选项。</returns>
    public static HttpClientTransportOptions CreateHttpOptions(AcpMcpHttpConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);

        if (!Uri.TryCreate(config.Url, UriKind.Absolute, out var endpoint))
        {
            throw new ArgumentException($"mcp-client({config.ServerName}): invalid MCP endpoint URL");
        }

        var headers = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, value) in config.Headers)
        {
            headers[name] = value;
        }

        return new HttpClientTransportOptions
        {
            Name = $"mcp-client({config.ServerName})",
            Endpoint = endpoint,
            TransportMode = HttpTransportMode.StreamableHttp,
            AdditionalHeaders = headers,
        };
    }

    /// <summary>按配置的传输类型造一个官方 SDK 客户端传输。</summary>
    /// <param name="config">已校验的 stdio／HTTP 配置。</param>
    /// <returns>可交给 <see cref="McpClient.CreateAsync"/> 的传输。</returns>
    public static IClientTransport CreateTransport(AcpMcpClientConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);

        return config switch
        {
            AcpMcpStdioConfig stdio => new StdioClientTransport(CreateStdioOptions(stdio)),
            AcpMcpHttpConfig http => new HttpClientTransport(CreateHttpOptions(http)),
            _ => throw new ArgumentException(
                $"mcp-client({config.ServerName}): unsupported MCP transport {config.Transport}",
                nameof(config)),
        };
    }

    /// <summary>
    /// 用官方 SDK 连接一个 MCP 服务端并完成初始化（上游 <c>startConnection</c> 的初始连接）。
    /// </summary>
    /// <param name="config">已校验的客户端配置。</param>
    /// <param name="transportFactory">测试／宿主接缝：替代真实传输工厂；缺席走
    /// <see cref="CreateTransport"/>。</param>
    /// <param name="cancellationToken">本次连接的取消。</param>
    /// <param name="onToolsListChanged">
    /// 收到 <c>notifications/tools/list_changed</c> 时的回调（§1085 监督器按世代过滤后入队重同步）。
    /// </param>
    /// <returns>已连接、可列工具与释放的连接句柄。</returns>
    public static async Task<AcpMcpConnection> ConnectAsync(
        AcpMcpClientConfig config,
        Func<AcpMcpClientConfig, IClientTransport>? transportFactory = null,
        CancellationToken cancellationToken = default,
        Action? onToolsListChanged = null)
    {
        ArgumentNullException.ThrowIfNull(config);

        _ = ResolveReconnectPolicy(config.Reconnect, $"mcp-client({config.ServerName}): reconnect");
        var transport = (transportFactory ?? CreateTransport)(config);
        var handlers = onToolsListChanged is null
            ? null
            : new McpClientHandlers
            {
                NotificationHandlers =
                [
                    new KeyValuePair<string, Func<JsonRpcNotification, CancellationToken, ValueTask>>(
                        NotificationMethods.ToolListChangedNotification,
                        (_, _) =>
                        {
                            onToolsListChanged();
                            return default;
                        }),
                ],
            };
        var client = await McpClient.CreateAsync(
            transport,
            new McpClientOptions
            {
                ClientInfo = new Implementation { Name = "dsh-mcp-client", Version = "0.0.1" },
                Capabilities = new ClientCapabilities(),
                Handlers = handlers ?? new McpClientHandlers(),
            },
            loggerFactory: null,
            cancellationToken).ConfigureAwait(false);
        try
        {
            var instructions = FormatInstructions(
                config.ServerName, client.ServerInstructions, config.MaxInstructionBytes);
            return new AcpMcpConnection(config, client, instructions);
        }
        catch (Exception)
        {
            await client.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private static string FormatInstructions(string serverName, string? serverText, int maxInstructionBytes)
    {
        var trimmed = (serverText ?? string.Empty).TrimEnd();
        var instructions = trimmed.Length > 0
            ? $"### MCP server: {serverName}\n\n{trimmed}"
            : string.Empty;
        if (Encoding.UTF8.GetByteCount(instructions) > maxInstructionBytes)
        {
            throw new InvalidOperationException(
                $"mcp-client({serverName}): server instructions exceed maxInstructionBytes ({maxInstructionBytes})");
        }

        return instructions;
    }

    private static string NormalizePublicName(string value)
    {
        var buffer = new char[value.Length];
        for (var index = 0; index < value.Length; index++)
        {
            var character = value[index];
            buffer[index] = character is >= 'A' and <= 'Z'
                or >= 'a' and <= 'z'
                or >= '0' and <= '9'
                or '_'
                or '-'
                ? character
                : '_';
        }

        return new string(buffer);
    }
}

/// <summary>
/// 一条已连接的 MCP 客户端会话：持有 SDK 客户端与归属指令，释放即关闭传输。
/// </summary>
public sealed class AcpMcpConnection : IAsyncDisposable
{
    private readonly AcpMcpClientConfig _config;
    private int _disposed;

    internal AcpMcpConnection(AcpMcpClientConfig config, McpClient client, string instructions)
    {
        _config = config;
        Client = client;
        Instructions = instructions;
    }

    /// <summary>稳定服务命名空间。</summary>
    public string ServerName => _config.ServerName;

    /// <summary>
    /// 归属到本服务端的指令文本：服务端给了非空指令时是
    /// <c>### MCP server: &lt;serverName&gt;\n\n&lt;trimEnd 后的指令&gt;</c>，否则为空串。
    /// </summary>
    public string Instructions { get; }

    /// <summary>底层官方 SDK 客户端（工具调用／资源读取复用同一个已连接实例）。</summary>
    public McpClient Client { get; }

    /// <summary>
    /// 列出服务端工具并映射出稳定公开名；服务端没有声明 <c>tools</c> 能力时返回空表
    /// （上游 <c>syncTools</c>：能力缺席时不发 <c>tools/list</c>）。
    /// </summary>
    /// <param name="cancellationToken">本次列工具的取消。</param>
    /// <returns>已发现工具的有序列表。</returns>
    public async Task<IReadOnlyList<AcpMcpTool>> ListToolsAsync(
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        if (Client.ServerCapabilities?.Tools is null)
        {
            return [];
        }

        var tools = await Client.ListToolsAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        var result = new List<AcpMcpTool>(tools.Count);
        foreach (var tool in tools)
        {
            var protocol = tool.ProtocolTool;
            result.Add(new AcpMcpTool(
                protocol.Name,
                AcpMcpClient.PublicToolName(_config.ServerName, protocol.Name),
                protocol.Description ?? string.Empty,
                protocol.InputSchema.Clone(),
                protocol.OutputSchema?.Clone()));
        }

        return result;
    }

    /// <summary>关闭连接；重复释放幂等。</summary>
    /// <returns>释放完成。</returns>
    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return ValueTask.CompletedTask;
        }

        return Client.DisposeAsync();
    }
}
