namespace Dsh.Session.Persistence.Jsonl;

/// <summary>Windows 上"耐久地建目录"的那套原语（上游 <c>win32.ts</c> 的目录半边）。</summary>
/// <remarks>
/// <para>
/// <b>为什么 Windows 需要另一套做法。</b> POSIX 发布一份新日志的写法是"建目录项，然后
/// <c>fsync</c> 父目录"；Node 在 Windows 上不暴露父目录 <c>fsync</c>，于是上游换成原生做法：
/// 先在目标目录里造一个暂存对象，再用 <c>MoveFileExW(..., MOVEFILE_WRITE_THROUGH)</c>
/// 不带替换地改名过去。**改名穿过写缓存**这件事是这条路的全部意义。
/// </para>
/// <para>
/// <b>本仓没有 write-through 位。</b> .NET 的 <see cref="Directory.Move(string, string)"/>
/// 给的是"不带替换的原子改名"，但拿不到 <c>MOVEFILE_WRITE_THROUGH</c>。这条并入
/// <c>C160</c>（托管面缺失的物理能力）：<b>判定不变、持久性保证变弱</b>——
/// 目录项本身什么时候落到盘上交给了文件系统。文件内容的耐久性不受影响，
/// 它靠的是暂存文件上那次 <c>Flush(flushToDisk: true)</c>。
/// </para>
/// <para>
/// <b>逐段建，而不是一次 <c>CreateDirectory</c>。</b> 上游每缺一段就先造暂存兄弟目录、
/// 再改名，目的不是"建目录"（那 <c>CreateDirectory</c> 递归就做了），而是**让每一次改名
/// 都是一个耐久动作**。所以本仓也逐段走，不做 <c>Directory.CreateDirectory</c> 的递归捷径。
/// </para>
/// </remarks>
public static class JsonlDurableNamespace
{
    /// <summary>暂存兄弟目录的前缀。</summary>
    public const string StagingPrefix = ".dsh-mkdir-";

    /// <summary>把 <paramref name="target"/> 及其缺失的祖先耐久地建出来。</summary>
    /// <param name="target">要建的绝对目录路径。</param>
    /// <returns>建好了（或本来就在）。</returns>
    /// <remarks>
    /// 上游先断言盘符根是个目录（根已经是短的，Node 不接受它的扩展长度写法），
    /// 再把剩下的路径按分隔符切段、逐段走。
    /// </remarks>
    public static async Task EnsureDurableDirectoryAsync(string target)
    {
        ArgumentException.ThrowIfNullOrEmpty(target);

        var absolute = Path.GetFullPath(target);
        var root = Path.GetPathRoot(absolute) ?? string.Empty;
        if (root.Length == 0)
        {
            throw new JsonlFileSystemException("EINVAL", $"path has no root: {target}", target);
        }

        _ = await AssertDirectoryAsync(root).ConfigureAwait(false);

        var rest = absolute[root.Length..];
        var segments = rest.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        var current = root;
        foreach (var segment in segments)
        {
            var next = Path.Combine(current, segment);
            if (!await AssertDirectoryAsync(next).ConfigureAwait(false))
            {
                await CreateLeafDirectoryAsync(current, next).ConfigureAwait(false);
            }

            current = next;
        }
    }

    /// <summary>问一句"这里是个目录吗"：不在返回假，存在但不是目录则拒绝。</summary>
    /// <param name="path">要问的路径。</param>
    /// <returns>是目录时为真；不在时为假。</returns>
    /// <exception cref="JsonlFileSystemException">
    /// 路径存在但不是目录（<c>ENOTDIR</c>），或问不下来（<c>EACCES</c> / <c>EIO</c>）。
    /// </exception>
    /// <remarks>
    /// <b>"不在"与"不是目录"必须分开。</b> 合成一个"不可用"会让"该建"和"该报错"两件事
    /// 走同一条路：前者被当成后者，症状是第一次建目录就报一个假错误；
    /// 后者被当成前者，症状是往一个文件下面建目录，然后一路失败在更深的地方。
    /// </remarks>
    public static Task<bool> AssertDirectoryAsync(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);

        try
        {
            var attributes = File.GetAttributes(path);
            if ((attributes & FileAttributes.Directory) != 0)
            {
                return Task.FromResult(true);
            }

            throw new JsonlFileSystemException(
                "ENOTDIR",
                $"path exists but is not a directory: {path}",
                path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            if (error is DirectoryNotFoundException || error is FileNotFoundException)
            {
                return Task.FromResult(false);
            }

            throw new JsonlFileSystemException(
                error is UnauthorizedAccessException ? "EACCES" : "EIO",
                error.Message,
                path,
                error);
        }
    }

    /// <summary>把一个已存在的目录独占发布到 <paramref name="replacement"/>（目标必须不存在）。</summary>
    /// <param name="staging">已落位的暂存目录。</param>
    /// <param name="replacement">最终名字。</param>
    /// <returns>发布完成。</returns>
    /// <exception cref="JsonlFileSystemException">目标已存在（<c>EEXIST</c>）或移动失败。</exception>
    public static Task PublishNewDirectoryAsync(string staging, string replacement)
    {
        try
        {
            Directory.Move(staging, replacement);
            return Task.CompletedTask;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // 目标存在与"磁盘满"在 .NET 里都是 IOException，只能事后复核。
            var code = Directory.Exists(replacement) || File.Exists(replacement)
                ? "EEXIST"
                : error is UnauthorizedAccessException
                    ? "EACCES"
                    : error is DirectoryNotFoundException
                        ? "ENOENT"
                        : "EIO";
            throw new JsonlFileSystemException(code, error.Message, replacement, error);
        }
    }

    /// <summary>在一个已存在的父目录下，把缺失的那一段先造暂存、再改名过去。</summary>
    /// <param name="parent">已存在的父目录。</param>
    /// <param name="target">要建的目录。</param>
    /// <returns>建好了。</returns>
    /// <exception cref="JsonlFileSystemException">建不出来。</exception>
    /// <remarks>
    /// <para>
    /// <b>暂存名与目标的末段无关。</b> 一个合法的 255 字节末段如果被拼进暂存名，
    /// 暂存名就会超长——所以这里用固定前缀加随机尾巴，长度与目标无关。
    /// </para>
    /// <para>
    /// <b>与另一个创建者的竞态只在"赢家是个目录"时才被接受。</b> 改名撞上已存在时要复核
    /// 一次目标：它是个目录就当我们什么都没做（对方赢了，结果相同）；不是目录才把错误抛出去。
    /// 这条复核是这一层唯一"容忍失败"的地方，别的失败一律上抛。
    /// </para>
    /// <para>
    /// 上游这个函数是私有的；本仓把它公开，只为了让上面那条竞态分支能被直接构造出来
    /// （先把目标目录建好再调它）——否则那条分支只能靠一个真实的并发时序去撞。
    /// </para>
    /// </remarks>
    public static async Task CreateLeafDirectoryAsync(string parent, string target)
    {
        var staging = NewStagingPath(parent);
        // **先确认父目录真的在。** .NET 的 `Directory.CreateDirectory` 是**递归**的：
        // 父目录不在它会一路建上去——那正好绕开了"每一段都要耐久发布"这件事，
        // 于是暂存也许建成了、祖先却从没被 `MOVEFILE_WRITE_THROUGH` 过。上游的
        // `mkdtemp(parent/.dsh-mkdir-)` 在父目录缺失时直接 ENOENT，本仓照这个口径。
        if (!await AssertDirectoryAsync(parent).ConfigureAwait(false))
        {
            throw new JsonlFileSystemException(
                "ENOENT",
                $"parent directory does not exist: {parent}",
                parent);
        }

        try
        {
            _ = Directory.CreateDirectory(staging);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // 建不出暂存目录（父目录没了 / 没权限）要按 errno 口径报出去，
            // 而不是把 .NET 的原始异常漏给上层：这一层往上只有三个码可用。
            throw new JsonlFileSystemException(
                error is DirectoryNotFoundException || error is FileNotFoundException
                    ? "ENOENT"
                    : error is UnauthorizedAccessException
                        ? "EACCES"
                        : "EIO",
                error.Message,
                staging,
                error);
        }

        try
        {
            await PublishNewDirectoryAsync(staging, target).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            TryRemoveDirectory(staging);
            if (error is JsonlFileSystemException { Code: "EEXIST" } && await AssertDirectoryAsync(target).ConfigureAwait(false))
            {
                return;
            }

            throw;
        }
    }

    /// <summary>造一个不存在的暂存路径（不创建它）。</summary>
    /// <param name="parent">父目录。</param>
    /// <returns>暂存路径。</returns>
    /// <remarks>
    /// 上游用 <c>mkdtemp</c>，它既生成名字也建目录并给 0700。本仓分成两步：
    /// 名字用加密随机数（同 <c>mkdtemp</c> 的做法），创建交给调用方——
    /// 这样"建不出来"与"改名失败"两条失败路径各自有自己的错误。
    /// </remarks>
    private static string NewStagingPath(string parent) =>
        Path.Combine(parent, StagingPrefix + Guid.NewGuid().ToString("N")[..12]);

    private static void TryRemoveDirectory(string path)
    {
        try
        {
            Directory.Delete(path, recursive: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // 清不掉暂存目录不是致命失败：真正的错误（改名失败）马上就会被抛出去，
            // 而那才是用户该看到的。残留的暂存目录不会被当成会话产物（前缀是点开头的）。
        }
    }
}
