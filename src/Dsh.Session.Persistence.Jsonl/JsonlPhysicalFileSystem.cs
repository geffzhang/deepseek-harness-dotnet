namespace Dsh.Session.Persistence.Jsonl;

/// <summary>真实磁盘上的文件系统缝实现（上游 <c>defaultFileSystem</c>）。</summary>
/// <remarks>
/// <para>
/// <b>所有 <see cref="IOException"/> 都要翻成 <see cref="JsonlFileSystemException"/>。</b>
/// 上一层的判据只有三个码（<c>EEXIST</c> / <c>ENOENT</c> / 其余原样透出），
/// 而 .NET 的异常不带码，所以这层翻译是唯一的落点。翻译必须发生在**最靠近系统调用的地方**：
/// 越往外翻，能拿到的上下文越少（比如"目标已存在"要靠 <c>File.Exists</c> 复核，
/// 而这个复核在操作刚失败时最准）。
/// </para>
/// <para>
/// <b><c>dev</c> 与 <c>ino</c> 在托管面上拿不到，默认实现恒为 0。</b> 这是已登记差异
/// （<c>C160</c>）：.NET 没有暴露 inode 的 API，要拿到它只能 P/Invoke
/// <c>GetFileInformationByHandle</c> / <c>stat(2)</c>，而本仓不用原生绑定。
/// 于是"同一份文件"的判定退化为 <c>size</c> + <c>mtime</c> + <c>ctime</c> 三个字段——
/// 这足够覆盖"写者改了内容"（mtime 变）与"写者换了文件"（ctime 变），
/// 只有"在同一 100ns 内用等长内容替换同一个路径"才会漏判，而那需要一个刻意构造的写者。
/// </para>
/// </remarks>
public class JsonlPhysicalFileSystem : IJsonlGenerationFileSystem
{
    /// <summary>共享实例（默认运行时就用它）。</summary>
    public static JsonlPhysicalFileSystem Instance { get; } = new();

    /// <inheritdoc />
    /// <remarks>
    /// <b><c>wx</c> 必须真的独占。</b> 上游这一步是"临时文件名撞了不要覆盖别人的"，
    /// 靠的是 <c>O_CREAT|O_EXCL</c>；本仓用 <see cref="FileMode.CreateNew"/>，
    /// 同样是原子的独占新建。<b>不能写成"先 <c>File.Exists</c> 再新建"</b>——
    /// 那个窗口正好是两次迁移同时开工时最容易撞上的一段。
    /// </remarks>
    public virtual Task<IJsonlGenerationFileHandle> OpenAsync(string path, string flags, int? mode = null)
    {
        if (flags == "wx")
        {
            try
            {
                // **mode 必须真的生效。** 上一版把这个参数收下了却没用，于是"锁与暂存都是 0600"
                // 这条约定在本仓只是个说法：文件照默认 0666 & umask 建出来，同机别的用户能读。
                // Unix 上用 FileStreamOptions.UnixCreateMode 兑现它；Windows 没有这个开关。
                var options = new FileStreamOptions
                {
                    Mode = FileMode.CreateNew,
                    Access = FileAccess.Write,
                    Share = FileShare.None,
                    BufferSize = 64 * 1024,
                    Options = FileOptions.Asynchronous,
                };
                if (mode is { } unixMode && !OperatingSystem.IsWindows())
                {
                    options.UnixCreateMode = (UnixFileMode)unixMode;
                }

                var stream = new FileStream(path, options);
                return Task.FromResult<IJsonlGenerationFileHandle>(new StreamHandle(stream));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                throw Translate(error, path, "EEXIST");
            }
        }

        if (flags == "r")
        {
            try
            {
                var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                return Task.FromResult<IJsonlGenerationFileHandle>(new StreamHandle(stream));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                throw Translate(error, path, "ENOENT");
            }
        }

        if (flags == "a")
        {
            try
            {
                // 追加模式：写入点永远在末尾，所以并发的两个写者不会互相覆盖对方的字节
                // （上游 `open(path, 'a')` 的 O_APPEND 语义）。
                var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
                return Task.FromResult<IJsonlGenerationFileHandle>(new StreamHandle(stream));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                throw Translate(error, path, "ENOENT");
            }
        }

        if (flags == "r+")
        {
            try
            {
                // 回滚与修复要用它：既要取大小，也要在不截断的前提下去改长度。
                var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
                return Task.FromResult<IJsonlGenerationFileHandle>(new StreamHandle(stream));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                throw Translate(error, path, "ENOENT");
            }
        }

        throw new ArgumentOutOfRangeException(nameof(flags), flags, "only \"wx\", \"r\", \"a\" and \"r+\" are used");
    }

    /// <inheritdoc />
    public virtual async Task<byte[]> ReadFileAsync(string path, CancellationToken cancellationToken = default)
    {
        try
        {
            return await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw Translate(error, path, "ENOENT");
        }
    }

    /// <inheritdoc />
    public virtual Task<IReadOnlyList<string>> ReadDirAsync(string path)
    {
        try
        {
            return Task.FromResult<IReadOnlyList<string>>(
                Directory.GetFileSystemEntries(path).Select(Path.GetFileName).OfType<string>().ToArray());
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw Translate(error, path, "ENOENT");
        }
    }

    /// <inheritdoc />
    public virtual Task<JsonlPhysicalIdentity> StatAsync(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists && !Directory.Exists(path))
            {
                throw new JsonlFileSystemException("ENOENT", $"no such file or directory: {path}", path);
            }

            // ToUniversalTime 之后 ticks 是 100ns 单位；乘 100 得到上游的纳秒口径。
            return Task.FromResult(new JsonlPhysicalIdentity(
                Dev: 0,
                Ino: 0,
                Size: Directory.Exists(path) ? 0 : info.Length,
                MtimeNs: info.LastWriteTimeUtc.Ticks * 100,
                CtimeNs: info.CreationTimeUtc.Ticks * 100));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw Translate(error, path, "ENOENT");
        }
    }

    /// <inheritdoc />
    public virtual Task<JsonlPathInfo> LStatAsync(string path)
    {
        try
        {
            var attributes = File.GetAttributes(path);
            var isDirectory = (attributes & FileAttributes.Directory) != 0;
            var isLink = (attributes & FileAttributes.ReparsePoint) != 0;
            return Task.FromResult(new JsonlPathInfo(IsFile: !isDirectory, IsSymbolicLink: isLink));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw Translate(error, path, "ENOENT");
        }
    }

    /// <inheritdoc />
    /// <remarks>
    /// <b>托管面上没有"建硬链接"的 API，所以这里退化成独占移动。</b> 这是已登记差异
    /// （<c>C160</c>）的一部分。上游在 POSIX 上 <c>link()</c> + 稍后删临时名，本仓直接
    /// <c>File.Move(overwrite: false)</c>：**最终状态相同**（当前世代存在、临时名不存在，
    /// 后续那次"删冗余临时文件"变成空操作），差别只在中间态——上游有一瞬间两个名字
    /// 指向同一份 inode，本仓没有。可观察行为一致，原子性由 rename 提供。
    /// </remarks>
    public virtual Task LinkAsync(string existingPath, string newPath)
    {
        try
        {
            File.Move(existingPath, newPath, overwrite: false);
            return Task.CompletedTask;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw Translate(error, newPath, "EEXIST");
        }
    }

    /// <inheritdoc />
    public virtual Task RemoveAsync(string path)
    {
        try
        {
            File.Delete(path);
            return Task.CompletedTask;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw Translate(error, path, "ENOENT");
        }
    }

    /// <summary>Windows 独占发布：把已落盘的暂存文件移到尚不存在的目标名（上游 <c>publishNewFileWin32</c>）。</summary>
    /// <param name="existing">已同步的暂存路径。</param>
    /// <param name="replacement">最终路径，必须尚不存在。</param>
    /// <returns>完成即表示已发布。</returns>
    /// <remarks>
    /// 上游走 <c>MoveFileExW(..., MOVEFILE_WRITE_THROUGH)</c>，图的是"移动本身穿过写缓存"。
    /// 本仓用 <see cref="File.Move(string, string, bool)"/>：目标存在时失败这一条是一样的，
    /// 但**没有 write-through 位**——字节的落盘保证靠暂存文件上那次 <c>Flush(true)</c>，
    /// 目录项本身的持久性则交给文件系统。这条已并入 <c>C160</c>。
    /// </remarks>
    public static Task PublishNewFile(string existing, string replacement) =>
        Instance.LinkAsync(existing, replacement);

    /// <summary>把一次 .NET 文件系统异常翻成带 errno 码的那种。</summary>
    /// <param name="error">原始异常。</param>
    /// <param name="path">路径。</param>
    /// <param name="alreadyExistsCode">"文件已存在"时该给什么码。</param>
    /// <returns>翻好的异常。</returns>
    /// <remarks>
    /// <b>"已存在"只能事后复核。</b> .NET 的 <see cref="IOException"/> 不区分
    /// "目标已存在"与"磁盘满"，而这一层必须分开（前者是竞态的正常出口，后者是真失败）。
    /// 复核方式是在失败发生的那一刻问一次 <c>File/Directory.Exists</c>；
    /// 这个问法只有在紧挨着失败时才有意义，所以翻译必须留在最内层。
    /// </remarks>
    private static JsonlFileSystemException Translate(Exception error, string path, string alreadyExistsCode)
    {
        if (File.Exists(path) || Directory.Exists(path))
        {
            return new JsonlFileSystemException(alreadyExistsCode, error.Message, path, error);
        }

        // 目标不在了：上游的 ENOENT 语义是"路径没了"，其余一律 EACCES 风格的真失败。
        var code = error is DirectoryNotFoundException
            ? "ENOENT"
            : error is FileNotFoundException
                ? "ENOENT"
                : error is UnauthorizedAccessException
                    ? "EACCES"
                    : alreadyExistsCode == "EEXIST" ? "EEXIST" : "ENOENT";
        return new JsonlFileSystemException(code, error.Message, path, error);
    }

    /// <summary>把 <see cref="FileStream"/> 包成缝上的句柄。</summary>
    private sealed class StreamHandle(FileStream stream) : IJsonlGenerationFileHandle
    {
        private bool _closed;

        public async Task WriteAsync(ReadOnlyMemory<byte> bytes)
        {
            try
            {
                await stream.WriteAsync(bytes).ConfigureAwait(false);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ObjectDisposedException)
            {
                throw Translate(error, stream.Name, "EEXIST");
            }
        }

        /// <inheritdoc />
        /// <remarks>
        /// <b>同步刷到底（<c>flushToDisk: true</c>）。</b> 上游的 <c>handle.sync()</c> 是 fsync，
        /// 不是"交给操作系统"；只调 <see cref="FileStream.FlushAsync(CancellationToken)"/>
        /// 会把字节留在页缓存里，掉电就没了——而"临时文件先落盘再改名字"这个顺序正是
        /// 整个原子发布能成立的原因。
        /// </remarks>
        public Task SyncAsync()
        {
            try
            {
                stream.Flush(flushToDisk: true);
                return Task.CompletedTask;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ObjectDisposedException)
            {
                throw Translate(error, stream.Name, "EEXIST");
            }
        }

        public async Task CloseAsync()
        {
            if (_closed)
            {
                return;
            }

            _closed = true;
            try
            {
                await stream.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                throw Translate(error, stream.Name, "EEXIST");
            }
        }

        /// <inheritdoc />
        public Task<long> SizeAsync() => Task.FromResult(stream.Length);

        /// <inheritdoc />
        public async Task<int> ReadAsync(Memory<byte> buffer)
        {
            try
            {
                return await stream.ReadAsync(buffer).ConfigureAwait(false);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ObjectDisposedException)
            {
                throw Translate(error, stream.Name, "ENOENT");
            }
        }

        /// <inheritdoc />
        /// <remarks>
        /// <b>只有 <c>SetLength</c>，没有 <c>fsync</c>。</b> 上游的回滚是
        /// <c>truncate(size)</c> 后单独 <c>sync()</c>；这里也一样——
        /// 截断本身不承诺落盘，落盘由紧随其后的 <see cref="SyncAsync"/> 负责。
        /// </remarks>
        public Task TruncateAsync(long size)
        {
            try
            {
                stream.SetLength(size);
                return Task.CompletedTask;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ObjectDisposedException)
            {
                throw Translate(error, stream.Name, "EEXIST");
            }
        }
    }
}
