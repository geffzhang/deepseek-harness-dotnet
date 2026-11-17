namespace Dsh.Infra;

using System.Text;

/// <summary>
/// 浏览器安全的工作区路径与展示辅助（上游
/// <c>packages/util/workspace-path/src/index.ts</c>，124 行 7 个纯函数；判据
/// <c>workspace-path/tests/index.spec.ts</c> 10 条 <c>it</c>，其中两条是 <c>it.each</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 本片边界：</b> §454 尾主推荐量 <c>util/partial-json.ts</c>（666 行、64 条判据）。
/// 它是**字符级增量解析状态机**（二分块定位、惰性解码、变更检测缓存），
/// 规模是前几片的 4–6 倍 ⇒ 单轮做不干净，按纪律**留作独立一片**。
/// 本片落同包 <c>workspace-path</c>（236 行 11 个纯函数、27 条判据全部直呼、零依赖）。
/// </para>
/// <para>
/// <b>⚠️ 判重：</b> 全仓 <c>IsAbsoluteWorkspacePath</c>／<c>ResolveWorkspacePath</c>／
/// <c>AbbreviateHomePath</c>／<c>WorkspaceTitleOf</c>／<c>PathPartsOf</c>／
/// <c>FileAddressFor</c>／<c>RelativizeToCwd</c>／<c>FileMediaUrl</c>／
/// <c>SessionFileAddress</c>／<c>ParseFileAddress</c> 零引用。
/// </para>
/// <para>
/// <b>⚠️ 形状差按 §198 改钉等价后果、不新增号：</b> 本片主要以「逐字照抄正则与切片」
/// 的方式移植——这些函数的行为完全由字符串运算定义，没有载体差可讲。
/// 唯一需要专门处理的是 <see cref="Uri.EscapeDataString(string)"/> 与 JS
/// <c>encodeURIComponent</c> 的**保留字符集不同**（见 <c>FileAddressCodec.EncodeSegment</c>）。
/// </para>
/// </remarks>
public static class WorkspacePath
{
    /// <summary>路径是否使用 Windows 盘符或 UNC 前缀（上游 <c>isWindowsStylePath</c>）。</summary>
    /// <param name="value">要分类的路径。</param>
    /// <returns>是否为 Windows 风格。</returns>
    private static bool IsWindowsStylePath(string value) =>
        value.Length >= 3
            && char.IsAsciiLetter(value[0])
            && value[1] == ':'
            && (value[2] == '/' || value[2] == '\\')
        || value.StartsWith("\\\\", StringComparison.Ordinal);

    /// <summary>
    /// 路径是否绝对：POSIX（<c>/a/b</c>）或 Windows 盘符／UNC（上游 <c>isAbsoluteWorkspacePath</c>）。
    /// </summary>
    /// <param name="path">要分类的路径。</param>
    /// <returns>绝对路径为 <see langword="true"/>；工作区相对路径为 <see langword="false"/>。</returns>
    public static bool IsAbsoluteWorkspacePath(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        return path.StartsWith('/') || IsWindowsStylePath(path);
    }

    /// <summary>
    /// 把工作区相对路径解析成路径操作使用的主机侧拼写（上游 <c>resolveWorkspacePath</c>）。
    /// </summary>
    /// <param name="cwd">会话工作区根（已知时）。</param>
    /// <param name="path">绝对或工作区相对路径。</param>
    /// <returns>有工作区根时是绝对路径，否则原样返回。</returns>
    /// <remarks>
    /// <b>分隔符按 <c>cwd</c> 自己的风格选。</b> 上游：
    /// <c>isWindowsStylePath(cwd) &amp;&amp; cwd.includes('\\') ? '\\' : '/'</c>——
    /// 一个 <c>C:/work/</c>（正斜杠）的 cwd 走 <c>/</c>，而 <c>C:\work\</c> 走 <c>\</c>。
    /// </remarks>
    public static string ResolveWorkspacePath(string? cwd, string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        if (IsAbsoluteWorkspacePath(path))
        {
            return path;
        }

        if (cwd is null || cwd.Length == 0)
        {
            return path;
        }

        var separator = IsWindowsStylePath(cwd) && cwd.Contains('\\') ? '\\' : '/';
        var basePath = TrimTrailingSeparators(cwd);
        var relative = path.TrimStart('/', '\\');
        return $"{basePath}{separator}{relative}";
    }

    /// <summary>
    /// 为展示缩写 POSIX 家目录（上游 <c>abbreviateHomePath</c>）。
    /// </summary>
    /// <param name="path">绝对或已短的展示路径。</param>
    /// <param name="home">主机账户家目录；缺席时跳过缩写。</param>
    /// <returns><c>~</c>／<c>~/…</c>（POSIX 家目录及其后代），否则原样返回。</returns>
    /// <remarks>
    /// <b>Windows 风格一律不缩写</b>（路径或家目录任一是就跳过）——
    /// 上游 <c>~</c> 只是 POSIX 约定。根目录 <c>/</c> 也不缩写（<c>root === '/'</c> 直接返回）。
    /// </remarks>
    public static string AbbreviateHomePath(string path, string? home = null)
    {
        ArgumentNullException.ThrowIfNull(path);

        if (home is null || home.Length == 0)
        {
            return path;
        }

        if (IsWindowsStylePath(path) || IsWindowsStylePath(home))
        {
            return path;
        }

        var root = home.TrimEnd('/');
        if (root.Length == 0 || root == "/")
        {
            return path;
        }

        if (string.Equals(path.TrimEnd('/'), root, StringComparison.Ordinal))
        {
            return "~";
        }

        return path.StartsWith(root + "/", StringComparison.Ordinal)
            ? "~" + path[root.Length..]
            : path;
    }

    /// <summary>
    /// 读工作区路径最后一段非空片段用于展示（上游 <c>workspaceTitleOf</c>）。
    /// </summary>
    /// <param name="path">使用 POSIX 或 Windows 分隔符的工作区目录路径。</param>
    /// <returns>最后一段；纯分隔符路径返回空串。</returns>
    public static string WorkspaceTitleOf(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        var trimmed = TrimTrailingSeparators(path);
        var separator = Math.Max(trimmed.LastIndexOf('/'), trimmed.LastIndexOf('\\'));
        return trimmed[(separator + 1)..];
    }

    /// <summary>
    /// 把路径拆成展示用的「目录前缀」与「最后一段」（上游 <c>pathPartsOf</c>）。
    /// </summary>
    /// <param name="path">使用 POSIX 或 Windows 分隔符的文件或目录路径。</param>
    /// <returns>目录前缀（可能为空）与最后一段。</returns>
    /// <remarks>
    /// <b>两种分隔符都切、尾分隔符先去掉</b>，所以一个目录路径报出的是它自己最后那段；
    /// 没有分隔符或纯分隔符的路径整条都算名字。
    /// </remarks>
    public static (string Directory, string Name) PathPartsOf(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        var trimmed = TrimTrailingSeparators(path);
        if (trimmed.Length == 0)
        {
            return (string.Empty, path);
        }

        var cut = Math.Max(trimmed.LastIndexOf('/'), trimmed.LastIndexOf('\\')) + 1;
        return (trimmed[..cut], trimmed[cut..]);
    }

    /// <summary>
    /// 把一个路径在工作区根下相对化（**仅展示用**，上游 <c>relativizeToCwd</c>）。
    /// </summary>
    /// <param name="text">要缩短的路径。</param>
    /// <param name="cwd">会话工作区根；缺席或空则原样返回。</param>
    /// <returns>相对工作区根的路径；不在其下时原样返回。</returns>
    /// <remarks>
    /// <b>只做前缀匹配，不解析 <c>..</c> 或 <c>.</c>。</b> 上游对
    /// <c>/work-other/x</c> 与 <c>/work</c> 的关系判为「不在其下」，因为要求
    /// <c>root + "/"</c> 前缀 —— 直接 <c>startsWith(root)</c> 会把 <c>/work-other</c> 也判进去。
    /// </remarks>
    public static string RelativizeToCwd(string text, string? cwd)
    {
        ArgumentNullException.ThrowIfNull(text);

        if (cwd is null || cwd.Length == 0)
        {
            return text;
        }

        var root = TrimTrailingSeparators(cwd);
        return text.StartsWith(root + "/", StringComparison.Ordinal)
            || text.StartsWith(root + "\\", StringComparison.Ordinal)
            ? text[(root.Length + 1)..]
            : text;
    }

    /// <summary>去掉尾部的一个或多个 <c>/</c> 与 <c>\</c>（上游 <c>replace(/[/\\]+$/, '')</c>）。</summary>
    internal static string TrimTrailingSeparators(string value)
    {
        var end = value.Length;
        while (end > 0 && (value[end - 1] == '/' || value[end - 1] == '\\'))
        {
            end -= 1;
        }

        return value[..end];
    }
}

/// <summary>
/// <c>dsh-resource://file/…</c> 地址语法：在不碰文件系统的前提下构造与解析
/// （上游 <c>packages/util/workspace-path/src/file-address.ts</c>，112 行 3 个纯函数；
/// 判据 <c>file-address.spec.ts</c> 13 条 <c>it</c>，其中七条是 <c>it.each</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>地址语法：</b> <c>dsh-resource://file/session/&lt;sessionId&gt;/&lt;path&gt;</c> 或
/// <c>dsh-resource://file/absolute/&lt;path&gt;</c>。每个 id 与路径段都逐段编码，
/// 所以带 <c>#</c>／<c>?</c>／空格的名称能原样往返；<b><c>:</c> 保持字面</b>，
/// 让盘符读起来是它写的样子。
/// </para>
/// <para>
/// <b>⚠️ <c>encodeURIComponent</c> ≠ <see cref="Uri.EscapeDataString(string)"/>。</b>
/// 前者不编码 <c>! ' ( ) *</c>，后者会编码它们 ⇒ 本仓自写
/// <see cref="EncodeSegment"/>，逐字节按 JS 的保留集判定。这是本片唯一的**行为差**。
/// </para>
/// </remarks>
public static class FileAddressCodec
{
    /// <summary>每个文件地址开头的 scheme 与类型（上游 <c>FILE_ADDRESS_PREFIX</c>）。</summary>
    public const string Prefix = "dsh-resource://file/";

    /// <summary>
    /// 构造经一个会话读取的文件地址（上游 <c>sessionFileAddress</c>）。
    /// </summary>
    /// <param name="sessionId">宿主工作区解析该路径的会话。</param>
    /// <param name="path">绝对或工作区相对路径；反斜杠归一到 <c>/</c>，前导 <c>./</c> 串去掉。</param>
    /// <returns><c>dsh-resource://file/session/&lt;sessionId&gt;/&lt;path&gt;</c> 地址。</returns>
    public static string SessionFileAddress(string sessionId, string path)
    {
        ArgumentNullException.ThrowIfNull(sessionId);
        ArgumentNullException.ThrowIfNull(path);

        var normalized = TrimLeadingDotSlashSegments(path.Replace('\\', '/'));
        return $"{Prefix}session/{EncodeSegment(sessionId)}/{EncodePath(normalized)}";
    }

    /// <summary>
    /// 按绝对路径构造文件地址（上游 <c>absoluteFileAddress</c>）。
    /// </summary>
    /// <param name="path">绝对路径；反斜杠归一，前导 <c>/</c> 去掉，UNC 路径保留一个空首段。</param>
    /// <returns><c>dsh-resource://file/absolute/&lt;path&gt;</c> 地址。</returns>
    public static string AbsoluteFileAddress(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        var normalized = path.Replace('\\', '/');
        var unc = normalized.StartsWith("//", StringComparison.Ordinal);
        var absolute = normalized.TrimStart('/');
        return $"{Prefix}absolute/{(unc ? "/" : string.Empty)}{EncodePath(absolute)}";
    }

    /// <summary>
    /// 把一个文件地址读回它的各部分，**不解析 <c>.</c>／<c>..</c>**（上游 <c>parseFileAddress</c>）。
    /// </summary>
    /// <param name="address">候选地址。</param>
    /// <returns>
    /// 解析结果；当字符串不是已知作用域、带路径的 <c>dsh-resource://file/</c> URI，
    /// 或某段编码非法时是 <see langword="null"/>。
    /// </returns>
    /// <remarks>
    /// <b>查询串与锚点被忽略</b>（先按 <c>[?#]</c> 切）；**每一段只解码一次**。
    /// </remarks>
    public static FileAddress? ParseFileAddress(string address)
    {
        ArgumentNullException.ThrowIfNull(address);

        if (!address.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return null;
        }

        var body = address[Prefix.Length..];
        var end = body.IndexOfAny(['?', '#']);
        var trimmed = end == -1 ? body : body[..end];
        var parts = trimmed.Split('/');
        var scope = parts[0];
        var rest = parts[1..];

        if (scope == "session")
        {
            if (rest.Length == 0 || rest[0].Length == 0 || rest.Length == 1)
            {
                return null;
            }

            var sessionId = DecodeStrict(rest[0]);
            if (sessionId is null)
            {
                return null;
            }

            var segments = new string[rest.Length - 1];
            for (var index = 0; index < segments.Length; index += 1)
            {
                var decoded = DecodeStrict(rest[index + 1]);
                if (decoded is null)
                {
                    return null;
                }

                segments[index] = decoded;
            }

            return new FileAddress("session", sessionId, string.Join('/', segments));
        }

        if (scope == "absolute")
        {
            // 一个空首段且后面还有内容 ⇒ UNC 的 `//`；单独一个空段 ⇒ 没有路径。
            var unc = rest.Length > 1 && rest[0].Length == 0;
            var source = unc ? rest[1..] : rest;
            var segments = new string[source.Length];
            for (var index = 0; index < source.Length; index += 1)
            {
                var decoded = DecodeStrict(source[index]);
                if (decoded is null)
                {
                    return null;
                }

                segments[index] = decoded;
            }

            if (segments.Length == 0 || segments[0].Length == 0)
            {
                return null;
            }

            var joined = string.Join('/', segments);
            if (unc)
            {
                return new FileAddress("absolute", null, "//" + joined);
            }

            return new FileAddress(
                "absolute",
                null,
                IsDriveSegment(segments[0]) ? joined : "/" + joined);
        }

        return null;
    }

    /// <summary>
    /// 一个会话内读到的路径的地址：相对路径、或工作区内的绝对路径，都变成会话作用域；
    /// 工作区外的绝对路径、或工作区根未知的绝对路径，在该会话的地址里保留绝对路径
    /// （上游 <c>fileAddressFor</c>）。
    /// </summary>
    /// <param name="sessionId">该路径所在会话。</param>
    /// <param name="cwd">该会话的工作区根（已知时）。</param>
    /// <param name="path">绝对或工作区相对路径，任一种分隔符拼写。</param>
    /// <returns><c>dsh-resource://file/…</c> 地址。</returns>
    public static string FileAddressFor(string sessionId, string? cwd, string path)
    {
        ArgumentNullException.ThrowIfNull(sessionId);
        ArgumentNullException.ThrowIfNull(path);

        var normalized = path.Replace('\\', '/');
        if (!WorkspacePath.IsAbsoluteWorkspacePath(normalized))
        {
            return SessionFileAddress(sessionId, normalized);
        }

        var root = cwd is null ? string.Empty : cwd.Replace('\\', '/').TrimEnd('/');
        if (root.Length != 0 && string.Equals(normalized, root, StringComparison.Ordinal))
        {
            return SessionFileAddress(sessionId, string.Empty);
        }

        if (root.Length != 0 && normalized.StartsWith(root + "/", StringComparison.Ordinal))
        {
            return SessionFileAddress(sessionId, normalized[(root.Length + 1)..]);
        }

        return SessionFileAddress(sessionId, normalized);
    }

    /// <summary>
    /// 把一个已解码的绝对文件路径经认证的文件路由变成 URL（上游 <c>fileMediaUrl</c>）。
    /// </summary>
    /// <param name="baseUrl">HTTP(S) 应用基（含部署前缀），或 <c>dsh-app://app/</c>。</param>
    /// <param name="path">原生文件路径；Markdown 里的 URL 转义必须已解码。</param>
    /// <returns>文件 URL；传输不支持或路径非绝对时为 <see langword="null"/>。</returns>
    /// <remarks>
    /// <b>三道拒绝</b>：基既不是 <c>http(s):</c> 也不是 <c>dsh-app://app/</c>（只认这两个
    /// 精确拼写——<c>dsh-app://app.example/</c>／<c>dsh-app://app:80/</c> 都不算）；
    /// 路径不是绝对；路径以两条分隔符开头（协议相对 URL 会被当作外站）或含控制字符。
    /// </remarks>
    public static string? FileMediaUrl(string baseUrl, string path)
    {
        ArgumentNullException.ThrowIfNull(baseUrl);
        ArgumentNullException.ThrowIfNull(path);

        var supportedBase = StartsWithHttpScheme(baseUrl)
            || baseUrl.StartsWith("dsh-app://app/", StringComparison.Ordinal);
        if (!supportedBase
            || !WorkspacePath.IsAbsoluteWorkspacePath(path)
            || StartsWithTwoSeparators(path)
            || ContainsControlCharacter(path))
        {
            return null;
        }

        return CombineUrl(baseUrl, "api/file?path=" + EncodeUriComponent(path));
    }

    private static bool StartsWithHttpScheme(string value) =>
        value.StartsWith("http:", StringComparison.Ordinal)
        || value.StartsWith("https:", StringComparison.Ordinal);

    private static bool StartsWithTwoSeparators(string path) =>
        path.Length >= 2
            && (path[0] == '/' || path[0] == '\\')
            && (path[1] == '/' || path[1] == '\\');

    private static bool ContainsControlCharacter(string path)
    {
        foreach (var character in path)
        {
            if (character < 0x20 || character == 0x7f)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>把相对引用拼到 base 上（等价于 <c>new URL(relative, base).href</c>）。</summary>
    private static string CombineUrl(string baseUrl, string relative) =>
        new Uri(new Uri(baseUrl, UriKind.Absolute), relative).AbsoluteUri;

    /// <summary>对一个 id 或路径段做组件编码，<c>:</c> 保持字面（上游 <c>encodeSegment</c>）。</summary>
    private static string EncodeSegment(string segment) =>
        EncodeUriComponent(segment).Replace("%3A", ":", StringComparison.OrdinalIgnoreCase);

    /// <summary>把一条 <c>/</c> 分隔的路径逐段编码（上游 <c>encodePath</c>）。</summary>
    private static string EncodePath(string path) =>
        string.Join('/', path.Split('/').Select(EncodeSegment));

    /// <summary>去掉前导的若干个 <c>./</c> 段（上游 <c>replace(/^(?:\.\/)+/, '')</c>）。</summary>
    private static string TrimLeadingDotSlashSegments(string path)
    {
        var start = 0;
        while (string.CompareOrdinal(path, start, "./", 0, 2) == 0)
        {
            start += 2;
        }

        return path[start..];
    }

    /// <summary>一个已解码的首段是否是 Windows 盘符（<c>C:</c>）。</summary>
    private static bool IsDriveSegment(string segment) =>
        segment.Length == 2 && char.IsAsciiLetter(segment[0]) && segment[1] == ':';

    /// <summary>严格解码一段；非法转义返回 <see langword="null"/>（上游 <c>catch URIError</c>）。</summary>
    /// <remarks>
    /// <b>⚠️ <see cref="Uri.UnescapeDataString(string)"/> 与 JS <c>decodeURIComponent</c>
    /// 不等价：前者对「截断的多字节序列」不抛。</b> 例如 <c>%E0%A4%A</c>：JS 抛
    /// <c>URIError: URI malformed</c>，而 .NET 把它解成字面 <c>%E0%A4%A</c>——
    /// 于是非法地址会被当成合法路径放行（上游判据 <c>rejects ... a malformed escape</c>
    /// 正钉这一档）。所以这里先自己校验 <c>%XX</c> 结构，再要求解码结果能往返。
    /// </remarks>
    private static string? DecodeStrict(string segment)
    {
        // ① `%` 后必须恰好跟两个十六进制数字（JS decodeURIComponent 的硬要求）。
        for (var index = 0; index < segment.Length; index += 1)
        {
            if (segment[index] != '%')
            {
                continue;
            }

            if (index + 2 >= segment.Length
                || !char.IsAsciiHexDigit(segment[index + 1])
                || !char.IsAsciiHexDigit(segment[index + 2]))
            {
                return null;
            }

            index += 2;
        }

        try
        {
            var decoded = Uri.UnescapeDataString(segment);

            // ② 截断的多字节序列：.NET 不抛、JS 抛。
            //    判据：把原文的每个 `%XX` 还原成字节，再整体按 UTF-8 严格解码一次；
            //    截断序列（如 `%E0%A4%A`）在严格解码下必然失败。
            return IsWellFormedUtf8Escape(segment) ? decoded : null;
        }
        catch (UriFormatException)
        {
            return null;
        }
    }

    /// <summary>
    /// 一段 <c>%XX</c> 拼写的字节是否是**良构 UTF-8**（上游 <c>decodeURIComponent</c> 的隐含要求）。
    /// </summary>
    /// <param name="segment">已通过 <c>%XX</c> 结构校验的段。</param>
    /// <returns>良构为 <see langword="true"/>；截断／非法序列为 <see langword="false"/>。</returns>
    /// <remarks>
    /// 非 <c>%XX</c> 的字面字符按它自己的 UTF-8 字节参与判定——它们在
    /// <c>decodeURIComponent</c> 里也是先转字节再解，同一口径。
    /// </remarks>
    private static bool IsWellFormedUtf8Escape(string segment)
    {
        var bytes = new List<byte>(segment.Length);
        for (var index = 0; index < segment.Length; index += 1)
        {
            if (segment[index] == '%')
            {
                bytes.Add(Convert.ToByte(segment.Substring(index + 1, 2), 16));
                index += 2;
                continue;
            }

            bytes.AddRange(Encoding.UTF8.GetBytes([segment[index]]));
        }

        // 严格解码：非法或截断的 UTF-8 一律抛 ⇒ 这里判 false。
        try
        {
            _ = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true)
                .GetString([.. bytes]);
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    /// <summary>
    /// JS <c>encodeURIComponent</c> 的等价实现（**本片唯一的行为差**）。
    /// </summary>
    /// <param name="value">要编码的文本。</param>
    /// <returns>编码后的文本。</returns>
    /// <remarks>
    /// <para>
    /// <b>不能用 <see cref="Uri.EscapeDataString(string)"/>：保留字符集不同。</b>
    /// JS 不编码 <c>A–Z a–z 0–9 - _ . ! ~ * ' ( )</c>；
    /// .NET 不编码 <c>A–Z a–z 0–9 - _ . ~</c>（少了 <c>! ' ( ) *</c> 五个）。
    /// 于是 <c>encodeURIComponent("a!b")</c> 是 <c>a!b</c>，而
    /// <c>EscapeDataString("a!b")</c> 是 <c>a%21b</c>——上游判据里
    /// <c>w/a+b.txt</c> 那一档就钉 <c>+</c> 被编码成 <c>%2B</c>，
    /// 而 <c>!</c> 之类的差异同样会改变地址的逐字节形状。
    /// </para>
    /// <para>
    /// <b>代理对按 UTF-8 编码。</b> JS 先按 UTF-16 码元判、非 ASCII 一律先转 UTF-8 再
    /// 逐字节 <c>%XX</c>；用 <see cref="Encoding.UTF8"/> 取字节即可等价
    /// （孤立代理在两种运行时都不会出现在合法输入里）。
    /// </para>
    /// </remarks>
    internal static string EncodeUriComponent(string value)
    {
        var builder = new StringBuilder(value.Length + 8);
        foreach (var character in value)
        {
            if (IsJsUnreservedCharacter(character))
            {
                builder.Append(character);
                continue;
            }

            foreach (var octet in Encoding.UTF8.GetBytes([character]))
            {
                builder.Append('%').Append(octet.ToString("X2"));
            }
        }

        return builder.ToString();
    }

    /// <summary>JS <c>encodeURIComponent</c> 不编码的字符集。</summary>
    private static bool IsJsUnreservedCharacter(char character) =>
        char.IsAsciiLetterOrDigit(character)
        || character is '-' or '_' or '.' or '!' or '~' or '*' or '\'' or '(' or ')';
}

/// <summary>
/// 一个文件资源地址的两作用域之一（上游 <c>FileAddress</c> 联合）。
/// </summary>
/// <param name="Scope"><c>session</c> 或 <c>absolute</c>。</param>
/// <param name="SessionId">会话作用域下的会话 id；绝对作用域为 <see langword="null"/>。</param>
/// <param name="Path">
/// <c>/</c> 分隔的路径：会话作用域下是绝对或工作区相对（工作区根本身为空串）；
/// 绝对作用域下是 <c>/a/b</c>（POSIX）、<c>C:/a/b</c>（盘符）、<c>//server/share/a</c>（UNC）。
/// </param>
public sealed record FileAddress(string Scope, string? SessionId, string Path);
