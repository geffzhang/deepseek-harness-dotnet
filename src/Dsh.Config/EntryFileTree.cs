namespace Dsh.Config;

using Dsh.Cordis;
using Dsh.Infra;
using Dsh.Loader;

/// <summary>
/// 一棵由 YAML / JSON 文件承载的配置树（上游 <c>vendor/include</c> 的 <c>class Include</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>它补的是 <see cref="EntryTree.Write"/> 那个空实现。</b> 上游的 <c>Loader</c> 是内存树，
/// <c>write()</c> 什么都不做——于是"配置改动落盘"这件事在 dsh 里全靠这个类。
/// 本仓照抄这个分工：<see cref="Loader"/> 不碰文件系统，文件系统只出现在这里。
/// </para>
/// <para>
/// <b>三件容易做错、做错了也不报错的事</b>：
/// </para>
/// <list type="number">
/// <item><description><b>写必须是原子的。</b> 配置文件正被外部持续编辑，直接覆盖的窗口里任何一次
/// 读取（包括自己的热重载）都会读到半份配置，而半份配置大概率还能解析——
/// 于是"用残缺的树跑起来"不会有任何提示。先写 <c>.tmp</c> 再 rename。</description></item>
/// <item><description><b>读失败不能把进程带走。</b> 热重载一个正在跑的应用，遇到半截文件是常态：
/// 记一条告警、保留上一次读成功的那棵树，继续跑。只有<b>首次</b>加载失败才是致命的。</description></item>
/// <item><description><b>"内容没变"要按原文比。</b> 用解析后的结构比会把"注释改了""键序换了"
/// 当成没变，那些改动本来就不该触发重载——但反过来，把"内容变了但结构等价"当成变了，
/// 会让每次保存都重启所有插件。上游比的是原文，这里也比原文。</description></item>
/// </list>
/// <para>
/// <b>它是"树载体"（<see cref="EntryGroup"/> 的 <c>cordis.group</c> 标记）。</b>
/// 它的 config 里装的是别人的配置行，那些行里的 <c>!!js</c> 属于那些行自己的 fiber。
/// 上游为此让 <c>internal/config</c> 的插值跳过树载体——本仓没有这条钩子（<c>C059</c>），
/// 于是这件事恰好不需要做。写在这儿的理由是：将来补 <c>C059</c> 时，这条不能忘。
/// </para>
/// </remarks>
public sealed class EntryFileTree : EntryTree
{
    /// <summary>配置里用的插件名（上游 <c>default export</c> 的名字）。</summary>
    public const string PluginName = "cordis:include";

    /// <summary>写失败时的重试次数（上游 <c>WRITE_RETRY_LIMIT = 10</c>）。</summary>
    public const int WriteRetryLimit = 10;

    /// <summary>重试退避的基准间隔（上游 <c>WRITE_RETRY_DELAY_MS = 50</c>，线性增长）。</summary>
    public static readonly TimeSpan WriteRetryDelay = TimeSpan.FromMilliseconds(50);

    private readonly IFileSystem _files;
    private readonly IClock _clock;
    private readonly EntryFileTreeOptions _options;
    private readonly EntryFileFormat _format;

    private readonly Lock _gate = new();
    private EntryOptions[]? _pending;
    private bool _flushing;

    private string? _content;
    private IReadOnlyList<EntryOptions>? _data;

    /// <summary>创建一棵文件树。</summary>
    /// <param name="ctx">宿主上下文。</param>
    /// <param name="plugins">插件解析器。</param>
    /// <param name="files">文件系统。</param>
    /// <param name="clock">时钟（重试退避用）。</param>
    /// <param name="options">配置。</param>
    /// <exception cref="ArgumentException">扩展名不是 <c>.json</c> / <c>.yaml</c> / <c>.yml</c>。</exception>
    public EntryFileTree(
        Context ctx,
        IPluginSource plugins,
        IFileSystem files,
        IClock clock,
        EntryFileTreeOptions options)
        : base(ctx, plugins)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(options);

        _files = files;
        _clock = clock;
        _options = options;

        // 上游：`enableLogs = config.enableLogs ?? ctx.fiber.entry?.parent.tree.enableLogs ?? false`
        // 也就是"没写就继承父树"。继承不了就关着——日志默认关是刻意的（见 EntryTree.EnableLogs）。
        EnableLogs = options.EnableLogs ?? OwnerEnableLogs(ctx) ?? false;

        FileName = ResolveFileName(ctx.BaseUrl, options.Path);

        var extension = System.IO.Path.GetExtension(FileName);
        _format = extension switch
        {
            ".json" => EntryFileFormat.Json,
            ".yaml" or ".yml" => EntryFileFormat.Yaml,
            // 上游：`throw new Error('extension "' + ext + '" not supported')`
            _ => throw new ArgumentException($"extension \"{extension}\" not supported", nameof(options)),
        };

        // 本树下面的相对路径以"配置文件所在目录"为基址。
        // 少了这一步，配置里写的相对别名全部按宿主目录解析——错得静默，且只在嵌套时暴露。
        Context.BaseUrl = ToBaseUrl(System.IO.Path.GetDirectoryName(FileName));

        // 非全局注册：只在本 fiber 更新时跑（见 EventService 的注释）。
        // 上游在这里**否决重启**（不调 next）：树自己就是承载者，重启它等于把整棵树拆了重建，
        // 而真正变化的是"配置里那段 patches"，对齐子节点就够了。
        Context.On(LoaderEvents.InternalUpdate, OnInternalUpdate);
    }

    /// <summary>配置文件名的绝对路径。</summary>
    public string FileName { get; }

    /// <summary>配置文件格式。</summary>
    public EntryFileFormat Format => _format;

    /// <summary>文件当前是否可写；不可写时 <see cref="Write"/> 只读不落盘。</summary>
    public bool IsReadOnly { get; private set; }

    /// <summary>这是一棵"树载体"（组 / 包含），它的配置里装的是别人的行。</summary>
    public static bool IsTreeCarrier => true;

    /// <summary>一个可以直接注册进插件表（<c>PluginTable.Register("cordis:include", ...)</c>）的声明。</summary>
    /// <param name="files">文件系统。</param>
    /// <param name="clock">时钟。</param>
    /// <param name="plugins">
    /// 解析<b>本树的子行</b>用的插件源；为空表示用宿主 <c>loader</c> 服务上那张表。
    /// </param>
    /// <returns>插件声明。</returns>
    /// <remarks>
    /// <b><paramref name="plugins"/> 是上游 <c>HostResolvedRootInclude</c> 的那条接缝。</b>
    /// 上游让子类覆盖 <c>import()</c>，于是"这棵树解析子行时用哪张表"变成类级策略；本仓的
    /// <see cref="EntryTree.Plugins"/> 就是那个 <c>import()</c>，所以同一件事在这里是"建树时换一个源"。
    /// <para>
    /// <b>注意作用范围：它是<b>整张内置插件表</b>的一条，不是"根那一行"的属性。</b>
    /// 上游换的是 <c>ctx.loader.builtins.include</c>，子类里没有"我是不是根"的判断，
    /// 所以<b>每一棵</b> include 树（含嵌套的）都按同一个策略解析裸名。
    /// 默认（空）表示取宿主 <c>loader</c> 服务上那张表。
    /// </para>
    /// </remarks>
    public static Plugin Define(IFileSystem files, IClock clock, IPluginSource? plugins = null) =>
        new((ctx, config) => Create(ctx, config, files, clock, plugins), PluginName)
        {
            // 上游 `static readonly [EntryGroup.key] = true`：这个标记是收集层认出"它是载体"的唯一依据。
            // 名字（`cordis:include`）不算依据——一行写成别的名字、解析到同一个声明时，它照样是载体。
            Carrier = TreeCarrier.Include,
        };

    /// <summary>把配置规范成 <see cref="EntryFileTreeOptions"/>。</summary>
    /// <param name="config">配置值。</param>
    /// <returns>配置。</returns>
    /// <exception cref="ArgumentException">配置不是 <see cref="EntryFileTreeOptions"/>。</exception>
    /// <remarks>
    /// <b>只接受已成形的配置对象，不猜键名。</b> 与 <c>Group.ParseConfig</c> 同一条纪律：
    /// 配置文件里的 YAML 到强类型的映射属于配置前端，在运行时猜键名等于把
    /// "配置文件的形状"偷偷定义进运行时，而写回时用的是另一套规则（<c>C060</c>）。
    /// </remarks>
    public static EntryFileTreeOptions ParseConfig(object? config) => config switch
    {
        null => throw new ArgumentException($"{PluginName} requires a configuration object", nameof(config)),
        EntryFileTreeOptions options => options,
        _ => throw new ArgumentException(
            $"{PluginName} expects EntryFileTreeOptions, got {config.GetType().Name}",
            nameof(config)),
    };

    /// <summary>重新读一遍文件；内容变了才对齐子节点。</summary>
    /// <returns>完成。</returns>
    /// <remarks>
    /// <b>失败只告警。</b> 热重载一个正在跑的应用时，遇到"文件正在被写"是常态而不是异常；
    /// 让一次读失败把进程带走，等于把"编辑器保存"变成一种崩溃方式。
    /// 保留上一次读成功的那棵树，用户改完再存一次即可。
    /// </remarks>
    public async Task RefreshAsync()
    {
        try
        {
            if (!await ReadAsync(forced: false).ConfigureAwait(false))
            {
                return;
            }

            await Root.UpdateAsync(ApplyPatches(_data!)).ConfigureAwait(false);
        }
        catch (Exception error) when (error is IOException or FormatException or UnauthorizedAccessException)
        {
            Context.Logger.Log(
                LogLevel.Warning,
                $"config reload at {FileName} failed; keeping the running tree");
            Context.Logger.Log(LogLevel.Warning, error.ToString());
        }
    }

    /// <summary>把排队中的写全部落盘。</summary>
    /// <returns>写完。</returns>
    /// <remarks>
    /// <b>这是"等它写完"的唯一入口。</b> <see cref="Write"/> 是合并调度的：
    /// 同一批同步改动只会产生一次落盘，于是调用方无法从 <see cref="Write"/> 返回时
    /// 判断"写完了没有"。宿主在退出、测试在断言之前，都走这里。
    /// </remarks>
    public async Task FlushAsync()
    {
        while (true)
        {
            EntryOptions[] rows;
            lock (_gate)
            {
                if (_pending is null)
                {
                    return;
                }

                rows = _pending;
                _pending = null;
            }

            await WriteFileAsync(rows).ConfigureAwait(false);
        }
    }

    /// <summary>把当前声明写回文件。</summary>
    /// <remarks>
    /// <b>合并不是优化，是正确性的一部分。</b> 一次配置改动往往连着几次
    /// <see cref="EntryTree.Write"/>（改一行 + 重排 + 写回），逐个落盘会让文件被写十几次，
    /// 每次都触发外部监听者（编辑器、git、用户）。上游用 <c>setTimeout(…, 0)</c>
    /// 把同一批合并成一次；本仓用"pending 槽 + 单飞循环"表达同一件事，
    /// 好处是不依赖定时器，测试里可以显式 <see cref="FlushAsync"/>。
    /// </remarks>
    public override void Write()
    {
        Context.Emit(LoaderEvents.ConfigUpdate);

        lock (_gate)
        {
            _pending = [.. Root.Data];
            if (_flushing)
            {
                return;
            }

            _flushing = true;
        }

        _ = RunFlushLoopAsync();
    }

    /// <summary>卸载：先把挂着的写落盘，再停子节点，再落一次。</summary>
    /// <returns>卸载完成。</returns>
    /// <remarks>
    /// <b>两次 flush 夹着一次 <c>Root.Stop()</c>，顺序是契约。</b> 第一次把"卸载之前就已经挂着的改动"
    /// 写掉（否则它们会随树的销毁一起消失）；第二次收掉 <c>Stop()</c> 期间产生的改动
    /// （节点被标记禁用之类）。把两次压成一次，就会有一批改动永远到不了磁盘。
    /// </remarks>
    public async Task StopAsync()
    {
        try
        {
            await FlushAsync().ConfigureAwait(false);
        }
        finally
        {
            Root.Stop();
            await FlushAsync().ConfigureAwait(false);
        }
    }

    private static Effect Create(
        Context ctx,
        object? config,
        IFileSystem files,
        IClock clock,
        IPluginSource? plugins)
    {
        // 传了覆盖源就不必问上下文要 loader：**这正是根 include 需要的形状**——上游让
        // `HostResolvedRootInclude` 继承 `Include` 并覆盖 `import()`，于是"这棵树用哪张表解析
        // 子行"变成构造参数；本仓把它做成显式参数，而不是让 `EntryFileTree` 认识"宿主基址"。
        var source = plugins ?? ctx.Get<Loader>(Loader.ServiceName, strict: false)?.Plugins
            ?? throw new InvalidOperationException($"{PluginName} requires the loader service");

        var tree = new EntryFileTree(ctx, source, files, clock, ParseConfig(config));

        // 与 Group 同序：先交清理、再干活。加载到一半被卸载时，不然会留下半组建好的子节点。
        return new Effect.DeferredMany(tree.Mount());
    }

    private async IAsyncEnumerable<DisposableFn> Mount()
    {
        try
        {
            await ReadAsync(forced: false).ConfigureAwait(false);
        }
        catch (FileNotFoundException)
        {
            // 只有"文件不存在"才走 initial。**存在但读不动/解析不了必须原样抛**：
            // 把它当成"没有"会导致两个后果——真正的解析错误被伪装成"文件不存在"，
            // 以及接下来用 initial 把用户那份写坏的文件覆盖掉。
            if (_options.Initial is not { } initial)
            {
                throw new FileNotFoundException($"config file not found: {FileName}", FileName);
            }

            await WriteFileAsync([.. initial]).ConfigureAwait(false);
            await ReadAsync(forced: true).ConfigureAwait(false);
        }

        yield return () =>
        {
            // 清理条目必须返回"稍后完成"的那个任务，而不是立刻完成：
            // 否则 fiber 会在写还没落盘时就把这次卸载算成完成。
            return new ValueTask(StopAsync());
        };

        await Root.UpdateAsync(ApplyPatches(_data!)).ConfigureAwait(false);
    }

    private IReadOnlyList<EntryOptions> ApplyPatches(IReadOnlyList<EntryOptions> data) =>
        EntryPatcher.Apply(
            data,
            _options.Patches,
            warning => Context.Logger.Log(LogLevel.Warning, warning.ToString()));

    private async Task<bool> ReadAsync(bool forced)
    {
        if (!_files.FileExists(FileName))
        {
            throw new FileNotFoundException($"config file not found: {FileName}", FileName);
        }

        var content = await _files.ReadAllTextAsync(FileName).ConfigureAwait(false);

        // 比原文而不是比结构：注释和键序的改动不该触发重载，而"结构等价但内容变了"
        // 恰恰是用户真的改了东西（改了引号、改了数字写法）。
        if (!forced && string.Equals(content, _content, StringComparison.Ordinal))
        {
            return false;
        }

        var raw = _format == EntryFileFormat.Json ? JsonConfig.Load(content) : YamlConfig.Load(content);

        // 空文件与写一半的文件都会得到 null / 非数组。这里统一成一个"文件无效"信号，
        // 与上游 TypeError 同义：调用方只需要知道"这一份不能用"。
        var data = EntryDocument.Parse(raw);

        // 只有成功才提交：一次读到一半的编辑回滚成上一次的好内容时，必须能被判成"没变"。
        _content = content;
        _data = data;

        IsReadOnly = !await _files.CanWriteAsync(FileName).ConfigureAwait(false);
        return true;
    }

    private async Task WriteFileAsync(EntryOptions[] rows)
    {
        if (IsReadOnly)
        {
            throw new IOException($"cannot overwrite readonly config: {FileName}");
        }

        var data = EntryDocument.Format(rows);
        var content = _format == EntryFileFormat.Json ? JsonConfig.Dump(data) : YamlConfig.Dump(data);

        var temporary = FileName + ".tmp";
        await _files.WriteAllTextAsync(temporary, content).ConfigureAwait(false);

        for (var retry = 0; ; retry++)
        {
            try
            {
                await _files.ReplaceFileAsync(temporary, FileName).ConfigureAwait(false);
                _content = content;
                return;
            }
            catch (Exception error) when (IsRetryableWriteError(error) && retry < WriteRetryLimit)
            {
                // 线性退避（上游 `(retry + 1) * 50ms`）。用注入的时钟走，
                // 于是"重试了几次、等了多久"在测试里是可断言的，而不是"真的睡了一秒"。
                await _clock.DelayAsync(WriteRetryDelay * (retry + 1)).ConfigureAwait(false);
            }
        }
    }

    private static bool IsRetryableWriteError(Exception error) =>
        error switch
        {
            UnauthorizedAccessException => true,
            IOException io => io is not FileNotFoundException and not DirectoryNotFoundException,
            _ => false,
        };

    private async Task RunFlushLoopAsync()
    {
        while (true)
        {
            EntryOptions[] rows;
            lock (_gate)
            {
                if (_pending is null)
                {
                    _flushing = false;
                    return;
                }

                rows = _pending;
                _pending = null;
            }

            try
            {
                await WriteFileAsync(rows).ConfigureAwait(false);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // 写失败不能把加载器带走：配置树还在跑，用户只是这一次没保存成功。
                // 但必须说出来——不然"改了没生效"会变成一个查不到原因的现象。
                Context.Logger.Log(LogLevel.Warning, $"failed to write config file {FileName}");
                Context.Logger.Log(LogLevel.Warning, error.ToString());
            }
        }
    }

    private object? OnInternalUpdate(object?[] args)
    {
        var next = (Func<object?>)args[^1]!;

        // path 变了是"换了一棵树"：那是重启，交给 fiber。
        if (args[0] is not EntryFileTreeOptions incoming
            || !string.Equals(incoming.Path, _options.Path, StringComparison.Ordinal))
        {
            return next();
        }

        // **刻意不调 next**：这是"否决重启"。树自己就是承载者，重启它等于把整棵树拆掉重建，
        // 而真正变了的只有 patches —— 重新应用一遍再对齐子节点就够了。
        //
        // 同时必须自己记住新配置：上游注释点明 `Fiber.update` 只在 next() 之后才赋值
        // `this.config`，不自己存的话下一次 refresh 会拿旧的 patches 再应用一遍。
        var tree = this;
        _ = tree.ReapplyPatchesAsync(incoming);
        return null;
    }

    private async Task ReapplyPatchesAsync(EntryFileTreeOptions incoming)
    {
        try
        {
            var patched = EntryPatcher.Apply(
                _data!,
                incoming.Patches,
                warning => Context.Logger.Log(LogLevel.Warning, warning.ToString()));

            await Root.UpdateAsync(patched).ConfigureAwait(false);
        }
        catch (Exception error) when (error is IOException or FormatException or UnauthorizedAccessException)
        {
            Context.Logger.Log(LogLevel.Warning, $"config update at {FileName} failed");
            Context.Logger.Log(Level(error), error.ToString());
        }

        static LogLevel Level(Exception _) => LogLevel.Warning;
    }

    private static string ResolveFileName(string? baseUrl, string path)
    {
        if (System.IO.Path.IsPathRooted(path))
        {
            return System.IO.Path.GetFullPath(path);
        }

        if (string.IsNullOrEmpty(baseUrl))
        {
            throw new InvalidOperationException(
                $"cannot resolve relative config path \"{path}\": the context has no baseUrl");
        }

        // 基址是 URL 时按 URL 规则拼（上游 `new URL(path, ctx.baseUrl)`）；
        // 是普通目录时按路径规则拼。两种都接受，因为宿主可能只给一个目录。
        if (Uri.TryCreate(baseUrl, UriKind.Absolute, out var baseUri) && baseUri.IsFile)
        {
            return System.IO.Path.GetFullPath(new Uri(baseUri, path).LocalPath);
        }

        return System.IO.Path.GetFullPath(System.IO.Path.Combine(baseUrl, path));
    }

    /// <summary>把一个目录变成 <c>baseUrl</c>（上游 <c>pathToFileURL(dir).href + '/'</c>）。</summary>
    /// <param name="directory">目录；为空表示当前目录。</param>
    /// <returns>以分隔符结尾的 file URL。</returns>
    /// <remarks>
    /// <b>尾分隔符不是装饰。</b> <see cref="Context.BaseUrl"/> 既是 <see cref="ResolveFileName"/> 的基址，
    /// 也是根 include 算准入 <c>parentUrl</c> 时用的那个值：少了它，<c>new Uri(base, "a.yml")</c>
    /// 会把最后一段当文件名替换掉（<c>E:\a\b</c> ＋ <c>a.yml</c> 给 <c>E:\a\a.yml</c>）。
    /// 上游那句 <c>+ '/'</c> 就是这个意思，所以两边都用同一个函数算、不各写一份。
    /// </remarks>
    internal static string ToBaseUrl(string? directory)
    {
        var full = System.IO.Path.GetFullPath(directory ?? ".");
        var separator = System.IO.Path.DirectorySeparatorChar;
        return new Uri(full.EndsWith(separator) ? full : full + separator).AbsoluteUri;
    }
}

/// <summary>配置文件格式。</summary>
public enum EntryFileFormat
{
    /// <summary>JSON。</summary>
    Json,

    /// <summary>YAML。</summary>
    Yaml,
}

/// <summary>文件树的配置（上游 <c>Include.Config</c>）。</summary>
public sealed record EntryFileTreeOptions
{
    /// <summary>YAML 或 JSON 路径；相对路径按上下文的 <see cref="Context.BaseUrl"/> 解析。</summary>
    public required string Path { get; init; }

    /// <summary>文件不存在时先写进去的初始内容。</summary>
    /// <remarks>
    /// <b>只在文件真的不存在时用。</b> 文件存在但读不动时绝不能拿它覆盖——
    /// 那会把用户那份写坏的文件变成"一个空树"，而用户以为自己的配置没了。
    /// </remarks>
    public IReadOnlyList<EntryOptions>? Initial { get; init; }

    /// <summary>读完之后再应用的补丁（运行时覆盖层）。</summary>
    public IReadOnlyList<PatchOptions>? Patches { get; init; }

    /// <summary>是否为这棵树打开加载/卸载日志；为空表示继承父树。</summary>
    public bool? EnableLogs { get; init; }
}
