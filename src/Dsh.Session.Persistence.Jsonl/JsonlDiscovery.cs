namespace Dsh.Session.Persistence.Jsonl;

using Dsh.Session;
using Dsh.Session.Format;
using Dsh.Session.Persistence;

/// <summary>一个会话目录里选中的那一代（上游 <c>ResolvedJsonlGeneration</c>）。</summary>
/// <param name="SourcePath">磁盘上真实存在的那一代。</param>
/// <param name="SourceVersion">它的物理格式版本。</param>
/// <param name="CurrentPath">同一目录里当前版本应该叫的名字（可能还不存在）。</param>
public sealed record JsonlResolvedGeneration(string SourcePath, int SourceVersion, string CurrentPath);

/// <summary>回答"这个会话在磁盘上落在哪一代"（上游 <c>index.ts</c> 的发现辅助函数）。</summary>
/// <remarks>
/// <para>
/// <b>这一层几乎每个错误都不以异常形式出现在用户面前。</b> 选错一代 = 读到一份旧日志然后
/// 说它损坏；漏掉"反向编码" = 用户以为会话不见了；把文件当目录 = 第一个建目录就报假错。
/// 所以判据全部落在"选中了哪个路径 / 拒了哪个路径"上。
/// </para>
/// <para>
/// <b>为什么先做这一层。</b> 物化（发布到哪个名字）、读侧（读哪一代）、服务面
/// （`stat`/`list` 报哪份）都要先回答同一个问题。它独立于压缩、租约与格式迁移，
/// 只依赖"目录里有哪些名字"。
/// </para>
/// <para>
/// <b>两种"没有"必须分开。</b> 目录不在（<c>ENOENT</c>）表示"这个会话还没物化"，
/// 是正常状态；任何非 <c>ENOENT</c> 的失败（权限、I/O）必须原样上去——把它当成
/// "没有"会让"读不到"和"不存在"变成同一件事，而前者重试有用、后者重试无用。
/// </para>
/// </remarks>
public sealed class JsonlDiscovery
{
    private readonly IJsonlGenerationFileSystem _files;

    /// <summary>建一个发现器。</summary>
    /// <param name="files">文件系统缝。</param>
    /// <param name="root">会话根目录（已解析成绝对路径）。</param>
    /// <param name="compression">后端配置的物理编码。</param>
    public JsonlDiscovery(IJsonlGenerationFileSystem files, string root, JsonlCompression compression)
    {
        _files = files;
        Root = root;
        Compression = compression;
    }

    /// <summary>会话根目录。</summary>
    public string Root { get; }

    /// <summary>后端配置的物理编码。</summary>
    public JsonlCompression Compression { get; }

    /// <summary>另一种编码（用于"反向产物"拒绝）。</summary>
    public JsonlCompression OppositeCompression => Compression == JsonlCompression.Zstd
        ? JsonlCompression.None
        : JsonlCompression.Zstd;

    /// <summary>会话目录里当前世代该叫的名字。</summary>
    /// <param name="dir">会话目录。</param>
    /// <returns>当前世代的完整路径。</returns>
    public string CurrentPathIn(string dir) =>
        Path.Combine(dir, JsonlNaming.GenerationLogFilename(SessionFormats.Version, Compression));

    /// <summary>在**一个**会话目录里选出编号最大的规范世代。</summary>
    /// <param name="dir">会话目录。</param>
    /// <param name="cancellationToken">取消。</param>
    /// <returns>选中的那一代；目录不在或没有规范世代时为 <see langword="null"/>。</returns>
    /// <exception cref="InvalidOperationException">目录里有另一种编码的世代。</exception>
    /// <remarks>
    /// <b>反向编码必须拒绝，不能忽略。</b> 忽略的后果是"这个会话看起来不存在"，
    /// 而磁盘上明明有一份——用户会去查一个不存在的问题。拒绝时点名那个文件，
    /// 并给出"换个根目录或换回来"的出路。
    /// </remarks>
    public async Task<JsonlResolvedGeneration?> ResolveGenerationInDirectoryAsync(
        string dir,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        IReadOnlyList<string> entries;
        try
        {
            entries = await _files.ReadDirAsync(dir).ConfigureAwait(false);
        }
        catch (JsonlFileSystemException error) when (error.Code == "ENOENT")
        {
            return null;
        }

        cancellationToken.ThrowIfCancellationRequested();

        var generations = new List<(string Path, int Version)>();
        string? opposite = null;
        foreach (var name in entries)
        {
            var version = JsonlNaming.ParseGenerationLogFilename(name, Compression);
            if (version.HasValue)
            {
                generations.Add((Path.Combine(dir, name), (int)version.Value));
                continue;
            }

            if (JsonlNaming.ParseGenerationLogFilename(name, OppositeCompression).HasValue && opposite is null)
            {
                opposite = Path.Combine(dir, name);
            }
        }

        if (opposite is not null)
        {
            throw EncodingMismatch(opposite);
        }

        if (generations.Count == 0)
        {
            return null;
        }

        var latest = generations.OrderByDescending(entry => entry.Version).First();
        return new JsonlResolvedGeneration(latest.Path, latest.Version, CurrentPathIn(dir));
    }

    /// <summary>跨项目目录找出一个 id 唯一权威的那一代。</summary>
    /// <param name="id">会话 id。</param>
    /// <param name="cancellationToken">取消。</param>
    /// <returns>选中的那一代；没有时为 <see langword="null"/>。</returns>
    /// <exception cref="InvalidOperationException">同一个 id 出现在多个项目目录里。</exception>
    /// <remarks>
    /// <b>重复出现必须拒绝。</b> 一个 id 落在两个项目目录里时，"读哪一份"没有正确答案：
    /// 随便选一份会让两个项目各看到半段历史，而它们看起来都是合法的日志。
    /// </remarks>
    public async Task<JsonlResolvedGeneration?> FindLogAsync(
        SessionId id,
        CancellationToken cancellationToken = default)
    {
        var matches = new List<JsonlResolvedGeneration>();
        foreach (var project in await ListProjectDirsAsync(cancellationToken).ConfigureAwait(false))
        {
            cancellationToken.ThrowIfCancellationRequested();
            await RejectLegacyFlatArtifactAsync(project, id, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            var dir = Path.Combine(project, JsonlPaths.EncodeSegment(id.Value));
            var selected = await ResolveGenerationInDirectoryAsync(dir, cancellationToken).ConfigureAwait(false);
            if (selected is not null)
            {
                matches.Add(selected);
            }
        }

        if (matches.Count > 1)
        {
            throw new InvalidOperationException(
                $"duplicate JSONL session id \"{id}\" appears in multiple project directories");
        }

        cancellationToken.ThrowIfCancellationRequested();
        return matches.Count == 1 ? matches[0] : null;
    }

    /// <summary>枚举所有项目目录里选中的世代（不解码头、不读正文）。</summary>
    /// <param name="cancellationToken">取消。</param>
    /// <returns>每个会话目录里选中的那一代。</returns>
    /// <remarks>
    /// <b>串行而不是并发。</b> 上游用共享的并发限流器（`listConcurrency` 默认 3）并行扫，
    /// 但"第一个失败按输入顺序报"这条语义在串行下自动成立——所以这里先串行，
    /// 并发是纯粹的性能优化，等 `list` 那一片再按需要接上。
    /// </remarks>
    public async Task<IReadOnlyList<JsonlResolvedGeneration>> ListGenerationsAsync(
        CancellationToken cancellationToken = default)
    {
        var selected = new List<JsonlResolvedGeneration>();
        foreach (var project in await ListProjectDirsAsync(cancellationToken).ConfigureAwait(false))
        {
            foreach (var dir in await ListSessionDirsAsync(project, cancellationToken).ConfigureAwait(false))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var generation = await ResolveGenerationInDirectoryAsync(dir, cancellationToken).ConfigureAwait(false);
                if (generation is not null)
                {
                    selected.Add(generation);
                }
            }
        }

        return selected;
    }

    /// <summary>根目录下的人类可读项目目录。</summary>
    /// <param name="cancellationToken">取消。</param>
    /// <returns>项目目录的完整路径。</returns>
    public async Task<IReadOnlyList<string>> ListProjectDirsAsync(CancellationToken cancellationToken = default)
    {
        IReadOnlyList<string> entries;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            entries = await _files.ReadDirAsync(Root).ConfigureAwait(false);
        }
        catch (JsonlFileSystemException error) when (error.Code == "ENOENT")
        {
            // 只有"根目录不在"等于"没有会话"；其余 I/O 失败必须透出。
            return [];
        }

        cancellationToken.ThrowIfCancellationRequested();
        var dirs = new List<string>();
        foreach (var entry in entries)
        {
            if (await IsDirectoryAsync(Path.Combine(Root, entry)).ConfigureAwait(false))
            {
                dirs.Add(Path.Combine(Root, entry));
            }
        }

        return dirs;
    }

    /// <summary>列出会话自己的目录，并拒绝已废弃的平铺布局。</summary>
    /// <param name="project">项目目录。</param>
    /// <param name="cancellationToken">取消。</param>
    /// <returns>会话目录的完整路径。</returns>
    /// <exception cref="InvalidOperationException">项目目录里躺着平铺的旧布局文件。</exception>
    public async Task<IReadOnlyList<string>> ListSessionDirsAsync(
        string project,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var entries = await _files.ReadDirAsync(project).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        var dirs = new List<string>();
        foreach (var entry in entries)
        {
            var path = Path.Combine(project, entry);
            if (await IsDirectoryAsync(path).ConfigureAwait(false))
            {
                dirs.Add(path);
                continue;
            }

            // 平铺布局是**旧版本**的写法：它在项目目录里直接放日志，本仓读不了。
            // 把它当"不认识的条目"跳过，症状是"会话全都不见了"而磁盘上什么都有。
            if (entry.EndsWith(".jsonl", StringComparison.Ordinal)
                || entry.EndsWith(".jsonl.zstd", StringComparison.Ordinal))
            {
                throw LegacyLayout(path);
            }
        }

        return dirs;
    }

    /// <summary>拒绝某个 id 的旧平铺产物（两种编码都要看）。</summary>
    /// <param name="project">项目目录。</param>
    /// <param name="id">会话 id。</param>
    /// <param name="cancellationToken">取消。</param>
    /// <returns>没有旧产物即完成。</returns>
    /// <exception cref="InvalidOperationException">两种编码下有任一旧产物。</exception>
    public async Task RejectLegacyFlatArtifactAsync(
        string project,
        SessionId id,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var encoded = JsonlPaths.EncodeSegment(id.Value);
        foreach (var compression in new[] { JsonlCompression.Zstd, JsonlCompression.None })
        {
            var path = Path.Combine(project, encoded + JsonlNaming.LogSuffix(compression));
            var exists = await ExistsAsync(path, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (exists)
            {
                throw LegacyLayout(path);
            }
        }
    }

    /// <summary>拒绝会话目录里另一种编码的产物。</summary>
    /// <param name="cwd">会话的项目路径。</param>
    /// <param name="id">会话 id。</param>
    /// <param name="cancellationToken">取消。</param>
    /// <returns>没有反向产物即完成。</returns>
    /// <exception cref="InvalidOperationException">存在反向编码的世代。</exception>
    /// <remarks>
    /// <b>这条要在取锁建目录**之前**跑。</b> 命名信号量或 <c>mkdir</c> 会先把会话目录建出来，
    /// 而"目录还不存在"是最后一次能干净拒绝的时机。
    /// </remarks>
    public async Task RejectOppositeArtifactAsync(
        string? cwd,
        SessionId id,
        CancellationToken cancellationToken = default)
    {
        var path = await FindOppositeGenerationInDirectoryAsync(
            JsonlPaths.SessionDir(Root, cwd, id.Value),
            cancellationToken).ConfigureAwait(false);
        if (path is not null)
        {
            throw EncodingMismatch(path);
        }
    }

    /// <summary>在目录里找出另一种编码的最高世代。</summary>
    /// <param name="dir">目录。</param>
    /// <param name="cancellationToken">取消。</param>
    /// <returns>那个路径；没有时为 <see langword="null"/>。</returns>
    public async Task<string?> FindOppositeGenerationInDirectoryAsync(
        string dir,
        CancellationToken cancellationToken = default)
    {
        IReadOnlyList<string> entries;
        try
        {
            entries = await _files.ReadDirAsync(dir).ConfigureAwait(false);
        }
        catch (JsonlFileSystemException error) when (error.Code == "ENOENT")
        {
            return null;
        }

        string? latestName = null;
        long latestVersion = -1;
        foreach (var entry in entries)
        {
            var version = JsonlNaming.ParseGenerationLogFilename(entry, OppositeCompression);
            if (version.HasValue && version.Value > latestVersion)
            {
                latestVersion = version.Value;
                latestName = entry;
            }
        }

        return latestName is null ? null : Path.Combine(dir, latestName);
    }

    /// <summary>现有根目录必须是个可读目录（不在也可以：第一次物化时建）。</summary>
    /// <param name="cancellationToken">取消。</param>
    /// <returns>可用即完成。</returns>
    public async Task AssertUsableRootAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            _ = await _files.ReadDirAsync(Root).ConfigureAwait(false);
        }
        catch (JsonlFileSystemException error) when (error.Code == "ENOENT")
        {
            return;
        }
    }

    /// <summary>读一个文件的第一条以换行结尾的行（分块读，不加载整份文件）。</summary>
    /// <param name="path">路径。</param>
    /// <param name="cancellationToken">取消。</param>
    /// <returns>第一行（不含换行）；空文件或没有完整第一行时为 <see langword="null"/>。</returns>
    /// <remarks>
    /// <b>为什么要分块。</b> 一份几百 MB 的日志，`list` 时只需要头一行；整份读进来的代价
    /// 是"列 200 个会话就把内存打满"。
    /// </remarks>
    public async Task<string?> ReadFirstLineAsync(string path, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var handle = await _files.OpenAsync(path, "r").ConfigureAwait(false);
        try
        {
            var chunks = new List<byte[]>();
            var buffer = new byte[8192];
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var read = await handle.ReadAsync(buffer).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                if (read == 0)
                {
                    // 到末尾还没有换行：没有完整的头，等同于"读不到头"。
                    return null;
                }

                var newline = Array.IndexOf(buffer, (byte)0x0A, 0, read);
                if (newline >= 0)
                {
                    chunks.Add(buffer[..newline]);
                    return System.Text.Encoding.UTF8.GetString([.. chunks.SelectMany(chunk => chunk)]);
                }

                chunks.Add(buffer[..read]);
            }
        }
        finally
        {
            await handle.CloseAsync().ConfigureAwait(false);
        }
    }

    /// <summary>只读头那一帧（压缩日志），并断言它**恰好是一条头行**。</summary>
    /// <param name="path">路径。</param>
    /// <param name="cancellationToken">取消。</param>
    /// <returns>头行（不含换行）；空文件时为 <see langword="null"/>。</returns>
    /// <exception cref="SessionPersistenceCorruptionException">头帧解不开，或它不是恰好一条头行。</exception>
    /// <remarks>
    /// <b>解不开与读不到是两件事。</b> 读不到（文件空 / I/O 失败）该由调用方决定怎么办；
    /// 解不开是**这份产物坏了**，必须报成损坏——把它当成"没有头"会让一份坏日志被当成空会话。
    /// </remarks>
    public async Task<string?> ReadFirstZstdLineAsync(string path, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var handle = await _files.OpenAsync(path, "r").ConfigureAwait(false);
        try
        {
            var content = new List<byte>();
            var chunk = new byte[8192];
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var read = await handle.ReadAsync(chunk).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                if (read == 0)
                {
                    return null;
                }

                content.AddRange(chunk[..read]);
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    var scan = JsonlZstdFrames.Scan([.. content], maxFrames: 1);
                    if (scan.Frames.Count == 0)
                    {
                        continue;
                    }

                    var frame = scan.Frames[0];
                    var plaintext = JsonlZstdCodec.DecompressFrame(
                        new ReadOnlySpan<byte>([.. content]).Slice(frame.Start, frame.End - frame.Start));
                    cancellationToken.ThrowIfCancellationRequested();
                    AssertZstdHeaderFrame(plaintext);
                    return System.Text.Encoding.UTF8.GetString(plaintext, 0, plaintext.Length - 1);
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    throw new SessionPersistenceCorruptionException(
                        $"corrupt Zstandard session log: header frame failed validation: {error.Message} (raw log: {path})",
                        error);
                }
            }
        }
        finally
        {
            await handle.CloseAsync().ConfigureAwait(false);
        }
    }

    /// <summary>拒绝"头里的身份指不到这份物理日志"。</summary>
    /// <param name="path">实际读的那份路径。</param>
    /// <param name="storedVersion">它声明的物理版本。</param>
    /// <param name="meta">头。</param>
    /// <param name="expectedId">调用方要的 id（有的话）。</param>
    /// <param name="cancellationToken">取消。</param>
    /// <returns>身份自洽即完成。</returns>
    /// <exception cref="SessionPersistenceCorruptionException">id 不匹配，或 id+cwd 指向另一个路径。</exception>
    public async Task AssertStoredIdentityAsync(
        string path,
        int storedVersion,
        SessionHeader meta,
        SessionId? expectedId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (expectedId is { } expected && meta.Id.Value != expected.Value)
        {
            throw Corrupt(
                path,
                $"requested id \"{expected.Value}\" does not match header id \"{meta.Id.Value}\"",
                new InvalidOperationException("session identity mismatch"));
        }

        string expectedPath;
        try
        {
            expectedPath = JsonlPaths.GenerationLogPath(
                Root,
                meta.Cwd,
                meta.Id.Value,
                storedVersion,
                Compression);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            throw Corrupt(path, "header id cannot name a storage path", error);
        }

        if (!string.Equals(path, expectedPath, StringComparison.Ordinal)
            && !await SameFileAsync(path, expectedPath, cancellationToken).ConfigureAwait(false))
        {
            throw Corrupt(
                path,
                $"header id \"{meta.Id.Value}\" and cwd identify \"{expectedPath}\"",
                new InvalidOperationException("session path mismatch"));
        }

        cancellationToken.ThrowIfCancellationRequested();
    }

    /// <summary>两个路径拼法是不是同一个物理文件。</summary>
    /// <param name="path">一个路径。</param>
    /// <param name="expectedPath">另一个路径。</param>
    /// <param name="cancellationToken">取消。</param>
    /// <returns>指向同一份文件时为真。</returns>
    /// <remarks>
    /// <b>这条是"大小写别名"与"身份校验"之间的取舍。</b> 大小写不敏感的文件系统上
    /// 同一个文件能有两百种拼法；直接比字符串会把合法情况判成损坏。所以先解析成真实路径
    /// 再比，比较时按平台决定是否忽略大小写——在大小写敏感的存储上忽略大小写会让
    /// 身份校验失去意义。
    /// </remarks>
    public async Task<bool> SameFileAsync(
        string path,
        string expectedPath,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var actual = Resolve(path);
            var expected = Resolve(expectedPath);
            cancellationToken.ThrowIfCancellationRequested();
            return string.Equals(
                actual,
                expected,
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return false;
        }
    }

    private static string Resolve(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists)
        {
            throw new FileNotFoundException($"no such file: {path}", path);
        }

        return info.ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? info.FullName;
    }

    private async Task<bool> ExistsAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            var handle = await _files.OpenAsync(path, "r").ConfigureAwait(false);
            await handle.CloseAsync().ConfigureAwait(false);
            return true;
        }
        catch (JsonlFileSystemException error) when (error.Code == "ENOENT")
        {
            // Windows 对 `regular-file/child` 报 ENOENT 而不是 ENOTDIR，
            // 所以这里要补一次父目录检查：一个被文件挡住的会话目录是**存储故障**，
            // 不是"这个会话不存在"。
            if (OperatingSystem.IsWindows())
            {
                await AssertLogParentAllowsAbsenceAsync(path, cancellationToken).ConfigureAwait(false);
            }

            return false;
        }
    }

    private async Task AssertLogParentAllowsAbsenceAsync(string path, CancellationToken cancellationToken)
    {
        var parent = Path.GetDirectoryName(path);
        if (parent is null)
        {
            return;
        }

        try
        {
            _ = await _files.StatAsync(parent).ConfigureAwait(false);
        }
        catch (JsonlFileSystemException error) when (error.Code == "ENOENT")
        {
            return;
        }

        // StatAsync 对"存在但不是目录"的样子是抛 ENOENT 之前就能分辨的：目录的长度恒 0，
        // 但更可靠的判据是 LStat。这里两种都问一次，任一说是目录就放行。
        var info = await _files.LStatAsync(parent).ConfigureAwait(false);
        if (info.IsFile)
        {
            throw new JsonlFileSystemException(
                "ENOTDIR",
                $"parent path exists but is not a directory: {parent}",
                parent);
        }

        cancellationToken.ThrowIfCancellationRequested();
    }

    private async Task<bool> IsDirectoryAsync(string path)
    {
        try
        {
            var info = await _files.LStatAsync(path).ConfigureAwait(false);
            // 符号链接不算目录：上游 readdir 的 Dirent.isDirectory() 用的是 lstat 语义，
            // 一个指向目录的链接在那一侧同样是 false。
            return !info.IsFile && !info.IsSymbolicLink;
        }
        catch (JsonlFileSystemException error) when (error.Code == "ENOENT")
        {
            return false;
        }
    }

    private static void AssertZstdHeaderFrame(byte[] plaintext)
    {
        if (plaintext.Length == 0 || Array.IndexOf(plaintext, (byte)0x0A) != plaintext.Length - 1)
        {
            throw new SessionFormatException(
                "corrupt Zstandard session log: first frame is not exactly one header line");
        }
    }

    private static SessionPersistenceCorruptionException Corrupt(string path, string reason, Exception cause) =>
        new($"corrupt session log \"{path}\": {reason}", cause);

    private InvalidOperationException EncodingMismatch(string path) =>
        new(
            $"session artifact \"{path}\" uses {JsonlNaming.LogSuffix(OppositeCompression)}, "
            + $"but this backend is configured for compression {CompressionName(Compression)}; "
            + "use a separate root or select the matching compression mode");

    /// <summary>压缩模式的线上名字（上游 <c>JSON.stringify(compression)</c> 的取值）。</summary>
    /// <param name="compression">编码。</param>
    /// <returns><c>"zstd"</c> 或 <c>"none"</c>，带引号。</returns>
    private static string CompressionName(JsonlCompression compression) =>
        compression == JsonlCompression.Zstd ? "\"zstd\"" : "\"none\"";

    private static InvalidOperationException LegacyLayout(string path) =>
        new(
            $"session artifact \"{path}\" uses the unsupported flat-file layout; "
            + "use a separate root or move it into a project/session directory before loading");
}
