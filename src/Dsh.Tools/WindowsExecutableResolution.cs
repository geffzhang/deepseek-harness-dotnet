namespace Dsh.Tools;

/// <summary>
/// Windows 可执行文件解析：按 libuv／Node 的 spawn 搜索顺序，把目标 argv[0]
/// 解析成一个可直接交给 <c>CreateProcessW</c> 的应用名（上游
/// <c>subprocess-local/src/runner-launch.ts</c> 的 <c>resolveWindowsExecutable</c> 一族）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 为什么这条必须自己实现。</b> .NET 的 <see cref="Path"/> 没有「按 Windows PATH 找
/// 可执行文件」的公开 API，而 <c>Process.Start</c> 的搜索顺序是 CLR 自己的、与 libuv 不同：
/// 它不试 <c>.com</c>、不认 <c>NoDefaultCurrentDirectoryInExePath</c>、也不剥盘符相对路径。
/// 上游这条判据断言的是<strong>逐位的探测顺序</strong>（<c>probed</c> 数组逐项相等），
/// 换个搜索器就整条对不上。
/// </para>
/// <para>
/// <b>⚠️ 注入缝是生产签名自带的。</b> 上游把 <c>exists</c> 写在 <c>resolveWindowsExecutable</c>
/// 的参数表里（<c>exists: (candidate: string) =&gt; boolean = executableCandidateExists</c>），
/// 注释明说「injectable non-directory candidate probe used by tests」。本仓照搬成
/// <see cref="Func{T,TResult}"/> 参数——不是为测试后开的缝。于是整套决策逻辑零文件系统依赖：
/// 本机是 Windows（甚至不是 Windows）都能逐条跑完整场景。
/// </para>
/// <para>
/// <b>⚠️ 本片只落决策逻辑。</b> 默认的 <c>executableCandidateExists</c>（真 <c>stat</c>／<c>lstat</c>）
/// 与它那条「目录不算、悬空符号链接算」的规则，依赖真文件系统与 POSIX 符号链接权限 ⇒ 与本片
/// 一起落但单独判据，如实记录它的边界。
/// </para>
/// </remarks>
public static class WindowsExecutableResolution
{
    /// <summary>默认当前目录搜索策略的环境变量名（上游 <c>NODEFAULTCURRENTDIRECTORYINEXEPATH</c>）。</summary>
    public const string NoDefaultCurrentDirectoryInExePath = "NODEFAULTCURRENTDIRECTORYINEXEPATH";

    /// <summary>PATH 环境变量名。</summary>
    public const string PathVariable = "PATH";

    /// <summary>
    /// 在一个环境字典里按 <b>大小写不敏感</b> 找某个变量，胜过「先按原始大小写找」。
    /// </summary>
    /// <param name="environment">环境字典。</param>
    /// <param name="name">要的大小写形式（<c>PATH</c>／<c>NODEFAULTCURRENTDIRECTORYINEXEPATH</c>）。</param>
    /// <returns>变量的值；找不到时为 <see langword="null"/>。</returns>
    /// <remarks>
    /// <b>⚠️ 键要<strong>先排序</strong>再比。</b> 上游是
    /// <c>for (const key of Object.keys(env).sort())</c>——同一个变量在字典里出现多个大小写变体时
    /// （<c>Path</c>／<c>PATH</c>），取的是**字典序第一个**匹配。不排序会让结果依赖字典的枚举顺序，
    /// 而 <c>Dictionary</c> 的枚举顺序在 .NET 里没有承诺。
    /// <para>
    /// <b>值可空，且「值为 null」与「键不存在」在返回值上不可分。</b> 上游返回 <c>string | undefined</c>；
    /// 调用方那两处 <c>??</c> 对 <c>undefined</c> 是**继续回退**，所以「显式给了 <c>PATH = null</c>」
    /// 与「没给 PATH」在**回退链**上后果相同——都会落到下一级。本仓照抄这个语义
    /// （返回 <c>null</c> 时调用方的 <c>??</c> 继续回退）。
    /// </para>
    /// <para>
    /// ⚠️ 这条曾经写反过：注释一度声称「前者命中后就不再往下回退」，判据实测把它推翻了
    /// （见 <c>ANullValuedVariableStillFallsThroughOnThePathChain</c>）。
    /// </para>
    /// </remarks>
    public static string? EnvironmentValue(
        IReadOnlyDictionary<string, string?> environment,
        string name)
    {
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(name);

        string? found = null;
        foreach (var key in environment.Keys.OrderBy(static key => key, StringComparer.Ordinal))
        {
            if (!string.Equals(key, name, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            // 字典序第一个匹配就是它：即便值是 null 也停（null 是"存在但没值"，不是"不存在"），
            // 所以这里不能写成「找到非 null 才返回」。
            found = environment[key];
            break;
        }

        return found;
    }

    /// <summary>
    /// 把一条 Windows PATH 拆成目录列表（上游 <c>windowsPathDirectories</c>）。
    /// </summary>
    /// <param name="path">PATH 的原文。</param>
    /// <returns>按出现顺序的目录，空段已丢弃。</returns>
    /// <remarks>
    /// <para>
    /// <b>引号段可以含分号。</b> <c>"C:\semi;colon";C:\later</c> 是两个目录，不是三个。
    /// 这是 Windows PATH 的既有写法（目录名里真能带分号），照直切会把一个路径劈成两半，
    /// 于是那个工具永远找不到。
    /// </para>
    /// <para>
    /// <b>未闭合引号吃到串尾。</b> <c>"unterminated</c> 整个成为一个目录（并剥掉那个引号），
    /// 不是报错也不是丢弃——上游就是这么处理的，判据逐字钉住它。
    /// </para>
    /// <para>
    /// <b>空段与裸分号跳过。</b> <c>;;C:\bin</c> 与 <c>"";C:\bin</c> 都只给出 <c>C:\bin</c>——
    /// 空段在 Windows 上不表示"当前目录"（那是 POSIX 的约定），把它当当前目录会多探一批候选。
    /// </para>
    /// </remarks>
    public static IReadOnlyList<string> PathDirectories(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        var directories = new List<string>();
        var start = 0;
        while (start < path.Length)
        {
            if (path[start] == ';')
            {
                start += 1;
                continue;
            }

            var quote = path[start];
            var quoted = quote == '"' || quote == '\'';
            // 引号段：分号从闭引号之后才找；引号没闭合就一路吃到串尾。
            var quoteEnd = quoted ? path.IndexOf(quote, start + 1) : -1;
            var searchFrom = quoted ? (quoteEnd < 0 ? path.Length : quoteEnd) : start;

            var separator = path.IndexOf(';', searchFrom);
            var end = separator < 0 ? path.Length : separator;
            var directory = path[start..end];
            if (directory.StartsWith('"') || directory.StartsWith('\''))
            {
                directory = directory[1..];
            }

            if (directory.EndsWith('"') || directory.EndsWith('\''))
            {
                directory = directory[..^1];
            }

            if (directory.Length > 0)
            {
                directories.Add(directory);
            }

            start = end + 1;
        }

        return directories;
    }

    /// <summary>
    /// 一条命令里「文件名」从哪里开始（上游 <c>windowsFileNameStart</c>）。
    /// </summary>
    /// <param name="command">目标 argv[0] 原文。</param>
    /// <returns>文件名的起始下标；不含任何分隔符时是 <c>command.Length</c>。</returns>
    /// <remarks>
    /// <b>从尾部往前找 <c>\</c>／<c>/</c>／<c>:</c> 三种分隔符。</b> 冒号也算，
    /// 所以 <c>C:tools\tool</c> 的文件名是 <c>tool</c>、目录部分是 <c>C:tools\</c>——
    /// 这正是「盘符相对路径」那种写法的解析起点。
    /// </remarks>
    public static int FileNameStart(string command)
    {
        ArgumentNullException.ThrowIfNull(command);

        var start = command.Length;
        while (start > 0 && command[start - 1] is not ('\\' or '/' or ':'))
        {
            start -= 1;
        }

        return start;
    }

    /// <summary>
    /// 把一个搜索根、一个文件名与目标 cwd 拼成一个候选路径（上游 <c>windowsSearchPathJoin</c>）。
    /// </summary>
    /// <param name="directory">搜索根（可能是空串、UNC、根相对、盘符相对或盘符绝对）。</param>
    /// <param name="name">文件名。</param>
    /// <param name="cwd">目标进程的工作目录。</param>
    /// <returns>拼接出来的候选路径。</returns>
    /// <remarks>
    /// <para>
    /// <b>四种根各有各的前缀规则，一条都不能并。</b>
    /// </para>
    /// <list type="number">
    /// <item><description>
    /// <b>UNC</b>（<c>\\server\share</c>）：前缀为空，原样用根。
    /// </description></item>
    /// <item><description>
    /// <b>根相对</b>（<c>\tools</c>）：前缀是 cwd 的**盘符部分**（<c>cwd[0..2]</c>），
    /// 于是 <c>\tools\tool</c> 在当前盘 <c>C:</c> 上变成 <c>C:\tools\tool</c>。
    /// </description></item>
    /// <item><description>
    /// <b>盘符相对</b>（<c>C:tools</c>）：若根与 cwd <strong>同盘</strong>，剥掉盘符、
    /// 前缀用 cwd（<c>C:\target</c> ＋ <c>tools\tool</c> ⇒ <c>C:\target\tools\tool</c>）；
    /// <strong>异盘</strong>则前缀为空（Windows 上那意味着"那个盘的当前目录"，本仓不猜它）。
    /// </description></item>
    /// <item><description>
    /// <b>盘符绝对</b>（<c>C:\tools</c>）：前缀为空，原样用根。
    /// </description></item>
    /// </list>
    /// <para>
    /// <b>拼接要考虑分隔符。</b> 基线末尾已经是分隔符就不再加，否则补一个 <c>\</c>——
    /// 多加一个会造出 <c>C:\tools\\tool.exe</c>，那个路径在 Windows 上通常仍然打开得，
    /// 于是错误会一直藏着，直到某个对路径敏感的环节把它拒掉。
    /// </para>
    /// </remarks>
    public static string SearchPathJoin(string directory, string name, string cwd)
    {
        ArgumentNullException.ThrowIfNull(directory);
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(cwd);

        var prefix = cwd;
        var adjustedDirectory = directory;

        static bool IsSlash(char value) => value is '\\' or '/';

        if (directory.Length > 2 && IsSlash(directory[0]) && IsSlash(directory[1]))
        {
            // UNC：\\server\share\... 自带完整根，不挂 cwd。
            prefix = string.Empty;
        }
        else if (directory.Length >= 1 && IsSlash(directory[0]))
        {
            // 根相对：\tools 挂到当前盘的根（cwd 的前两个字符就是盘符）。
            // 上游是 `cwd.slice(0, 2)`：cwd 比两个字符短时原样返回那截短串，不补不猜。
            prefix = cwd.Length <= 2 ? cwd : cwd[..2];
        }
        else if (directory.Length >= 2
            && directory[1] == ':'
            && (directory.Length < 3 || !IsSlash(directory[2])))
        {
            // 盘符相对：C:tools。同盘才相对 cwd，异盘不猜。
            if (cwd.Length < 2
                || !string.Equals(cwd[..2], directory[..2], StringComparison.OrdinalIgnoreCase))
            {
                prefix = string.Empty;
            }
            else
            {
                adjustedDirectory = directory[2..];
            }
        }
        else if (directory.Length > 2 && directory[1] == ':')
        {
            // 盘符绝对：C:\tools 自带完整根。
            prefix = string.Empty;
        }

        static string Append(string basePart, string part)
        {
            if (basePart.Length == 0 || part.Length == 0)
            {
                return basePart + part;
            }

            return basePart[^1] is '\\' or '/' or ':' ? basePart + part : basePart + "\\" + part;
        }

        return Append(Append(prefix, adjustedDirectory), name);
    }

    /// <summary>
    /// 一个基线要试的可执行文件名（上游 <c>windowsExecutableNames</c>）。
    /// </summary>
    /// <param name="command">已拼好的基线（不含扩展名决策）。</param>
    /// <param name="name">原始文件名，用来判断有没有扩展名。</param>
    /// <returns>按尝试顺序的候选名。</returns>
    /// <remarks>
    /// <para>
    /// <b>只有原始文件名<strong>本身带扩展名</strong>才试原名。</b> <c>local.exe</c> 先试
    /// <c>local.exe</c>；<c>bash</c> 不试 <c>bash</c>（在 Windows 上那通常不是可执行文件）。
    /// 「带扩展名」的判据是「点存在且不在最后一个字符」——<c>tool.</c> 的末位点**不算**扩展名。
    /// </para>
    /// <para>
    /// <b>末尾是点时不补分隔符。</b> <c>tool.</c> 的候选是 <c>tool.com</c>／<c>tool.exe</c>
    /// （拼 <c>com</c>／<c>exe</c> 而不是 <c>.com</c>／<c>.exe</c>），否则会造出
    /// <c>tool..com</c>。判据逐字钉的就是这个。
    /// </para>
    /// <para>
    /// <b>顺序是 <c>.com</c> 先于 <c>.exe</c>。</b> 这是 Windows 的 <c>PATHEXT</c> 默认顺序在
    /// libuv 里的体现——反过来会让同时存在 <c>tool.com</c> 与 <c>tool.exe</c> 的目录解析错。
    /// </para>
    /// </remarks>
    public static IReadOnlyList<string> ExecutableNames(string command, string name)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(name);

        var dot = name.IndexOf('.');
        var hasExtension = dot >= 0 && dot < name.Length - 1;
        var separator = name.EndsWith('.') ? string.Empty : ".";

        var names = new List<string>(3);
        if (hasExtension)
        {
            names.Add(command);
        }

        names.Add(command + separator + "com");
        names.Add(command + separator + "exe");
        return names;
    }

    /// <summary>
    /// 按 libuv／Node 的 Windows spawn 搜索顺序解析可执行文件路径。
    /// </summary>
    /// <param name="command">目标 argv[0] 原文（<b>原样保留在命令行里的那一项</b>）。</param>
    /// <param name="cwd">目标进程最终的工作目录，用于相对搜索根。</param>
    /// <param name="environment">目标子进程的环境（含 PATH）。</param>
    /// <param name="exists">可注入的「候选存在且不是目录」探测器。</param>
    /// <param name="currentEnvironment">runner 自己的环境，提供 PATH 回退与当前目录搜索策略。</param>
    /// <returns>可直接交给 <c>CreateProcessW</c> 的应用名；一个候选都不存在时为 <see langword="null"/>。</returns>
    /// <remarks>
    /// <para>
    /// <b>搜索顺序是契约。</b> 命令里带路径（含分隔符）就只探那一个目录；
    /// 不带路径则先探当前目录（除非 <c>NoDefaultCurrentDirectoryInExePath</c> 在场），
    /// 再按 PATH 逐目录探——每个目录内按 <see cref="ExecutableNames"/> 的顺序试探。
    /// 判据断言的是**探测序列逐位相等**，不只是"最终找到了"。
    /// </para>
    /// <para>
    /// <b>PATH 的两级回退。</b> 先用目标环境里的 PATH，没有才用 runner 自己的 PATH，
    /// 都还没有就是空串（于是只剩当前目录那一个根）。这两级不能合并：
    /// 目标环境里**显式给了一个空 PATH** 与**没给 PATH** 后果不同。
    /// </para>
    /// <para>
    /// <b>原 argv[0] 要原样保留。</b> 上游注释写明「preserving the caller's original command-line
    /// argv entry separately」——解析出来的路径只用于启动，命令行里那一项仍是用户写的样子。
    /// 本函数只返回解析结果，不改调用方的 argv。
    /// </para>
    /// </remarks>
    public static string? Resolve(
        string command,
        string cwd,
        IReadOnlyDictionary<string, string?> environment,
        Func<string, bool> exists,
        IReadOnlyDictionary<string, string?>? currentEnvironment = null)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(cwd);
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(exists);

        var nameStart = FileNameStart(command);
        var directory = command[..nameStart];
        var name = command[nameStart..];
        var hasPath = nameStart != 0;

        var roots = new List<string>();
        if (hasPath)
        {
            roots.Add(directory);
        }
        else
        {
            // 当前目录是第一个搜索根，除非环境里明确关掉了这个行为。
            if (EnvironmentValue(currentEnvironment ?? EmptyEnvironment, NoDefaultCurrentDirectoryInExePath) is null)
            {
                roots.Add(string.Empty);
            }

            var path = EnvironmentValue(environment, PathVariable)
                ?? EnvironmentValue(currentEnvironment ?? EmptyEnvironment, PathVariable)
                ?? string.Empty;
            roots.AddRange(PathDirectories(path));
        }

        foreach (var root in roots)
        {
            var basePath = SearchPathJoin(root, name, cwd);
            foreach (var candidate in ExecutableNames(basePath, name))
            {
                if (exists(candidate))
                {
                    return candidate;
                }
            }
        }

        return null;
    }

    private static readonly IReadOnlyDictionary<string, string?> EmptyEnvironment =
        new Dictionary<string, string?>(StringComparer.Ordinal);
}
