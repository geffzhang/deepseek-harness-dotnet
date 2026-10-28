namespace Dsh.Boot.AppBoot;

using Dsh.Config;
using Dsh.Infra;
using Dsh.Loader;

using Path = System.IO.Path;

/// <summary>
/// 把一条 <c>cordis:include</c> 行的配置**只读地**展开成一串子行（上游 <c>collect.ts</c> 的 <c>walkInclude</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>它与 <see cref="EntryFileTree"/> 的差别只有两条：不建树、不写盘。</b> 启动路径上那棵文件树
/// 会在文件缺席时把 <c>initial</c> **写出去**，而"打印一份 schema"这件事绝不能改动用户的 profile
/// ——上游注释把这条写死了（"expands initial entries in memory without writing missing include files"）。
/// 除此之外两者读的是同一份格式、同一套补丁、同一个 <see cref="EntryPatcher"/>。
/// </para>
/// <para>
/// <b>因此这里有一份"第二个读者"，必须配与两侧无关的对照。</b> 本仓的纪律是"同一条规则两处实现时，
/// 第二份要配一条不依赖任何一侧的判据"——用例
/// <c>ReadsTheSameRowsAsTheBootTree</c> 拿同一个文件分别过 <see cref="EntryFileTree"/>（真启动）
/// 与本类，比对**读出来的行**；那边写盘、这边不写，两边唯一的共同真源是文件正文。
/// </para>
/// <para>
/// <b>环检测用规范化路径的集合，加与删都在本类里（<c>try/finally</c>）。</b> 上游
/// <c>ancestors.add(canonical)</c> 之后必在 <c>finally</c> 里删——因为"同一个文件被两处
/// include"是合法的，只有"自己（直接或间接）包含自己"才是环。少了 <c>finally</c>，
/// 一次失败会让同一份文件在本次收集里永远被当成环。
/// </para>
/// <para>
/// <b>规范化是 <see cref="Path.GetFullPath(string)"/>，不是 realpath（<c>C227</c>）。</b>
/// 本仓没有 realpath：目录链接造成的环认不出来，而上游认得出。判据因此也只能按"逻辑路径相同"写。
/// </para>
/// </remarks>
public sealed class IncludeInspector
{
    /// <summary>能当 include 文件的后缀（上游 <c>['.json', '.yaml', '.yml']</c>）。</summary>
    private static readonly string[] SupportedExtensions = [".json", ".yaml", ".yml"];

    /// <summary>条目元数据里必须是字符串的两个键。</summary>
    private static readonly string[] MetadataKeys = ["id", "name"];

    /// <summary>"这个键根本没写"的哨兵（与"写成了 null"分开）。</summary>
    private static readonly object Absent = new();

    private readonly IFileSystem _files;

    /// <summary>造一个展开器。</summary>
    /// <param name="files">文件系统。</param>
    public IncludeInspector(IFileSystem files)
    {
        ArgumentNullException.ThrowIfNull(files);
        _files = files;
    }

    /// <summary>展开一条 include 行。</summary>
    /// <param name="config">那一行的 <c>config</c>（可能是 <see cref="EntryFileTreeOptions"/>，也可能是畸形值）。</param>
    /// <param name="baseDirectory">写这条 include 行的那个文件所在目录（相对路径与它对齐）。</param>
    /// <param name="ancestors">已进入的文件（规范化路径）；本类负责加与删。</param>
    /// <param name="walk">拿到子行与子目录之后的去处（上游在这里回调 <c>walk</c>）。</param>
    /// <param name="warn">补丁被跳过时的告警去处；为空时不报告。</param>
    /// <param name="cancellationToken">取消。</param>
    /// <returns>完成。</returns>
    /// <exception cref="FormatException">配置形状、文件内容、或补丁合成失败（消息即用户可见的诊断）。</exception>
    /// <exception cref="FileNotFoundException">文件与 <c>initial</c> 都没有。</exception>
    /// <remarks>
    /// <b>子行的基址是 include 文件自己的目录，不是父目录。</b> 上游
    /// <c>new URL('.', pathToFileURL(filename)).href</c>；少了这一步，嵌套 include 里的
    /// <c>./x.yml</c> 会按上一层目录解析——错得静默，且只在嵌套两层以上时暴露。
    /// </remarks>
    public async Task WalkAsync(
        object? config,
        string baseDirectory,
        ISet<string> ancestors,
        Func<IReadOnlyList<EntryOptions>, string, Task> walk,
        Action<string>? warn = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(baseDirectory);
        ArgumentNullException.ThrowIfNull(ancestors);
        ArgumentNullException.ThrowIfNull(walk);

        var options = ParseConfig(config);
        var filename = Resolve(baseDirectory, options.Path);
        var extension = Path.GetExtension(filename);
        if (!SupportedExtensions.Contains(extension, StringComparer.Ordinal))
        {
            throw new FormatException("include extension " + JsJsonText.Quote(extension) + " is not supported");
        }

        var canonical = Path.GetFullPath(filename);
        if (ancestors.Contains(canonical))
        {
            throw new FormatException($"include cycle at {filename}");
        }

        object? source;
        string? content = null;
        try
        {
            content = await _files.ReadAllTextAsync(filename, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            // 只有"文件不存在"才走 initial。**存在但读不动必须原样抛**：
            // 把它当成"不存在"会让真正的权限错误伪装成"文件没写"，然后拿 initial 去覆盖真相。
        }

        if (content is null)
        {
            // 缺 `initial` 才是"文件没写"，`initial: null` 是"写了、写了空"——后者往下走会得到
            // "expected a literal entry list"，与上游区分得开（用一个哨兵值，不是 null）。
            if (ReferenceEquals(options.Initial, Absent))
            {
                throw new FileNotFoundException($"include file not found: {filename}", filename);
            }

            source = options.Initial;
        }
        else
        {
            source = ParseContent(content, extension, filename);
        }

        ValidatePatches(options.Patches);
        var children = Compose(source, options.Patches, filename, warn);

        _ = ancestors.Add(canonical);
        try
        {
            await walk(children, Path.GetDirectoryName(filename) ?? baseDirectory).ConfigureAwait(false);
        }
        finally
        {
            _ = ancestors.Remove(canonical);
        }
    }

    /// <summary>把一行的 <c>config</c> 读成 include 的四个字段。</summary>
    /// <param name="config">配置值。</param>
    /// <returns>配置。</returns>
    /// <exception cref="FormatException">不是字面量、或 <c>path</c> 不是字面量字符串。</exception>
    /// <remarks>
    /// <para>
    /// <b>两种输入都收：字面量映射，或已经成形的 <see cref="EntryFileTreeOptions"/>。</b>
    /// 上游只有前者（它的 <c>config</c> 从 YAML 里读出来就是结构化对象）。本仓的 YAML 读完是
    /// "字典的列表"（<c>C060</c> 那条前端还没落地），所以这里必须能读字典；而启动路径上
    /// 若已经有一份 <see cref="EntryFileTreeOptions"/>，就没有理由再拆开重拼一遍。
    /// </para>
    /// <para>
    /// <b>三句话与上游逐字一致，因为它们是用户可见的诊断</b>（<c>--dump-config-schema</c> 会打印）：
    /// 表达式写成配置时上游说的是 <c>config expressions are not evaluated</c>，而不是类型名。
    /// </para>
    /// <para>
    /// <b>认不出的键静默丢弃（<c>C061</c> 同族）。</b> 这里的消费者只有 <c>path</c> / <c>initial</c> /
    /// <c>patches</c>，<c>enableLogs</c> 与"打开日志"有关、与"声明了什么"无关。
    /// </para>
    /// </remarks>
    private static IncludeConfig ParseConfig(object? config) => config switch
    {
        null => throw new FormatException("include config is missing"),
        EntryFileTreeOptions options => new IncludeConfig(options.Path, options.Initial ?? Absent, options.Patches),
        IReadOnlyDictionary<string, object?> map => FromMapping(map),
        _ => throw new FormatException("include config must be literal; config expressions are not evaluated"),
    };

    /// <summary>从字面量映射里读三个字段。</summary>
    /// <param name="map">那一行（或它的补丁）。</param>
    /// <returns>配置。</returns>
    /// <exception cref="FormatException"><c>path</c> 不是字面量字符串。</exception>
    private static IncludeConfig FromMapping(IReadOnlyDictionary<string, object?> map)
    {
        if (!map.TryGetValue("path", out var path) || path is not string literal)
        {
            throw new FormatException("include path must be literal; config expressions are not evaluated");
        }

        return new IncludeConfig(
            literal,
            map.TryGetValue("initial", out var initial) ? initial : Absent,
            map.TryGetValue("patches", out var patches) ? patches : null);
    }

    /// <summary>把 <paramref name="path"/> 按 <paramref name="baseDirectory"/> 求绝对路径。</summary>
    /// <param name="baseDirectory">基目录。</param>
    /// <param name="path">配置里写的路径。</param>
    /// <returns>绝对路径。</returns>
    /// <remarks>
    /// <b>用 <see cref="Path.GetFullPath(string, string)"/>，不用 <see cref="Path.Join(string, string)"/>。</b>
    /// 后者<b>不处理"第二个参数是绝对路径"</b>（给 <c>E:\a\E:\c</c>），而配置里的 include 路径
    /// 完全可以是绝对的。
    /// </remarks>
    private static string Resolve(string baseDirectory, string path) =>
        Path.GetFullPath(path, Path.GetFullPath(baseDirectory));

    /// <summary>按后缀解析文件正文。</summary>
    /// <param name="content">正文。</param>
    /// <param name="extension">后缀（已校验）。</param>
    /// <param name="filename">文件名（只进诊断）。</param>
    /// <returns>解析出来的数据。</returns>
    /// <exception cref="FormatException">正文不是合法的 JSON / YAML。</exception>
    /// <remarks>
    /// <b>解析器的原话不许进诊断。</b> 上游注释写明理由：解析器的消息会引用配置里的值
    /// （<c>cannot parse 'PRIVATE_CONFIG_SECRET'</c>），而诊断会被打印、被日志收走。
    /// 上游为此只保留"文件 ＋ 行列"，本仓没有可靠的行列（<c>C227</c>），于是连行列也一起丢掉。
    /// </remarks>
    private static object? ParseContent(string content, string extension, string filename)
    {
        try
        {
            return extension == ".json" ? JsonConfig.Load(content) : YamlConfig.Load(content);
        }
        catch (Exception error) when (error is FormatException or System.Text.Json.JsonException)
        {
            var format = extension == ".json" ? "JSON" : "YAML";
            throw new FormatException($"invalid {format} include {filename}", error);
        }
    }

    /// <summary>拦掉"不是字面量"的补丁（上游 <c>includePatches</c>）。</summary>
    /// <param name="patches">配置里的 <c>patches</c>（可能为空）。</param>
    /// <exception cref="FormatException">形状不对，或结构里含未求值的表达式。</exception>
    /// <remarks>
    /// <para>
    /// <b>这一趟只拦"字面量"，不管"行长得对不对"。</b> 上游的 <c>includePatches</c> 也是这么切的：
    /// 它只看列表与映射的形状，以及 <c>id</c>/<c>name</c>/<c>group</c> 的字面量性；
    /// 元素内容读不出来是后面 <c>applyEntryPatches</c> 的事，那时报的是另一句话。
    /// 两趟分开，是因为用户能看懂"你写了个表达式"而不明白"这棵树看不见了"。
    /// </para>
    /// <para>
    /// <b>先拦表达式，再交给 <see cref="PatchDocument"/>。</b> 顺序不能反：那边的报告里
    /// 有键名与值，而表达式源里可能写着用户的秘密（上游的用例名就叫
    /// <c>without printing its expression</c>）。拦在最外层，那串源就一个字都进不了诊断。
    /// </para>
    /// </remarks>
    private static void ValidatePatches(object? patches)
    {
        switch (patches)
        {
            case null:
            case IReadOnlyList<PatchOptions>:
                return;
            case IReadOnlyList<object?> rows:
                foreach (var row in rows)
                {
                    if (row is not IReadOnlyDictionary<string, object?> patch)
                    {
                        throw new FormatException(
                            "include patches must be literal mappings; config expressions are not evaluated");
                    }

                    ValidateMetadata(patch);
                    if (patch.TryGetValue("insert", out var insert) && insert is not null)
                    {
                        ValidateEntryList(insert);
                    }
                }

                return;
            default:
                throw new FormatException(
                    "include patches must be a literal patch list; config expressions are not evaluated");
        }
    }

    /// <summary>一条补丁 / 插入行的元数据必须是字面量。</summary>
    /// <param name="row">那一行。</param>
    /// <exception cref="FormatException">字段不是字面量。</exception>
    /// <remarks>
    /// <b>三句话与上游逐字一致</b>（<c>id must be a literal string</c> 等）。它们与
    /// <see cref="EntryDocument"/> 的严格读法是同一件事的两种入口：那边靠类型，这边靠检查——
    /// 因为补丁里的行从来没进过 <see cref="EntryOptions"/>。
    /// </remarks>
    private static void ValidateMetadata(IReadOnlyDictionary<string, object?> row)
    {
        foreach (var key in MetadataKeys)
        {
            if (row.TryGetValue(key, out var value) && value is not null && value is not string)
            {
                throw new FormatException($"{key} must be a literal string");
            }
        }

        if (row.TryGetValue("group", out var group) && group is not null && group is not bool)
        {
            throw new FormatException("group must be a literal boolean or null");
        }
    }

    /// <summary>一个 <c>insert</c> 必须是字面量的行数组。</summary>
    /// <param name="value">那个值。</param>
    /// <exception cref="FormatException">不是数组，或元素不是行。</exception>
    /// <remarks>
    /// <b>这里比上游严格一格（<c>C227</c>）。</b> 上游只查"是不是数组"，元素形状留给后面的
    /// <c>walk</c> 逐行报——因为它的行是结构化类型，畸形元素照样能塞进列表。本仓的
    /// <see cref="PatchOptions.Insert"/> 是强类型列表，塞不进去，于是只能在门口拒。
    /// 后果：上游"插到不存在的 id 上、于是畸形元素根本没被看过"那种情形，本仓会报错而不是跳过。
    /// </remarks>
    private static void ValidateEntryList(object insert)
    {
        if (insert is not IReadOnlyList<object?> rows)
        {
            throw new FormatException("expected a literal entry list; config expressions are not evaluated");
        }

        foreach (var row in rows)
        {
            // 元素不是映射时**不在这里拒**：上游此时也不看（它只看数组性），
            // 那个元素要到 `applyEntryPatches` 建索引时才炸，报的是"子声明不可用"。
            if (row is IReadOnlyDictionary<string, object?> item)
            {
                ValidateMetadata(item);
            }
        }
    }

    /// <summary>把源数据读成行并应用补丁。</summary>
    /// <param name="source">文件正文解析出来的数据（或 <c>initial</c>）。</param>
    /// <param name="patches">补丁。</param>
    /// <param name="filename">include 文件（只进诊断）。</param>
    /// <param name="warn">告警去处。</param>
    /// <returns>子行。</returns>
    /// <exception cref="FormatException">不是数组，或补丁合成失败。</exception>
    /// <remarks>
    /// <b>合成失败要包成一句"子声明不可用"。</b> 上游用 <c>{ cause: error }</c> 把底层错留在
    /// <c>cause</c> 里而只打印外层：真正的错（某条补丁打到畸形行）对用户没有可操作性，
    /// 而"这棵树看不见了"有。本仓照做，底层错进 <see cref="Exception.InnerException"/>。
    /// </remarks>
    private static IReadOnlyList<EntryOptions> Compose(
        object? source,
        object? patches,
        string filename,
        Action<string>? warn)
    {
        if (source is not IReadOnlyList<object?> rows)
        {
            throw new FormatException("expected a literal entry list; config expressions are not evaluated");
        }

        try
        {
            var data = EntryDocument.TryRows(rows)
                ?? throw new FormatException("entry rows must be literal mappings");

            // 补丁的**读法**也在这道闸门里：上游的补丁在 YAML 读完就已经是结构化的，
            // 本仓要现读一遍（`PatchDocument.FromData`），而它读不动的原因（某个插入元素不是行）
            // 在上游那边同样是"合成时炸"，报的是同一句话。
            var resolved = patches switch
            {
                IReadOnlyList<PatchOptions> typed => typed,
                IReadOnlyList<object?> raw => PatchDocument.FromData(raw, filename),
                _ => (IReadOnlyList<PatchOptions>)[],
            };

            return EntryPatcher.Apply(data, resolved, warn is null ? null : warning => warn(warning.ToString()));
        }
        catch (Exception error) when (error is FormatException or ArgumentException or InvalidOperationException)
        {
            throw new FormatException(
                $"include patches could not be composed for {filename}; child declarations are unavailable",
                error);
        }
    }

    /// <summary>一条 include 行的三个字段（<c>enableLogs</c> 与收集无关，不进来）。</summary>
    /// <param name="Path">文件路径（还没解析）。</param>
    /// <param name="Initial">文件缺席时用的行；<see cref="Absent"/> 表示没写。</param>
    /// <param name="Patches">补丁（原始数据或已成形列表，两种形态都可能在）。</param>
    private sealed record IncludeConfig(string Path, object? Initial, object? Patches);
}
