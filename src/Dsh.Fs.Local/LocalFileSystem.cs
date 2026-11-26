namespace Dsh.Fs.Local;

using System.Text;

using Dsh.Cordis;
using Dsh.Infra;

/// <summary>本地后端的部署配置（上游 <c>LocalFileSystem.Config</c>）。</summary>
/// <param name="Cwd">相对路径的基准目录；缺省为进程当前目录。</param>
/// <param name="DiffBasisMaxBytes">
/// 覆盖差异基线每一侧的**独占** UTF-8 字节上限；缺省 10 MiB，上限取运行时可分配/解码的最大值。
/// </param>
/// <remarks>
/// <b><see cref="Cwd"/> 是"解析默认值"，不是"围栏"。</b> 上游注释写得很直白：
/// *"a resolution default, NOT a containment boundary"*。想要围栏得换更严的后端或上
/// <c>tools/execute</c> 权限插件——把 <c>cwd</c> 当沙箱是这一类实现最常见的越界读来源。
/// </remarks>
public sealed record LocalFileSystemConfig(string? Cwd = null, long? DiffBasisMaxBytes = null);

/// <summary>
/// 宿主文件系统的 <c>ctx.fs</c> 实现（上游 <c>packages/fs/fs-local/src/index.ts</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>目标身份由 realpath 派生，于是别名共享同一份过期守卫</b>；写穿符号链接时改的是**真目标**
/// 而不是替换那个链接（上游包注释的两句话，也是本类全部分支的由来）。
/// </para>
/// <para>
/// <b>它是"接线"而不是"实现"。</b> 读/写/列的语义都在
/// <see cref="LocalFsio"/>／<see cref="LocalFsRead"/>／<see cref="LocalFsReadBytes"/>／
/// <see cref="LocalFsList"/>／<see cref="LocalFsWrite"/>／<see cref="LiteralEdit"/> 里
/// （§470–§474 落的，1665 行、71 条判据）；本类只负责把 <see cref="FileSystem"/> 的十三个
/// 方法接到它们身上，外加三件只有"服务"这一层才有的事：<b>逐目标的 FIFO 锁</b>、
/// <b>写意图/版本守卫的前置判定</b>、<b>配置校验</b>。
/// </para>
/// <para>
/// <b>⚠️ 逐目标锁不是性能优化，是正确性。</b> 上游注释：把"读→比守卫→写"这段窗口串起来，
/// 并发写/编辑才是确定有序的（一个赢，其余看到新版本被判过期）。没有它，两个并发
/// <c>writeText</c> 可能都通过守卫、都写成功，而"后写覆盖先写"这件事没有任何记录。
/// </para>
/// </remarks>
public sealed class LocalFileSystem : FileSystem
{
    /// <summary>覆盖差异基线的默认上限（上游 <c>DEFAULT_DIFF_BASIS_MAX_BYTES</c>，10 MiB）。</summary>
    public const long DefaultDiffBasisMaxBytes = 10 * 1024 * 1024;

    /// <summary>插件的装载声明（上游这个包默认导出的类本身就是插件）。</summary>
    public static readonly Plugin Plugin = new(
        static (ctx, config) =>
        {
            _ = new LocalFileSystem(ctx, ParseConfig(config));
            return Effect.None.Instance;
        },
        PluginName);

    /// <summary>插件名（上游的包名）。</summary>
    public const string PluginName = "fs-local";

    /// <summary>每个目标键一条 FIFO 尾巴：串行化"读→比守卫→写"。</summary>
    private readonly Dictionary<string, Task> _locks = new(StringComparer.Ordinal);

    /// <summary>装载一个本地后端。</summary>
    /// <param name="ctx">装载上下文（服务注册落在这个 fiber 上）。</param>
    /// <param name="config">已校验的配置。</param>
    /// <exception cref="InvalidOperationException">本作用域已有 <c>fs</c> 服务，或配置非法。</exception>
    public LocalFileSystem(Context ctx, LocalFileSystemConfig config)
        : base(ctx)
    {
        ArgumentNullException.ThrowIfNull(config);

        Config = ResolveConfig(config);
        Internals = new FsWriteInternals();
    }

    /// <summary>校验并归一配置（上游构造期的那三条判定）。</summary>
    /// <param name="config">原始配置。</param>
    /// <returns>归一后的配置。</returns>
    /// <exception cref="InvalidOperationException">上限不是正整数，或超出可分配范围。</exception>
    /// <remarks>
    /// <b>在校验这件事上 fail-loud，因为上游就是 fail-loud。</b> 一个
    /// <c>diffBasisMaxBytes: 0</c> 的部署会让每次覆盖都拿不到差异基线，而症状是
    /// "工具输出里没有差异"——离配置点很远。小数与超范围同理。
    /// </remarks>
    private static LocalFileSystemConfig ResolveConfig(LocalFileSystemConfig config)
    {
        var cwd = config.Cwd ?? Directory.GetCurrentDirectory();
        if (string.IsNullOrEmpty(cwd))
        {
            throw new InvalidOperationException("fs-local: cwd must be a non-empty string");
        }

        var limit = config.DiffBasisMaxBytes ?? DefaultDiffBasisMaxBytes;
        if (limit <= 0 || limit > int.MaxValue)
        {
            throw new InvalidOperationException(
                $"fs-local: diffBasisMaxBytes must be a positive safe integer no greater than {int.MaxValue}");
        }

        return new LocalFileSystemConfig(cwd, limit);
    }

    /// <summary>把插件配置对象读成 <see cref="LocalFileSystemConfig"/>。</summary>
    /// <param name="config">插件装载时给的配置（可以是字典、记录或 <see langword="null"/>）。</param>
    /// <returns>配置。</returns>
    private static LocalFileSystemConfig ParseConfig(object? config) => config switch
    {
        null => new LocalFileSystemConfig(),
        LocalFileSystemConfig typed => typed,
        IDictionary<string, object?> map => new LocalFileSystemConfig(
            map.TryGetValue("cwd", out var cwd) ? cwd as string : null,
            map.TryGetValue("diffBasisMaxBytes", out var limit) && limit is not null
                ? Convert.ToInt64(limit, System.Globalization.CultureInfo.InvariantCulture)
                : null),
        _ => throw new InvalidOperationException("fs-local: unrecognized configuration object"),
    };

    /// <summary>已归一的配置（上游 <c>readonly config</c>）。</summary>
    public LocalFileSystemConfig Config { get; }

    /// <summary>原子写的可替换边界（上游 <c>internals</c>；判据用它驱动"替换失败"等分支）。</summary>
    public FsWriteInternals Internals { get; init; }

    /// <summary>在目标键的独占窗口里跑 <paramref name="operation"/>（FIFO）。</summary>
    /// <param name="targetKey">目标键。</param>
    /// <param name="operation">要跑的操作。</param>
    /// <returns>操作结果。</returns>
    /// <remarks>
    /// <b>链上留的是"吞掉结果与异常"的尾巴。</b> 每个等待者只关心"前一个结束了"，
    /// 前一个成功还是失败与它无关；把异常带下去会让一次失败毒化这一目标的所有后续操作。
    /// 尾部摘除要判"还是不是我那根尾巴"——否则并发下会把别人排的队删掉。
    /// </remarks>
    private async Task<T> WithLockAsync<T>(string targetKey, Func<Task<T>> operation)
    {
        Task prior;
        lock (_locks)
        {
            prior = _locks.TryGetValue(targetKey, out var existing) ? existing : Task.CompletedTask;
        }

        var run = prior.ContinueWith(
            static (_, state) => ((Func<Task<T>>)state!)(),
            operation,
            CancellationToken.None,
            TaskContinuationOptions.None,
            TaskScheduler.Default).Unwrap();

        var tail = run.ContinueWith(
            static _ => { },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);

        lock (_locks)
        {
            _locks[targetKey] = tail;
        }

        try
        {
            return await run.ConfigureAwait(false);
        }
        finally
        {
            lock (_locks)
            {
                if (_locks.TryGetValue(targetKey, out var current) && ReferenceEquals(current, tail))
                {
                    _ = _locks.Remove(targetKey);
                }
            }
        }
    }

    // ── 观察 ─────────────────────────────────────────────────────────────────

    /// <inheritdoc />
    /// <remarks>
    /// <b>目录目标观察它的直接子项；文件目标观察它所在目录、但只在**它自己**变化时回调。</b>
    /// 这是上游用 chokidar 的 <c>ignored</c>＋<c>resolve(entry) === path</c> 表达的那两格：
    /// 文件目标的兄弟文件变了不该惊动它，而目录目标任何一个子项变了都该惊动。
    /// </remarks>
    public override Task<Func<Task>> WatchAsync(
        FsTarget target,
        Action<Exception?> changed,
        AbortSignal signal)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(changed);
        ArgumentNullException.ThrowIfNull(signal);

        signal.ThrowIfAborted();

        var path = Path.GetFullPath(ProcessPath(target));
        var isDirectory = StatAsync(target, signal).GetAwaiter().GetResult()?.Type == FsEntryType.Directory;
        signal.ThrowIfAborted();

        var root = isDirectory ? path : Path.GetDirectoryName(path)!;
        var watcher = new FileSystemWatcher(root)
        {
            IncludeSubdirectories = false,
            NotifyFilter = NotifyFilters.FileName
                | NotifyFilters.DirectoryName
                | NotifyFilters.LastWrite
                | NotifyFilters.Size,
        };

        void Report(string entry)
        {
            if (isDirectory || string.Equals(Path.GetFullPath(entry), path, StringComparison.Ordinal))
            {
                changed(null);
            }
        }

        watcher.Created += (_, e) => Report(e.FullPath);
        watcher.Changed += (_, e) => Report(e.FullPath);
        watcher.Deleted += (_, e) => Report(e.FullPath);
        watcher.Renamed += (_, e) => Report(e.FullPath);
        watcher.Error += (_, e) => changed(e.GetException());

        try
        {
            watcher.EnableRaisingEvents = true;
        }
        catch (Exception error)
        {
            watcher.Dispose();
            return Task.FromException<Func<Task>>(error);
        }

        return Task.FromResult<Func<Task>>(() =>
        {
            watcher.EnableRaisingEvents = false;
            watcher.Dispose();
            return Task.CompletedTask;
        });
    }

    // ── 身份与投影 ───────────────────────────────────────────────────────────

    /// <inheritdoc />
    public override async Task<FsTarget> ResolveAsync(string path, FsResolveOptions? opts = null)
    {
        var signal = opts?.Signal;
        if (signal is { IsAborted: true })
        {
            throw new FsError("resolve aborted", FsErrorCodes.Aborted);
        }

        var local = await LocalFsio.ResolveLocalTargetAsync(opts?.Cwd ?? Config.Cwd!, path)
            .ConfigureAwait(false);

        if (signal is { IsAborted: true })
        {
            throw new FsError("resolve aborted", FsErrorCodes.Aborted);
        }

        return new FsTarget(local.TargetKey, local.DisplayPath);
    }

    /// <inheritdoc />
    /// <remarks><b>目标键就是 realpath</b>，所以"进程路径"与"身份"在这里恰好同串。</remarks>
    public override string ProcessPath(FsTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        return target.TargetKey.Value;
    }

    /// <inheritdoc />
    /// <remarks>
    /// <b>只有绝对路径能映射。</b> 返回 <see langword="null"/> 与"原样返回"必须区分开：
    /// 后者会让调用方以为沙箱里的进程能打开一个相对路径。
    /// </remarks>
    public override string? ProcessPathFromHostPath(string hostPath)
    {
        ArgumentNullException.ThrowIfNull(hostPath);
        return Path.IsPathRooted(hostPath) ? Path.GetFullPath(hostPath) : null;
    }

    /// <inheritdoc />
    public override string FileUrl(FsTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        return new Uri(Path.GetFullPath(ProcessPath(target))).AbsoluteUri;
    }

    /// <inheritdoc />
    /// <remarks>
    /// <b>用相对关系判包含，不用字符串前缀。</b> 裸前缀会让 <c>/a/b</c> 包含 <c>/a/bc</c>；
    /// 而 <c>".."</c> 与"绝对路径"这两种相对结果都要判为"不在里面"（上游同一条三段式）。
    /// </remarks>
    public override bool Contains(FsTarget parent, FsTarget child)
    {
        ArgumentNullException.ThrowIfNull(parent);
        ArgumentNullException.ThrowIfNull(child);

        var relative = Path.GetRelativePath(ProcessPath(parent), ProcessPath(child));
        return relative.Length == 0
            ? true
            : relative != ".."
              && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
              && !Path.IsPathRooted(relative);
    }

    // ── 元数据 ───────────────────────────────────────────────────────────────

    /// <inheritdoc />
    public override async Task<FsInfo?> StatAsync(FsTarget target, AbortSignal? signal = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        signal?.ThrowIfAborted();

        var info = LocalFsio.Probe(target.TargetKey.Value);
        signal?.ThrowIfAborted();

        return info is null ? null : new FsInfo(info.Version, info.Type, info.Size);
    }

    /// <inheritdoc />
    public override async Task<FsPathInfo?> LstatAsync(
        string path,
        FsLstatOptions? opts = null,
        AbortSignal? signal = null)
    {
        ArgumentNullException.ThrowIfNull(path);
        signal?.ThrowIfAborted();

        // ⚠️ 空路径是**非法的**（不是"缺席"）：上游在这里报 FS_NOT_FOUND，
        //    因为一个空路径从来不是"文件不在"，而是调用方没给路径。
        if (path.Trim().Length == 0)
        {
            throw new FsError("file_path must be a non-empty string", FsErrorCodes.NotFound);
        }

        var info = LocalFsio.ProbeNoFollow(LocalFsio.LocalDisplayPath(opts?.Cwd ?? Config.Cwd!, path));
        signal?.ThrowIfAborted();

        return info is null ? null : new FsPathInfo(info.Version, info.Type, info.Size);
    }

    // ── 读 ───────────────────────────────────────────────────────────────────

    /// <inheritdoc />
    public override Task<string> ReadTextAsync(FsTarget target, AbortSignal? signal = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        return LocalFsRead.ReadWholeTextAsync(AsLocal(target), signal?.Token ?? default);
    }

    /// <inheritdoc />
    public override Task<IAsyncEnumerable<string>> StreamTextAsync(FsTarget target, AbortSignal? signal = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        return Task.FromResult(
            LocalFsRead.StreamWholeTextAsync(AsLocal(target), signal?.Token ?? default));
    }

    /// <inheritdoc />
    public override Task<byte[]> ReadBytesAsync(FsTarget target, AbortSignal? signal, long maxBytes)
    {
        ArgumentNullException.ThrowIfNull(target);
        return LocalFsReadBytes.ReadWholeBytesAsync(AsLocal(target), signal?.Token ?? default, maxBytes);
    }

    /// <inheritdoc />
    public override Task<byte[]> ReadByteRangeAsync(
        FsTarget target,
        FsByteRange range,
        AbortSignal? signal = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(range);
        return LocalFsReadBytes.ReadByteWindowAsync(
            AsLocal(target), range.Offset, range.Length, signal?.Token ?? default);
    }

    /// <inheritdoc />
    public override Task<IReadOnlyList<FsDirEntry>> ListDirAsync(
        FsTarget target,
        AbortSignal? signal = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        return Task.FromResult(
            LocalFsList.ListDirectory(AsLocal(target), signal?.Token ?? default));
    }

    // ── 写 ───────────────────────────────────────────────────────────────────

    /// <inheritdoc />
    public override Task<FsWriteOutcome> WriteTextAsync(
        FsTarget target,
        string content,
        FsWriteIntent? expected = null,
        AbortSignal? signal = null,
        Sandbox.SandboxExecutionPolicy? sandboxPolicy = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(content);
        _ = sandboxPolicy; // 裸后端不围栏（沙箱后端才读它）

        var token = signal?.Token ?? default;
        return WithLockAsync(target.TargetKey.Value, async () =>
        {
            var existing = LocalFsio.Probe(target.TargetKey.Value);
            if (existing is not null && existing.Type != FsEntryType.File)
            {
                throw new FsError(
                    $"cannot write \"{target.DisplayPath}\": not a regular file",
                    FsErrorCodes.NotRegularFile);
            }

            // ⚠️ 这里只判 `replaceIfVersion`。**`createIfAbsent` 不在这里判。**
            //    "已存在就拒"归下层的受保护创建（`LocalFsWrite` 的硬链接发布路径）：
            //    它同样报 `FS_NOT_OBSERVED`、同样用上游那句 "without reading it first"。
            //    上下两层各写一遍的后果是**判据分不清是谁在守**——§664 实测：把这里整段删掉，
            //    T2302 照样绿，因为下层自己就拒了。所以重复的那份删掉，只留一层的真相。
            if (expected is FsWriteIntent.ReplaceIfVersion replace)
            {
                // 守卫先判"还在不在"再判"版本对不对"：两格都报 FS_STALE_VERSION，但理由不同。
                if (existing is null)
                {
                    throw new FsError(
                        $"cannot write \"{target.DisplayPath}\": file no longer exists",
                        FsErrorCodes.StaleVersion);
                }

                if (!existing.Version.Equals(replace.Version))
                {
                    throw new FsError(
                        $"cannot write \"{target.DisplayPath}\": file changed since it was read",
                        FsErrorCodes.StaleVersion);
                }
            }

            // ⚠️ 差异基线是**展示用**的：两侧任一达到上限就放弃它（before: null），
            //    写入照常成功。让它失败等于"因为拿不到差异所以不许写"。
            var diffable = existing is not null
                && Encoding.UTF8.GetByteCount(content) < Config.DiffBasisMaxBytes;
            var before = diffable
                ? LocalFsRead.ReadTextForDiff(target.TargetKey.Value, (int)Config.DiffBasisMaxBytes!, token)
                : null;

            await LocalFsWrite.WriteAtomicAsync(
                target.TargetKey.Value,
                content,
                existing?.Mode,
                token,
                Internals,
                expected is FsWriteIntent.CreateIfAbsent ? new FsCreateIfAbsent(target.DisplayPath) : null)
                .ConfigureAwait(false);

            var after = LocalFsio.Probe(target.TargetKey.Value);
            return new FsWriteOutcome(
                existing is null ? FsWriteOperation.Create : FsWriteOperation.Update,
                VersionAfterWrite(after, target),
                before,
                LiteralEdit.NormalizeLineEndings(content));
        });
    }

    /// <inheritdoc />
    public override Task<FsEditOutcome> EditTextAsync(
        FsTarget target,
        FsEditRequest edit,
        FsVersionGuard? expected = null,
        AbortSignal? signal = null,
        Sandbox.SandboxExecutionPolicy? sandboxPolicy = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(edit);
        _ = sandboxPolicy; // 裸后端不围栏

        var token = signal?.Token ?? default;
        return WithLockAsync(target.TargetKey.Value, async () =>
        {
            var existing = LocalFsio.Probe(target.TargetKey.Value);

            // ⚠️ 守卫在**字面量匹配之前**：基于旧内容的一次编辑要报"文件变了"，
            //    而不是拿新内容去匹配、然后报"找不到/匹配到多处"——后两者会把人引向
            //    "改成更精确的 old_string"，而真正该做的是重读。
            if (existing is null)
            {
                throw new FsError(
                    $"cannot edit \"{target.DisplayPath}\": file changed since it was read",
                    FsErrorCodes.StaleVersion);
            }

            if (existing.Type != FsEntryType.File)
            {
                throw new FsError(
                    $"cannot edit \"{target.DisplayPath}\": not a regular file",
                    FsErrorCodes.NotRegularFile);
            }

            if (expected is not null && !existing.Version.Equals(expected.Version))
            {
                throw new FsError(
                    $"cannot edit \"{target.DisplayPath}\": file changed since it was read",
                    FsErrorCodes.StaleVersion);
            }

            var original = LocalFsList.ReadForEdit(target.TargetKey.Value, target.DisplayPath, token);
            var edited = LiteralEdit.Apply(
                original.Content, edit.OldString, edit.NewString, edit.ReplaceAll, target.DisplayPath);
            var content = LiteralEdit.RestoreLineEndings(edited.Content, original.LineEndings);

            await LocalFsWrite.WriteAtomicAsync(
                target.TargetKey.Value, content, existing.Mode, token, Internals)
                .ConfigureAwait(false);

            var after = LocalFsio.Probe(target.TargetKey.Value);
            return new FsEditOutcome(
                VersionAfterWrite(after, target),
                original.Content,
                edited.Content);
        });
    }

    /// <summary>把服务层目标缩成后端目标（两者只差一个包装）。</summary>
    /// <param name="target">服务层目标。</param>
    /// <returns>本地目标。</returns>
    private static LocalTarget AsLocal(FsTarget target) =>
        new(target.DisplayPath, target.TargetKey);

    /// <summary>写后探测拿来版本；探测不到时给一个哨兵（上游同一条兜底）。</summary>
    /// <param name="after">写后探测结果。</param>
    /// <param name="target">目标。</param>
    /// <returns>版本令牌。</returns>
    /// <remarks>
    /// <b>只有"写完到 stat 之间被并发删掉"这一条路会走到哨兵。</b> 用哨兵而不是抛，
    /// 是因为写入**已经提交**：报告失败会让调用方以为没写进去。
    /// </remarks>
    private static FsVersion VersionAfterWrite(PathInfo? after, FsTarget target) =>
        after?.Version ?? FsVersion.Of($"missing:{target.TargetKey.Value}");
}
