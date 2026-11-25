namespace Dsh.Config;

using Dsh.Cosmokit;
using Dsh.Loader;

/// <summary>
/// 补丁文件（<c>cordis.patch.yml</c> / <c>--patch</c> 覆盖层 / bundle 的补丁）的读取与解析。
/// </summary>
/// <remarks>
/// <para>
/// 上游三个入口共用一段解析：<c>loadOptionalPatches</c>（文件缺席 = 没有这一层）、
/// <c>loadOverlayPatches</c>（调用方点了名，缺席就是配置错）、<c>parsePatchList</c>（真正干活的那个）。
/// 本仓合成一个类，别名关系用两个方法表达：<see cref="LoadOptional"/> 与 <see cref="LoadOverlay"/>。
/// </para>
/// <para>
/// <b>三条"跳过 vs 抛"的分界必须记住：</b> 文件<b>不存在</b>在可选那一侧等于"没有这一层"；
/// 文件<b>存在但读不动 / 解析不了 / 不是数组</b>在两侧都是错误——那是一份"在的、但用不了"的层，
/// 静默跳过会让用户以为补丁生效了。上游注释写得很直白："a present patch file that cannot apply
/// is a misconfiguration and must fail loud at boot, never be silently skipped"。
/// </para>
/// <para>
/// <b>只有 <c>insert</c> 里的插件名会被改写成 file URL，而且只有三种写法会被改写</b>
/// （绝对路径、<c>./</c>、<c>../</c>；注意 <c>.\</c> 这种反斜杠相对写法<b>不</b>算——上游判的是字符串
/// 前缀 <c>'./'</c>，不是"是不是相对路径"）。补丁自己的 <c>name</c> 字段不动：它是"打得准不准"的
/// 断言名，改写会让它与目标行对不上。登记在 <c>C178</c>。
/// </para>
/// <para>
/// <b>认不出的键直接丢弃（<c>C061</c>）。</b> 上游的补丁对象带着 <c>[key: string]: any</c>，
/// 多出来的键会随覆盖写进目标行；本仓 <see cref="EntryOptions"/> 字段固定，写不进去。丢弃是安全的：
/// 那些键在上游也不会被任何消费者读到，唯一的差别是文件里留不留垃圾。
/// </para>
/// </remarks>
public static class PatchDocument
{
    /// <summary>诊断里称呼"用户补丁层"的那个词（上游 <c>parsePatchList</c> 的 <c>label</c>）。</summary>
    public const string PatchesLabel = "patches";

    /// <summary>诊断里称呼"覆盖层"的那个词。</summary>
    public const string OverlayLabel = "overlay";

    private const string IdKey = "id";
    private const string NameKey = "name";
    private const string InsertKey = "insert";
    private const string ConfigKey = "config";
    private const string GroupKey = "group";
    private const string DisabledKey = "disabled";
    private const string InjectKey = "inject";
    private const string IsolateKey = "isolate";
    private const string InterceptKey = "intercept";

    /// <summary>读一份可选的补丁层。</summary>
    /// <param name="binName">诊断前缀（上游是 <c>dsh</c>）。</param>
    /// <param name="file">补丁文件的绝对路径。</param>
    /// <returns>补丁列表；文件不存在时为 <see langword="null"/>（"没有这一层"）。</returns>
    /// <exception cref="InvalidOperationException">文件存在但读不出来。</exception>
    /// <exception cref="FormatException">内容不是合法的补丁列表。</exception>
    public static IReadOnlyList<PatchOptions>? LoadOptional(string binName, string file)
    {
        var content = Read(binName, file, PatchesLabel, missingIsEmpty: true);
        return content is null ? null : Parse(binName, file, content, PatchesLabel);
    }

    /// <summary>读一份必需的覆盖层。</summary>
    /// <param name="binName">诊断前缀。</param>
    /// <param name="file">覆盖层文件的绝对路径。</param>
    /// <returns>补丁列表。</returns>
    /// <exception cref="InvalidOperationException">文件读不出来（包括不存在——调用方点了名）。</exception>
    /// <exception cref="FormatException">内容不是合法的补丁列表。</exception>
    public static IReadOnlyList<PatchOptions> LoadOverlay(string binName, string file)
    {
        var content = Read(binName, file, OverlayLabel, missingIsEmpty: false);
        return Parse(binName, file, content!, OverlayLabel);
    }

    /// <summary>把补丁文件的正文解析成补丁列表。</summary>
    /// <param name="binName">诊断前缀。</param>
    /// <param name="file">文件路径（只用于诊断与锚定相对名）。</param>
    /// <param name="content">正文。</param>
    /// <param name="label">诊断里怎么称呼这份列表（<c>patches</c> / <c>overlay</c>）。</param>
    /// <returns>补丁列表。</returns>
    /// <exception cref="FormatException">不是合法 YAML、顶层不是数组、条目不是映射、或某个字段形状不对。</exception>
    public static IReadOnlyList<PatchOptions> Parse(
        string binName,
        string file,
        string content,
        string label)
    {
        ArgumentException.ThrowIfNullOrEmpty(binName);
        ArgumentException.ThrowIfNullOrEmpty(file);
        ArgumentNullException.ThrowIfNull(content);

        object? parsed;
        try
        {
            parsed = YamlConfig.Load(content);
        }
        catch (FormatException error)
        {
            throw new FormatException($"{binName}: failed to parse {label} {file}: {error.Message}", error);
        }

        if (parsed is not IReadOnlyList<object?> rows)
        {
            throw new FormatException(
                $"{binName}: {label} {file} must be a top-level YAML array of loader patch entries");
        }

        // 锚定的基准是**补丁文件所在目录**（`dirname(resolve(file))`），不是当前工作目录：
        // 一份 `--patch ./ops/overlay.yml` 里写的 `./rule.mjs` 指的是 `ops/rule.mjs`。
        var baseDir = Path.GetDirectoryName(Path.GetFullPath(file)) ?? Directory.GetCurrentDirectory();
        var patches = new List<PatchOptions>(rows.Count);
        for (var index = 0; index < rows.Count; index++)
        {
            patches.Add(ParsePatch(rows[index], binName, file, label, index, baseDir));
        }

        return patches;
    }

    /// <summary>把**已经解析好的数据**读成补丁列表（不是从文件正文）。</summary>
    /// <param name="data">数据树（YAML/JSON 读出来的样子）。</param>
    /// <param name="anchorFile">相对插件名相对于哪个文件锚定。</param>
    /// <returns>补丁列表。</returns>
    /// <exception cref="FormatException">不是数组、条目不是映射、或某个字段形状不对。</exception>
    /// <remarks>
    /// <para>
    /// <b>与 <see cref="Parse"/> 的唯一差别是"正文从哪来"。</b> 补丁不一定来自一份补丁文件：
    /// 一个 <c>cordis:include</c> 行的 <c>config.patches</c> 就是一段**内联**的补丁数据，
    /// 它已经在配置树里了，没有文件可读。上游那条路是把它原样交给 <c>applyEntryPatches</c>
    /// （JS 里那些对象本来就是 <c>PatchOptions</c>）；本仓必须过一遍同一个读法，
    /// 否则"配置里的补丁"与"文件里的补丁"会变成两套解析——第二套迟早少一个字段。
    /// </para>
    /// <para>
    /// <b>锚定基准是 <paramref name="anchorFile"/> 所在目录。</b> 上游对内联补丁不做锚定
    /// （相对名原样交给装载器），本仓在这里补上"相对于写它的那个文件"——
    /// 因为 <see cref="PatchOptions"/> 的读法本来就有这条契约，而少锚定一次会让
    /// 相对名相对于进程当前目录解析，那是最难查的一类环境相关失败。
    /// </para>
    /// </remarks>
    public static IReadOnlyList<PatchOptions> FromData(object? data, string anchorFile)
    {
        ArgumentException.ThrowIfNullOrEmpty(anchorFile);

        if (data is not IReadOnlyList<object?> rows)
        {
            throw new FormatException($"{anchorFile}: patches must be a top-level array of loader patch entries");
        }

        var baseDir = Path.GetDirectoryName(Path.GetFullPath(anchorFile)) ?? Directory.GetCurrentDirectory();
        var patches = new List<PatchOptions>(rows.Count);
        for (var index = 0; index < rows.Count; index++)
        {
            patches.Add(ParsePatch(rows[index], "dsh", anchorFile, PatchesLabel, index, baseDir));
        }

        return patches;
    }

    /// <summary>把一段插件名解析成绝对路径的 file URL（上游 <c>pathToFileURL(resolve(base, name))</c>）。</summary>
    /// <param name="patchFile">补丁文件路径。</param>
    /// <param name="name">条目里写的插件名。</param>
    /// <returns>file URL。</returns>
    public static string AnchorPluginName(string patchFile, string name)
    {
        var baseDir = Path.GetDirectoryName(Path.GetFullPath(patchFile)) ?? Directory.GetCurrentDirectory();
        return ToFileUrl(Resolve(baseDir, name));
    }

    private static string? Read(string binName, string file, string label, bool missingIsEmpty)
    {
        try
        {
            return File.ReadAllText(file);
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            // 上游只把 `ENOENT`（含祖先目录不存在）读成"没有这一层"。
            if (missingIsEmpty) return null;

            throw new InvalidOperationException(
                $"{binName}: failed to read {label} {file}: {error.Message}", error);
        }
        catch (Exception error) when (error is IOException
            or UnauthorizedAccessException
            or ArgumentException
            or NotSupportedException)
        {
            // 其余读失败一律上抛：上游那条"同名的东西是个目录"的判据就落在这里
            // （Windows 上是 `UnauthorizedAccessException`，POSIX 上是 `IsADirectory`）。
            throw new InvalidOperationException(
                $"{binName}: failed to read {label} {file}: {error.Message}", error);
        }
    }

    private static PatchOptions ParsePatch(
        object? item,
        string binName,
        string file,
        string label,
        int index,
        string baseDir)
    {
        if (item is not IReadOnlyDictionary<string, object?> map)
        {
            throw new FormatException(
                $"{binName}: {label} entry {index + 1} in {file} must be a mapping (a loader patch entry)");
        }

        var id = EntryDocument.OptionalString(map, IdKey);
        var name = EntryDocument.OptionalString(map, NameKey);

        IReadOnlyList<EntryOptions>? insert = null;
        if (map.TryGetValue(InsertKey, out var rawInsert))
        {
            if (rawInsert is not IReadOnlyList<object?> rows)
            {
                // 上游这里没有显式校验：`insert` 不是数组时 `patch.insert?.forEach` 直接 TypeError。
                // 本仓给一句能读的话——但**判据只落在"抛"上**，文案是自己的。
                throw new FormatException(
                    $"{binName}: {label} entry {index + 1} in {file} has an insert that is not a list of loader entries");
            }

            var entries = EntryDocument.Parse(rows);
            var anchored = new List<EntryOptions>(entries.Count);
            foreach (var entry in entries)
            {
                anchored.Add(Anchor(entry, baseDir));
            }

            insert = anchored;
        }

        // 其余键都是"覆盖到目标行上的字段"。`id` / `name` / `insert` 已被上面取走——
        // 与 <see cref="PatchOptions"/> 的注释同源：id 决定打在哪、name 决定打得准不准。
        var overrides = new EntryOptionsPatch();
        if (map.TryGetValue(ConfigKey, out var config))
        {
            overrides = overrides with { Config = Optional<object?>.Of(config) };
        }

        if (map.TryGetValue(GroupKey, out var group))
        {
            overrides = overrides with { Group = Optional<bool?>.Of(EntryDocument.OptionalBool(map, GroupKey)) };
        }

        if (map.TryGetValue(DisabledKey, out _))
        {
            var (disabled, expression) = EntryDocument.ParseDisabled(map);

            // **两副面孔互斥**：表达式那一侧只设 `DisabledExpression`，布尔那一侧只设 `Disabled`。
            // 初版把 `Disabled` 无条件设成 `Optional.Of(disabled)`，而 `Optional.Of(null)` 是
            // "有值、值为 null"（= 清空），于是表达式型的那条补丁同时宣称"把 disabled 清空"——
            // 用例当场抓到了（§139）。
            overrides = expression is null
                ? overrides with { Disabled = Optional<bool?>.Of(disabled) }
                : overrides with { DisabledExpression = Optional<string?>.Of(expression) };
        }

        if (map.ContainsKey(InjectKey))
        {
            // ⚠️ **`inject` 走双形态解析，不是 `OptionalMap`。** 上游 `PatchOptions.inject`
            // 是 `any`（`vendor/include/src/index.ts:138`），而它能落到 `EntryOptions.inject`
            // 上，后者是 `Inject = (keyof M)[] | {...}`——所以补丁里也允许数组。
            overrides = overrides with { Inject = Optional<InjectDecl>.Of(EntryDocument.ParseInject(map)) };
        }

        if (map.ContainsKey(IsolateKey))
        {
            overrides = overrides with { Isolate = Optional<IReadOnlyDictionary<string, object?>?>.Of(EntryDocument.OptionalMap(map, IsolateKey)) };
        }

        if (map.ContainsKey(InterceptKey))
        {
            overrides = overrides with { Intercept = Optional<IReadOnlyDictionary<string, object?>?>.Of(EntryDocument.OptionalMap(map, InterceptKey)) };
        }

        return new PatchOptions
        {
            Id = id,
            Name = name,
            Insert = insert,
            Overrides = overrides,
        };
    }

    /// <summary>把 <c>insert</c> 里该改写的插件名改成 file URL，并递归组子行。</summary>
    /// <remarks>
    /// 上游 <c>anchorInsertedPluginNames</c>：判据是"绝对路径 或 <c>./</c> 前缀 或 <c>../</c> 前缀"，
    /// 递归条件是 <c>entry.group &amp;&amp; Array.isArray(entry.config)</c>。两处都照抄，
    /// 包括<b>不</b>改写 <c>.\rule.mjs</c> 这种反斜杠写法——上游判的是字符串前缀。
    /// </remarks>
    private static EntryOptions Anchor(EntryOptions entry, string baseDir)
    {
        var name = entry.Name;
        if (name.Length > 0 && NeedsAnchoring(name))
        {
            entry = entry with { Name = ToFileUrl(Resolve(baseDir, name)) };
        }

        if (entry.IsGroup && entry.Config is IReadOnlyList<EntryOptions> children)
        {
            var anchored = new List<EntryOptions>(children.Count);
            foreach (var child in children)
            {
                anchored.Add(Anchor(child, baseDir));
            }

            entry = entry with { Config = anchored };
        }

        return entry;
    }

    private static bool NeedsAnchoring(string name) =>
        IsAbsolute(name)
        || name.StartsWith("./", StringComparison.Ordinal)
        || name.StartsWith("../", StringComparison.Ordinal);

    /// <summary>Node <c>path.isAbsolute</c> 的等价物（平台各一套规则）。</summary>
    /// <remarks>
    /// <b>不能用 <c>Path.IsPathRooted</c>：</b> 它在 Windows 上把 <c>C:foo</c>（驱动器相对）判成 true，
    /// 而 Node 判 false；<c>Path.IsPathFullyQualified</c> 又反过来把 <c>/foo</c> 判成 false。
    /// 两个 BCL 函数都与 Node 差一处，所以这里照 Node 的规则手写，四条取值用用例钉住
    /// （<c>C:foo</c> false / <c>/foo</c> true / <c>C:\foo</c> true / <c>\\srv\s</c> true）。
    /// ⚠️ 非 Windows 那一支在本机**零判据**（同 <c>C174</c> 的 M9），照 POSIX 规则如实写着。
    /// </remarks>
    private static bool IsAbsolute(string name)
    {
        // Node 的 `isAbsolute('')` 是 false；这里显式挡住空串，而不是靠调用方先判长度
        // （`name[0]` 在空串上会抛 `IndexOutOfRangeException`）。
        if (name.Length == 0) return false;

        if (OperatingSystem.IsWindows())
        {
            return name[0] is '/' or '\\'
                || (name.Length >= 3
                    && char.IsAsciiLetter(name[0])
                    && name[1] == ':'
                    && name[2] is '/' or '\\');
        }

        return name[0] == '/';
    }

    /// <summary>Node <c>path.resolve(base, name)</c>：绝对名原样规范化，相对名拼在基准目录下。</summary>
    private static string Resolve(string baseDir, string name) => IsAbsolute(name)
        ? Path.GetFullPath(name)
        : Path.GetFullPath(Path.Join(baseDir, name));

    /// <summary>Node <c>pathToFileURL</c>：空格、<c>#</c>、<c>%</c> 都要百分号转义。</summary>
    private static string ToFileUrl(string path) => new Uri(path).AbsoluteUri;
}
