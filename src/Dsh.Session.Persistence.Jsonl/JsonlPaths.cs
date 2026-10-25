namespace Dsh.Session.Persistence.Jsonl;

using Dsh.Session.Format;

/// <summary>磁盘布局：路径段编码、项目目录键与会话目录（上游 <c>format.ts</c> 的路径半边）。</summary>
/// <remarks>
/// <para>
/// <b>这一层存在的唯一理由：<c>SessionId</c> 是未校验的品牌字符串。</b> 上游把它写成
/// <c>Branded&lt;'SessionId'&gt;</c>——运行时就是一个 <see cref="string"/>，什么都能塞。
/// 所以"用之前必须先编码"不是防御性编程，而是**类型系统留下的洞**：不编码就会允许
/// <c>../</c>、绝对路径、NUL 与分隔符，症状是"一份会话写到别人的目录里"。
/// </para>
/// <para>
/// <b>为什么不用 <see cref="Path.GetFileName(string)"/> 之类的净化。</b> 那种做法是"丢掉危险的部分"，
/// 有损且**不单射**——<c>a/b</c> 与 <c>a:b</c> 会落到同一个名字，两个会话互相覆盖。
/// 上游用的是**可逆编码**：安全码位原样、其余一律 <c>~XXXX</c>。
/// </para>
/// </remarks>
public static class JsonlPaths
{
    /// <summary>把任意字符串编成一个安全的单层路径段（对全部 UTF-16 码元单射）。</summary>
    /// <param name="raw">待编码字符串；不能为空。</param>
    /// <returns>可解码回 <paramref name="raw"/> 的单层路径段。</returns>
    /// <exception cref="ArgumentException">输入为空。</exception>
    /// <remarks>
    /// <para>
    /// <b>按码元（<see cref="char"/>）而不是按码位（rune）迭代。</b> 这是上游刻意的选择：
    /// 孤立代理项在 JSON 里是合法的（<c>"\ud800"</c>），按码位迭代会把它变成一个
    /// U+FFFD 或者抛异常，于是"这个会话 id 在本仓存不下来"，而上游能存。
    /// 按码元编码时 <c>U+D800</c> 编成 <c>~D800</c>，四位十六进制正好装下。
    /// </para>
    /// <para>
    /// <b><c>~</c> 自己必须转义。</b> 它是转义前缀；放它原样通过就不是单射了
    /// （<c>"~002E"</c> 与 <c>"."</c> 会撞）。这也是"安全字符集"里没有 <c>~</c> 的原因。
    /// </para>
    /// <para>
    /// <b><c>.</c> 与 <c>..</c> 单独特判。</b> 它们每个字符都"安全"，
    /// 但整个段是**目录遍历**。<c>~002E</c> 与 <c>~002E~002E</c> 与逐个字符编码的结果一致，
    /// 所以特判不破坏单射，只是把这两种输赢关系说清楚。
    /// </para>
    /// </remarks>
    public static string EncodeSegment(string raw)
    {
        ArgumentNullException.ThrowIfNull(raw);
        if (raw.Length == 0)
        {
            throw new ArgumentException("cannot encode an empty path segment", nameof(raw));
        }

        if (raw == ".")
        {
            return "~002E";
        }

        if (raw == "..")
        {
            return "~002E~002E";
        }

        var output = new System.Text.StringBuilder(raw.Length);
        foreach (var code in raw)
        {
            if (code != '~' && IsSafe(code))
            {
                output.Append(code);
            }
            else
            {
                AppendEscape(output, code);
            }
        }

        return output.ToString();
    }

    /// <summary>为项目路径构造人类可读的目录键（上游 <c>projectKey</c>）。</summary>
    /// <param name="cwd">会话的项目目录。</param>
    /// <returns>单层文件系统安全目录名。</returns>
    /// <exception cref="ArgumentException">输入为空。</exception>
    /// <remarks>
    /// <para>
    /// <b>这一层是**有损**的，而且刻意如此。</b> 与 <see cref="EncodeSegment"/> 相反：
    /// 分隔符与冒号一律变成 <c>-</c>，并且**连续的分隔符只留一个</b>——因为这里的读者是人
    /// （在文件管理器里找"那个项目"），<c>--C--Users--me--</c> 比 <c>--C-Users-me--</c> 难认。
    /// 代价是两个不同的项目可能落到同一个键上；那时的后果是**会话混在同一个目录里**，
    /// 但每份日志自己带着 <c>cwd</c>，所以恢复时不会认错会话。
    /// </para>
    /// <para>
    /// <b>截断在 251 而不是 255。</b> 两侧各加两个 <c>-</c>，合计 255——正是多数文件系统的
    /// 单层上限。截断同样是有损的，同上：撞键的代价是共目录，不是认错会话。
    /// </para>
    /// <para>
    /// <b>前导 <c>-</c> 全剥，剥空则用 <c>root</c>。</b> Unix 的绝对路径以 <c>/</c> 开头，
    /// 编码后会变成前导 <c>-</c>，而前导 <c>-</c> 在命令行里是选项前缀。剥空的情形是
    /// <c>"/"</c> 这种根路径——它必须有个名字，且不能是空串（空目录名在部分平台上非法）。
    /// </para>
    /// </remarks>
    public static string ProjectKey(string cwd)
    {
        ArgumentNullException.ThrowIfNull(cwd);
        if (cwd.Length == 0)
        {
            throw new ArgumentException("cannot encode an empty project path", nameof(cwd));
        }

        var readable = new System.Text.StringBuilder(cwd.Length);
        var separatorRun = false;
        foreach (var code in cwd)
        {
            if (code is '/' or '\\' or ':')
            {
                if (!separatorRun)
                {
                    readable.Append('-');
                }

                separatorRun = true;
            }
            else if (code != '~' && IsSafe(code))
            {
                readable.Append(code);
                separatorRun = false;
            }
            else
            {
                AppendEscape(readable, code);
                separatorRun = false;
            }
        }

        var text = readable.ToString();
        var start = 0;
        while (start < text.Length && text[start] == '-')
        {
            start++;
        }

        var slug = text[start..];
        if (slug.Length == 0)
        {
            slug = "root";
        }

        const int MaximumSlug = 251;
        return "--" + (slug.Length > MaximumSlug ? slug[..MaximumSlug] : slug) + "--";
    }

    /// <summary>一个项目的人类可读目录；<c>cwd</c> 缺席时用 <c>_no-cwd</c>。</summary>
    /// <param name="root">后端的会话根目录。</param>
    /// <param name="cwd">会话的项目目录。</param>
    /// <returns>根目录下的项目目录。</returns>
    public static string ProjectDir(string root, string? cwd) =>
        Path.Combine(root, cwd is null ? "_no-cwd" : ProjectKey(cwd));

    /// <summary>一个会话独占的目录。</summary>
    /// <param name="root">后端的会话根目录。</param>
    /// <param name="cwd">会话的项目目录。</param>
    /// <param name="id">会话 id，落盘前经 <see cref="EncodeSegment"/> 编码。</param>
    /// <returns>项目目录下的会话目录。</returns>
    public static string SessionDir(string root, string? cwd, string id) =>
        Path.Combine(ProjectDir(root, cwd), EncodeSegment(id));

    /// <summary>某一代的落盘路径。</summary>
    /// <param name="root">后端的会话根目录。</param>
    /// <param name="cwd">会话的项目目录。</param>
    /// <param name="id">会话 id。</param>
    /// <param name="version">物理世代版本。</param>
    /// <param name="compression">编码。</param>
    /// <returns>那一代的日志路径。</returns>
    public static string GenerationLogPath(
        string root,
        string? cwd,
        string id,
        long version,
        JsonlCompression compression) =>
        Path.Combine(SessionDir(root, cwd, id), JsonlNaming.GenerationLogFilename(version, compression));

    /// <summary>当前世代的追加目标路径。</summary>
    /// <param name="root">后端的会话根目录。</param>
    /// <param name="cwd">会话的项目目录。</param>
    /// <param name="id">会话 id。</param>
    /// <param name="compression">编码。</param>
    /// <returns>当前世代的日志路径。</returns>
    /// <remarks>
    /// <b>版本号取自 <see cref="Dsh.Session.SessionFormats.Version"/>，不另写一个 4。</b>
    /// 上游同时从 <c>dsh-session</c> 取 <c>SESSION_FORMAT_VERSION</c>：写入方决定新文件叫什么、
    /// 读取方决定目录里哪些文件算日志，两处必须是同一个数。本仓若在这里写死一个常量，
    /// 升到 v5 时就会出现"写得出来、读不进去"。
    /// </remarks>
    public static string LogPath(
        string root,
        string? cwd,
        string id,
        JsonlCompression compression) =>
        GenerationLogPath(root, cwd, id, Dsh.Session.SessionFormats.Version, compression);

    /// <summary>安全码位判定：ASCII 字母、数字、<c>.</c>、<c>_</c>、<c>-</c>。</summary>
    /// <param name="code">一个 UTF-16 码元。</param>
    /// <returns>是否原样保留。</returns>
    /// <remarks>
    /// 上游写的是正则 <c>/^[A-Za-z0-9._-]$/</c>，逐字符判。本仓手写判定而不是用正则：
    /// 这份判定在热路径上（每次落盘每个会话要走一遍），而且正则的字符类语义
    /// （是否 Unicode 感知）是另一个需要单独证明的东西。**注意这里不含 <c>~</c>。**
    /// </remarks>
    private static bool IsSafe(char code) =>
        code is >= 'A' and <= 'Z'
            or >= 'a' and <= 'z'
            or >= '0' and <= '9'
            or '.' or '_' or '-';

    /// <summary>写一个 <c>~XXXX</c> 转义（四位大写十六进制，不足补零）。</summary>
    /// <param name="output">目标缓冲。</param>
    /// <param name="code">一个 UTF-16 码元。</param>
    private static void AppendEscape(System.Text.StringBuilder output, char code)
    {
        output.Append('~');
        output.Append(((int)code).ToString("X4", System.Globalization.CultureInfo.InvariantCulture));
    }
}
