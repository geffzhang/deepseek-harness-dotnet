namespace Dsh.Acp;

using System.Text;
using System.Text.Json;

/// <summary>
/// 会话列表的分页游标与排序键（上游 <c>packages/acp/acp/src/index.ts</c> 的
/// <c>SessionListCursor</c> 及其编解码辅助函数）。
/// </summary>
/// <param name="CreatedAt">会话创建时刻（毫秒时间戳）。</param>
/// <param name="SessionId">会话 id 字符串。</param>
public sealed record AcpSessionListCursor(long CreatedAt, string SessionId);

/// <summary>
/// 一条可列出的会话摘要（上游 <c>session/list</c> 返回项）。
/// </summary>
/// <param name="SessionId">会话 id。</param>
/// <param name="Cwd">会话工作目录。</param>
/// <param name="CreatedAt">创建时刻，供排序与游标使用。</param>
public sealed record AcpListedSession(string SessionId, string Cwd, long CreatedAt);

/// <summary>
/// <c>session/list</c> 的分页面：不透明游标的编解码、条目排序与过滤
/// （上游 <c>index.ts</c> 尾部的纯函数段）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 本片边界（按纯函数面切格，不按类切格）：</b> 上游 <c>index.ts</c> 共
/// 540 行，主体是完整的 JSON-RPC 桥（<c>apply()</c>、cordis 事件接线、stdio
/// 传输），依赖 <c>cordis</c>／<c>agent</c>／<c>session-persistence</c> 四个包
/// 叠加；<c>session.ts</c>（566 行）的 <c>AcpSession</c> 类同样如此。本片只落
/// 两个文件尾部那组**零依赖纯函数**：游标编解码、排序键比较、workspace 校验。
/// 桥本体与 <c>AcpSession</c> 类<b>不提供方法、不假装成功</b>，余账如实写进
/// <c>N008</c>。
/// </para>
/// <para>
/// <b>⚠️ 不落的上游判据：</b> 上游 <c>bridge.spec.ts:373</c> 那条「过滤不可恢复的
/// 持久化头与规范化缺失的工作目录」依赖桥本体的会话注册表（<c>sessions.has</c>／
/// <c>activating.has</c>／<c>ctx.sessions.get</c>）与持久化头（<c>origin ===
/// 'subagent'</c>／<c>parentSession</c>／<c>cwd</c> 缺席或非绝对）与
/// <c>sameDirectory</c>，**不是纯函数面** ⇒ 本片不落、留白不假装成功。
/// 同理上游可选 <c>signal</c> 与 <c>sameDirectory</c> 仍留后。
/// </para>
/// <para>
/// <b>⚠️ 形状差按 §198 改钉等价后果、不新增号：</b> 上游游标是
/// <c>base64url(JSON.stringify([createdAt, sessionId]))</c>，解码时要求
/// <b>规范形态</b>（重新编码后必须逐字相同）。本仓用
/// <see cref="Convert"/>／<see cref="ConvertFromBase64String"/> 的 URL-safe
/// 字母表实现同一语义；<c>createdAt</c> 从 JS 的 <c>number</c>（安全整数）
/// 落到 <see cref="long"/>，本片只钉「非负整数且可安全往返」这一可观察面。
/// 上游的 <c>Buffer.compare</c>（UTF-8 字节序）在本仓落到
/// <see cref="StringComparer.Ordinal"/>——两者对 ASCII 一致，对非 ASCII
/// 则 UTF-8 字节序与 UTF-16 码元序在 BMP 内一致、在增补平面不同，本片按
/// 上游字面量只钉 ASCII 会话 id 的可观察行为。
/// </para>
/// <para>
/// <b>⚠️ 判重：</b> 全仓 <c>src/</c>／<c>test/</c> 里
/// <c>SessionListCursor</c>／<c>nextCursor</c>／<c>base64url</c>／
/// <c>additionalDirectories</c> 零引用；<c>Dsh.Cordis</c> 与
/// <c>Dsh.Session.Persistence</c> 里的 <c>cursor</c> 是别的东西（事件序号
/// 游标），不是同一观察点；§432–§439 的 ACP 面分别是 update 投影／content
/// 准入／图片持久化／model 配置投影，均非同一观察点。
/// </para>
/// </remarks>
public static class AcpSessionList
{
    /// <summary>默认的每页条数（上游 <c>DEFAULT_SESSION_LIST_PAGE_SIZE</c>）。</summary>
    public const int DefaultPageSize = 100;

    /// <summary>
    /// JS 安全整数的上界（上游 <c>Number.isSafeInteger</c>；2^53−1）。
    /// </summary>
    public const long MaxSafeInteger = 9007199254740991;

    /// <summary>列表项的最小排序键：<c>createdAt</c> 与会话 id。</summary>
    private static readonly JsonWriterOptions WriterOptions = new() { SkipValidation = false };

    /// <summary>严格 UTF-8 解码器：非法字节序列要报错，而不是替换成 U+FFFD。</summary>
    private static readonly UTF8Encoding StrictUtf8 = new(
        encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>
    /// 解析并校验部署方给的每页条数（上游 <c>resolveSessionListPageSize</c>）。
    /// </summary>
    /// <param name="value">配置值；<see langword="null"/> 表示用默认值。</param>
    /// <returns>一个正的安全整数。</returns>
    /// <exception cref="ArgumentOutOfRangeException">值不是正的安全整数。</exception>
    /// <remarks>
    /// 上游由 cordis 的 <c>Schema.natural().min(1)</c> 保证，额外那段检查是
    /// 给直接调用 <c>apply()</c> 的部署方兜底；本片保留同款兜底语义。
    /// </remarks>
    public static int ResolvePageSize(int? value)
    {
        var resolved = value ?? DefaultPageSize;
        if (resolved < 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(value), resolved, "acp: sessionListPageSize must be a positive safe integer");
        }

        return resolved;
    }

    /// <summary>
    /// 解码一个不透明的续页游标（上游 <c>decodeSessionListCursor</c>）。
    /// </summary>
    /// <param name="value">客户端传来的游标；<see langword="null"/> 表示第一页。</param>
    /// <returns>排序键；<see langword="null"/> 表示没有游标。</returns>
    /// <exception cref="FormatException">游标不是合法的规范编码。</exception>
    /// <remarks>
    /// 上游要求：字母表受限、解出来必须是长度恰为 2 的数组、首项是非负安全
    /// 整数、次项是非空字符串，而且**重新编码后必须逐字相同**（规范形态）。
    /// 任何一项不满足都抛同一条消息——客户端据此只能知道"游标无效"。
    /// </remarks>
    public static AcpSessionListCursor? DecodeCursor(string? value)
    {
        if (value is null)
        {
            return null;
        }

        if (!IsCursorAlphabet(value))
        {
            throw new FormatException("session/list cursor is invalid");
        }

        string decoded;
        try
        {
            var bytes = Convert.FromBase64String(PadBase64(value));
            decoded = StrictUtf8.GetString(bytes);
        }
        catch (FormatException)
        {
            throw new FormatException("session/list cursor is invalid");
        }
        catch (DecoderFallbackException)
        {
            throw new FormatException("session/list cursor is invalid");
        }

        JsonElement root;
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(decoded);
            root = document.RootElement.Clone();
        }
        catch (JsonException)
        {
            throw new FormatException("session/list cursor is invalid");
        }

        using (document)
        {
            if (root.ValueKind != JsonValueKind.Array || root.GetArrayLength() != 2)
            {
                throw new FormatException("session/list cursor is invalid");
            }

            var createdAt = root[0];
            var sessionId = root[1];
            if (createdAt.ValueKind != JsonValueKind.Number
                || !createdAt.TryGetInt64(out var createdAtValue)
                || createdAtValue < 0
                || createdAtValue > MaxSafeInteger
                || sessionId.ValueKind != JsonValueKind.String
                || sessionId.GetString() is not { Length: > 0 } sessionIdText)
            {
                throw new FormatException("session/list cursor is invalid");
            }

            var canonical = EncodeCursor(new AcpSessionListCursor(createdAtValue, sessionIdText));
            if (!string.Equals(canonical, value, StringComparison.Ordinal))
            {
                throw new FormatException("session/list cursor is invalid");
            }

            return new AcpSessionListCursor(createdAtValue, sessionIdText);
        }
    }

    /// <summary>
    /// 把一个排序键编码成不透明的续页游标（上游 <c>encodeSessionListCursor</c>）。
    /// </summary>
    /// <param name="cursor">排序键。</param>
    /// <returns>URL-safe base64 编码的 <c>[createdAt, sessionId]</c>。</returns>
    public static string EncodeCursor(AcpSessionListCursor cursor)
    {
        ArgumentNullException.ThrowIfNull(cursor);
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, WriterOptions))
        {
            writer.WriteStartArray();
            writer.WriteNumberValue(cursor.CreatedAt);
            writer.WriteStringValue(cursor.SessionId);
            writer.WriteEndArray();
        }

        return Convert.ToBase64String(buffer.ToArray())
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }

    /// <summary>
    /// 条目是否排在游标之后（上游 <c>isAfterSessionListCursor</c>，新到旧顺序）。
    /// </summary>
    /// <param name="entry">被检查的条目。</param>
    /// <param name="cursor">上一页最后一条的排序键。</param>
    /// <returns>为真表示该条目属于下一页。</returns>
    public static bool IsAfterCursor(AcpListedSession entry, AcpSessionListCursor cursor)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(cursor);
        return entry.CreatedAt < cursor.CreatedAt
            || (entry.CreatedAt == cursor.CreatedAt
                && CompareSessionIds(entry.SessionId, cursor.SessionId) > 0);
    }

    /// <summary>
    /// 按会话列表顺序排序：创建时刻新到旧，同刻按会话 id 字节序
    /// （上游 <c>entries.sort(...)</c> ＋ <c>compareSessionIds</c>）。
    /// </summary>
    /// <param name="entries">待排序条目。</param>
    /// <returns>排序后的新列表。</returns>
    public static IReadOnlyList<AcpListedSession> Sort(IEnumerable<AcpListedSession> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var ordered = new List<AcpListedSession>(entries);
        ordered.Sort(static (left, right) =>
        {
            var byTime = right.CreatedAt.CompareTo(left.CreatedAt);
            return byTime != 0 ? byTime : CompareSessionIds(left.SessionId, right.SessionId);
        });
        return ordered;
    }

    /// <summary>
    /// 切出一页并给出下一页游标（上游 <c>listSessions</c> 的分页段）。
    /// </summary>
    /// <param name="entries">已排序的条目。</param>
    /// <param name="cursor">客户端带来的续页游标；<see langword="null"/> 表示第一页。</param>
    /// <param name="pageSize">每页条数。</param>
    /// <returns>本页条目与下一页游标（没有下一页时为 <see langword="null"/>）。</returns>
    public static (IReadOnlyList<AcpListedSession> Page, string? NextCursor) Paginate(
        IReadOnlyList<AcpListedSession> entries,
        AcpSessionListCursor? cursor,
        int pageSize)
    {
        ArgumentNullException.ThrowIfNull(entries);
        if (pageSize < 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(pageSize), pageSize, "acp: sessionListPageSize must be a positive safe integer");
        }

        var remaining = cursor is null
            ? entries
            : entries.Where(entry => IsAfterCursor(entry, cursor)).ToArray();
        var page = remaining.Take(pageSize).ToArray();
        var next = remaining.Count > page.Length ? page[^1] : null;
        return (
            page,
            next is null ? null : EncodeCursor(new AcpSessionListCursor(next.CreatedAt, next.SessionId)));
    }

    /// <summary>
    /// 拒绝自动化契约之外的 workspace 特性（上游 <c>validateWorkspaceParams</c>）。
    /// </summary>
    /// <param name="cwd">主工作目录。</param>
    /// <param name="additionalDirectories">额外目录；上游不支持非空列表。</param>
    /// <exception cref="ArgumentException">cwd 不是绝对路径，或额外目录非空。</exception>
    /// <remarks>
    /// 上游额外目录为空列表或缺席都放行——空列表表示"没有额外目录"，与
    /// "声明了额外目录但内容为空"语义相同。
    /// </remarks>
    public static void ValidateWorkspace(string cwd, IReadOnlyList<string>? additionalDirectories)
    {
        ArgumentNullException.ThrowIfNull(cwd);
        if (!Path.IsPathRooted(cwd))
        {
            throw new ArgumentException($"cwd must be an absolute path: {cwd}", nameof(cwd));
        }

        if (additionalDirectories is { Count: > 0 })
        {
            throw new ArgumentException("additionalDirectories is not supported", nameof(additionalDirectories));
        }
    }

    /// <summary>
    /// 比较两个不透明会话 id 的稳定字节序（上游 <c>compareSessionIds</c>）。
    /// </summary>
    /// <param name="left">左边。</param>
    /// <param name="right">右边。</param>
    /// <returns>小于、等于或大于零。</returns>
    /// <remarks>
    /// 上游比的是 UTF-8 字节；对 ASCII 会话 id 与 <see cref="StringComparer.Ordinal"/>
    /// 完全一致。上游刻意不依赖进程 locale，本仓因此也不引入任何区域性比较。
    /// </remarks>
    public static int CompareSessionIds(string left, string right)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);
        return string.CompareOrdinal(left, right);
    }

    private static bool IsCursorAlphabet(string value)
    {
        foreach (var character in value)
        {
            var ok = character is >= 'A' and <= 'Z'
                or >= 'a' and <= 'z'
                or >= '0' and <= '9'
                or '-' or '_';
            if (!ok)
            {
                return false;
            }
        }

        return true;
    }

    private static string PadBase64(string value)
    {
        var remainder = value.Length % 4;
        return remainder == 0 ? value : value + new string('=', 4 - remainder);
    }
}
