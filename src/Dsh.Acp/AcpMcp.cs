namespace Dsh.Acp;

using System.Globalization;
using System.Security.Cryptography;
using System.Text;

/// <summary>ACP MCP 声明校验失败（上游 <c>mcp.ts::AcpMcpConfigError</c>）。</summary>
/// <remarks>调用方可纠正的声明错误；消息是协议面可读文本，不带内联二进制或本地路径。</remarks>
public sealed class AcpMcpConfigException : Exception
{
    /// <summary>构造一条带稳定错误文本的声明校验失败。</summary>
    /// <param name="message">协议面可读的原因。</param>
    public AcpMcpConfigException(string message)
        : base(message)
    {
    }
}

/// <summary>ACP 声明里的一个有序 name/value 条目（<c>env</c> 或 <c>headers</c>）。</summary>
/// <param name="Name">条目名。</param>
/// <param name="Value">条目值。</param>
public sealed record AcpMcpEntry(string Name, string Value);

/// <summary>一条 ACP MCP 服务声明（上游 <c>@agentclientprotocol/sdk</c> 的 <c>McpServer</c>）。</summary>
/// <param name="Name">人类可读的服务名，会被规范化成稳定的 <c>serverName</c>。</param>
public abstract record AcpMcpServer(string Name);

/// <summary>标准 stdio 声明（上游联合里<strong>没有</strong> <c>type</c> 字段的那一支）。</summary>
/// <param name="Name">人类可读的服务名。</param>
/// <param name="Command">可执行文件的绝对路径。</param>
/// <param name="Args">wire 上尚未校验的 <c>args</c>；合法形状是字符串数组。</param>
/// <param name="Env">有序环境变量条目。</param>
public sealed record AcpMcpStdioServer(
    string Name,
    string Command,
    object? Args,
    IReadOnlyList<AcpMcpEntry> Env) : AcpMcpServer(Name);

/// <summary>标准 Streamable HTTP 声明（<c>type: 'http'</c>）。</summary>
/// <param name="Name">人类可读的服务名。</param>
/// <param name="Url">绝对 HTTP(S) URL。</param>
/// <param name="Headers">有序请求头条目。</param>
public sealed record AcpMcpHttpServer(
    string Name,
    string Url,
    IReadOnlyList<AcpMcpEntry> Headers) : AcpMcpServer(Name);

/// <summary>ACP 联合里其余传输（旧 <c>sse</c> 等），本桥一律拒绝。</summary>
/// <param name="Name">人类可读的服务名。</param>
/// <param name="Type">wire 上的 <c>type</c> 字面量。</param>
public sealed record AcpMcpUnsupportedServer(string Name, string Type) : AcpMcpServer(Name);

/// <summary>规范校验后交给 MCP 客户端插件的配置（上游 <c>dsh-mcp-client</c> 的 <c>Config</c>）。</summary>
/// <param name="ServerName">稳定工具命名空间。</param>
/// <param name="FailOnStartupError">首次连接／工具同步失败时是否让插件激活失败。</param>
public abstract record AcpMcpClientConfig(string ServerName, bool FailOnStartupError)
{
    /// <summary>单次工具调用／资源请求超时（毫秒；上游 <c>toolCallTimeoutMs</c> 默认 60_000）。</summary>
    public int ToolCallTimeoutMs { get; init; } = 60_000;

    /// <summary>归属服务端指令的 UTF-8 字节上限（上游 <c>maxInstructionBytes</c> 默认 32_768）。</summary>
    public int MaxInstructionBytes { get; init; } = 32_768;

    /// <summary>断线重连策略（上游 <c>reconnect</c>；缺席按默认策略解析）。</summary>
    public AcpMcpReconnectConfig? Reconnect { get; init; }

    /// <summary>上游 wire 里的 <c>transport</c> 字面量。</summary>
    public abstract string Transport { get; }
}

/// <summary>stdio 客户端配置。</summary>
/// <param name="ServerName">稳定工具命名空间。</param>
/// <param name="Command">绝对路径。</param>
/// <param name="Args">已校验的字符串数组。</param>
/// <param name="Env">保留原始键的环境变量字典。</param>
/// <param name="Cwd">stdio 子进程的主工作区。</param>
/// <param name="FailOnStartupError">首次连接失败是否致命。</param>
public sealed record AcpMcpStdioConfig(
    string ServerName,
    string Command,
    IReadOnlyList<string> Args,
    IReadOnlyDictionary<string, string> Env,
    string Cwd,
    bool FailOnStartupError) : AcpMcpClientConfig(ServerName, FailOnStartupError)
{
    /// <inheritdoc />
    public override string Transport => "stdio";
}

/// <summary>Streamable HTTP 客户端配置。</summary>
/// <param name="ServerName">稳定工具命名空间。</param>
/// <param name="Url">绝对 HTTP(S) URL。</param>
/// <param name="Headers">保留原始键的请求头字典。</param>
/// <param name="FailOnStartupError">首次连接失败是否致命。</param>
public sealed record AcpMcpHttpConfig(
    string ServerName,
    string Url,
    IReadOnlyDictionary<string, string> Headers,
    bool FailOnStartupError) : AcpMcpClientConfig(ServerName, FailOnStartupError)
{
    /// <inheritdoc />
    public override string Transport => "streamable-http";
}

/// <summary>
/// 把 ACP 的 <c>mcpServers</c> 声明逐条校验、规范化，再挂载成 Agent 作用域内的客户端插件
/// （上游 <c>packages/acp/acp/src/mcp.ts::mountAcpMcpServers</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>只做声明面，不打开任何传输。</b> 上游 <c>mcp.spec.ts</c> 的夹具用 <c>vi.fn</c>
/// 捕获 <c>ctx.plugin(_, config)</c>，判的是「声明 → 配置」这一格；官方 C# MCP SDK
/// （<c>ModelContextProtocol</c> 2.4.0）是协议传输层，不是上游 <c>dsh-mcp-client</c>
/// cordis 插件的等价物 ⇒ 本片不引包、不造连接。
/// </para>
/// <para>
/// ⚠️ <b>形状差与本仓等价物：</b> 上游 <c>McpClient.Config</c> 是 zod schema（会填
/// <c>toolCallTimeoutMs</c>／<c>reconnect</c> 等默认值），本仓收成两态封闭记录 ＋
/// <see cref="ValidateClientConfig{T}"/> 的最小 schema 门；判据只钉上游判据覆盖的字段，
/// 不把默认值表抄成 oracle。上游 <c>Object.create(null)</c> 是为了让
/// <c>__proto__</c> 作为普通键存活，本仓 <c>Dictionary&lt;string,string&gt;</c>
/// 天然如此 ⇒ 改钉「键与值逐字读回、数量逐位」，不新增差异号。
/// </para>
/// <para>
/// ⚠️ <b>NFKD 的等价后果：</b> 上游 <c>name.normalize('NFKD')</c> 用来消化非 ASCII 名字；
/// 本仓全局 <c>InvariantGlobalization=true</c> 下 <c>String.Normalize(FormKD)</c> 对
/// 非 ASCII 实测退化为恒等（临时探针实测）。上游判据的名字全是 ASCII，NFKD 对它们无影响
/// ⇒ 按 §198 只钉 ASCII 规范化后果，不把这一未被判的分支冒充等价。
/// </para>
/// </remarks>
public static class AcpMcp
{
    /// <summary>把一组声明校验后逐个交给插件挂载点。</summary>
    /// <param name="plugin">捕获／挂载一个已校验配置的入口（上游 <c>ctx.plugin</c> 的等价物）。</param>
    /// <param name="servers">wire 顺序的 ACP 声明。</param>
    /// <param name="sessionCwd">stdio 子进程使用的规范化主工作区。</param>
    /// <returns>所有配置挂载完成的异步任务。</returns>
    /// <exception cref="AcpMcpConfigException">任一声明不合法；此时<b>一个配置都不会被挂载</b>。</exception>
    public static async ValueTask MountAcpMcpServersAsync(
        Func<AcpMcpClientConfig, ValueTask> plugin,
        IReadOnlyList<AcpMcpServer> servers,
        string sessionCwd)
    {
        ArgumentNullException.ThrowIfNull(plugin);
        ArgumentNullException.ThrowIfNull(servers);
        ArgumentNullException.ThrowIfNull(sessionCwd);

        // ⚠️ 上游先 resolveMcpConfigs(全部声明) 再逐个 await plugin：
        // 第二条声明畸形时，第一条也绝不能先被挂载。
        var configs = ResolveMcpConfigs(servers, sessionCwd);
        foreach (var config in configs)
        {
            await plugin(config).ConfigureAwait(false);
        }
    }

    private static List<AcpMcpClientConfig> ResolveMcpConfigs(
        IReadOnlyList<AcpMcpServer> servers,
        string sessionCwd)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        var configs = new List<AcpMcpClientConfig>(servers.Count);
        for (var index = 0; index < servers.Count; index++)
        {
            var server = servers[index];
            var serverName = NormalizeServerName(server.Name);
            if (!names.Add(serverName))
            {
                throw new AcpMcpConfigException(
                    $"mcpServers contains duplicate normalized name: {serverName}");
            }

            switch (server)
            {
                case AcpMcpStdioServer stdio:
                    if (!IsAbsoluteCommand(stdio.Command))
                    {
                        throw new AcpMcpConfigException(
                            $"mcpServers[{index}].command must be an absolute path");
                    }

                    var env = EntriesToRecord(
                        stdio.Env, $"mcpServers[{index}].env", header: false);
                    configs.Add(ValidateClientConfig(
                        index, () => CreateStdioConfig(stdio, serverName, env, sessionCwd)));
                    break;

                case AcpMcpHttpServer http:
                    AssertHttpUrl(http.Url, $"mcpServers[{index}].url");
                    var headers = EntriesToRecord(
                        http.Headers, $"mcpServers[{index}].headers", header: true);
                    configs.Add(ValidateClientConfig(
                        index, () => CreateHttpConfig(http, serverName, headers)));
                    break;

                case AcpMcpUnsupportedServer unsupported:
                    throw new AcpMcpConfigException(
                        $"mcpServers[{index}] transport {unsupported.Type} is not supported");

                default:
                    throw new AcpMcpConfigException(
                        $"mcpServers[{index}] transport is not supported");
            }
        }

        return configs;
    }

    private static Dictionary<string, string> EntriesToRecord(
        IReadOnlyList<AcpMcpEntry> entries,
        string field,
        bool header)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        // ⚠️ 上游 `const names = new Set<string>()` 是严格相等；「header 大小写不敏感」
        // 这一条规则只由下面的 identity 小写化实现，不在这里再设第二道比较器门。
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            if (header)
            {
                if (!IsValidHeaderName(entry.Name) || !IsValidHeaderValue(entry.Value))
                {
                    throw new AcpMcpConfigException($"{field} contains an invalid header entry");
                }
            }
            else if (
                entry.Name.Length == 0
                || entry.Name.Contains('=')
                || entry.Name.Contains('\0')
                || entry.Value.Contains('\0'))
            {
                throw new AcpMcpConfigException($"{field} contains an invalid environment entry");
            }

            var identity = header ? entry.Name.ToLowerInvariant() : entry.Name;
            if (!names.Add(identity))
            {
                throw new AcpMcpConfigException($"{field} contains duplicate name: {entry.Name}");
            }

            result[entry.Name] = entry.Value;
        }

        return result;
    }

    private static AcpMcpStdioConfig CreateStdioConfig(
        AcpMcpStdioServer server,
        string serverName,
        IReadOnlyDictionary<string, string> env,
        string sessionCwd)
    {
        if (!IsValidServerName(serverName))
        {
            throw new ArgumentException("serverName must match /^[A-Za-z0-9_-]{1,32}$/");
        }

        if (server.Args is not IEnumerable<string> args)
        {
            throw new ArgumentException("args must be an array of strings");
        }

        var argsList = args as IReadOnlyList<string> ?? args.ToArray();
        return new AcpMcpStdioConfig(
            serverName, server.Command, argsList, env, sessionCwd, FailOnStartupError: true);
    }

    private static AcpMcpHttpConfig CreateHttpConfig(
        AcpMcpHttpServer server,
        string serverName,
        IReadOnlyDictionary<string, string> headers)
    {
        if (!IsValidServerName(serverName))
        {
            throw new ArgumentException("serverName must match /^[A-Za-z0-9_-]{1,32}$/");
        }

        if (server.Url.Length == 0)
        {
            throw new ArgumentException("url is required");
        }

        return new AcpMcpHttpConfig(
            serverName, server.Url, headers, FailOnStartupError: true);
    }

    private static T ValidateClientConfig<T>(int index, Func<T> parse)
    {
        try
        {
            return parse();
        }
        catch (Exception error)
        {
            throw new AcpMcpConfigException(
                $"mcpServers[{index}] is invalid: {error.Message}");
        }
    }

    private static string NormalizeServerName(string name)
    {
        if (name.Trim().Length == 0 || HasControlCharacter(name))
        {
            throw new AcpMcpConfigException("mcpServers contains an invalid server name");
        }

        if (IsValidServerName(name))
        {
            return name;
        }

        var digest = Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(name)))[..8].ToLowerInvariant();
        var result = $"{Slug(name.Normalize(NormalizationForm.FormKD))}_{digest}";
        return result.Length > 32 ? result[..32] : result;
    }

    private static string Slug(string value)
    {
        var builder = new StringBuilder(value.Length);
        var pending = false;
        foreach (var character in value)
        {
            if (IsValidNameChar(character))
            {
                if (pending && builder.Length > 0)
                {
                    builder.Append('_');
                }

                builder.Append(character);
                pending = false;
            }
            else
            {
                pending = true;
            }
        }

        var slug = builder.ToString().Trim('_');
        if (slug.Length > 20)
        {
            slug = slug[..20];
        }

        return slug.Length == 0 ? "server" : slug;
    }

    private static bool HasControlCharacter(string name)
    {
        foreach (var character in name)
        {
            if (character <= '\u001f' || character == '\u007f')
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsValidServerName(string name)
    {
        if (name.Length is < 1 or > 32)
        {
            return false;
        }

        foreach (var character in name)
        {
            if (!IsValidNameChar(character))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsValidNameChar(char character) =>
        character is >= 'A' and <= 'Z'
            or >= 'a' and <= 'z'
            or >= '0' and <= '9'
            or '_'
            or '-';

    private static bool IsValidHeaderName(string name)
    {
        if (name.Length == 0)
        {
            return false;
        }

        foreach (var character in name)
        {
            var allowed = character is >= 'A' and <= 'Z'
                or >= 'a' and <= 'z'
                or >= '0' and <= '9'
                or '!' or '#' or '$' or '%' or '&' or '\'' or '*' or '+'
                or '-' or '.' or '^' or '_' or '`' or '|' or '~';
            if (!allowed)
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsValidHeaderValue(string value)
    {
        foreach (var character in value)
        {
            if (character != '\t' && (character < ' ' || character > '\u00ff'))
            {
                return false;
            }
        }

        return true;
    }

    private static void AssertHttpUrl(string value, string field)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var url)
            || (url.Scheme != Uri.UriSchemeHttp && url.Scheme != Uri.UriSchemeHttps))
        {
            throw new AcpMcpConfigException($"{field} must be an absolute HTTP(S) URL");
        }
    }

    private static bool IsAbsoluteCommand(string command) =>
        Path.IsPathFullyQualified(command) || command.StartsWith('/');
}
