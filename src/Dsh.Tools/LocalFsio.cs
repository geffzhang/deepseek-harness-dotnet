namespace Dsh.Tools;

/// <summary>
/// 一个已解析的本地路径：给调用方看的绝对路径，以及它的 realpath 身份
/// （上游 <c>LocalTarget</c>）。
/// </summary>
/// <param name="DisplayPath">绝对路径（**不解析符号链接**），用于显示。</param>
/// <param name="TargetKey">realpath 身份——既作稳定的目标键，也作 I/O 路径。</param>
public sealed record LocalTarget(string DisplayPath, FsTargetKey TargetKey);

/// <summary>
/// 探测一个路径的结果（上游 <c>PathInfo</c>）。
/// </summary>
/// <param name="Version">不透明的版本令牌。</param>
/// <param name="Mode">权限位（低 9 位）。</param>
/// <param name="Type">普通文件、目录或别的。</param>
/// <param name="Size">字节数。</param>
public sealed record PathInfo(FsVersion Version, int Mode, FsEntryType Type, long Size);

/// <summary>
/// **不跟随最后一段符号链接**探测一个路径的结果（上游 <c>PathLinkInfo</c>）。
/// </summary>
/// <param name="Version">不透明的版本令牌。</param>
/// <param name="Mode">权限位。</param>
/// <param name="Type">普通文件、目录、符号链接或别的。</param>
/// <param name="Size">字节数。</param>
public sealed record PathLinkInfo(FsVersion Version, int Mode, FsPathType Type, long Size);

/// <summary>
/// 本地文件系统的原始 I/O（上游 <c>packages/fs/fs-local/src/fsio.ts</c> 的
/// <c>localDisplayPath</c>／<c>resolveLocalTarget</c>／<c>probe</c>／<c>probeNoFollow</c>；
/// 判据 <c>tests/fsio.spec.ts</c> 的 <c>resolveLocalTarget</c> 11 条、<c>probe</c> 4 条、
/// <c>probeNoFollow</c> 2 条）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 本片边界：</b> <c>fs-local</c> 共 74 条判据（已落 <c>applyLiteralEdit</c> 6 条）；
/// 本片落**路径解析 ＋ 元数据探测**这一族 17 条。剩下的
/// <c>listDirectory</c>（8）／<c>readWholeText</c>（6）／<c>readTextForDiff</c>（10）／
/// <c>streamWholeText</c>（6）／<c>readForEdit</c>（4）／<c>writeFileAtomic</c>（17）留后，
/// 本片**不声明它们的后果**。
/// </para>
/// <para>
/// <b>⚠️ 判重（§472 落片时）：</b> 全仓 <c>LocalTarget</c>／<c>ResolveLocalTarget</c>／<c>ProbeNoFollow</c>
/// 零引用（§467 的教训：按功能也查过 <c>realpath</c> 相关的既有实现，没有同族）。
/// <para>
/// <b>后续：<c>LocalTarget</c> 已被同族的 <c>LocalFsList</c>／<c>LocalFsRead</c> 正常复用</b>
/// （§474 起）——这是本片作为「fs-local 族地基」的预期用法。
/// </para>
/// </para>
/// <para>
/// <b>⚠️ 三条核心语义（都是判据直接钉的）：</b>
/// </para>
/// <list type="number">
/// <item>
/// <b>目标存在时，键是文件自己的 realpath。</b> 所以「同一个文件的真实路径」与「经符号链接的路径」
/// 给出**同一个键**——观察状态才不会因为走了不同拼写而丢。
/// </item>
/// <item>
/// <b>目标缺失时，realpath 最近一个存在的祖先、再拼回缺失的后缀。</b>
/// 这样键在「目录建出来之前」与「建出来之后」保持一致——判据
/// <c>keeps the key stable across create when an ancestor is a symlink</c> 钉的正是这条。
/// </item>
/// <item>
/// <b>祖先段是文件（而非目录）时抛 <c>FS_NOT_FOUND</c>，不冒出裸的 IO 错误。</b>
/// <c>afile/child.txt</c> 这种路径既不可能存在、也不可能创建。
/// </item>
/// </list>
/// <para>
/// <b>⚠️ 一处形状差（按 §198 改钉等价后果、不新增号）：</b>
/// 上游 <c>versionOf</c> 用 <c>dev:ino:size:mtimeNs:ctimeNs</c> 拼版本令牌。
/// .NET 没有常驻的 inode／纳秒时间戳 API，本仓用
/// <c>长度 ＋ 最后写入时间(UTC ticks) ＋ 创建时间(UTC ticks)</c>。
/// 判据只钉「是字符串」与「写入后变化」，**不钉具体格式**——格式是后端私有的。
/// </para>
/// </remarks>
public static class LocalFsio
{
    /// <summary>
    /// 把路径锚成绝对显示路径，并按平台保留父级穿越的写法
    /// （上游 <c>localDisplayPath</c>）。
    /// </summary>
    /// <param name="cwd">相对路径的基准目录。</param>
    /// <param name="path">请求的路径。</param>
    /// <returns>绝对显示路径。</returns>
    /// <remarks>
    /// <b>⚠️ 两个平台的区别是上游刻意保留的。</b> POSIX 上保留「物理拼写」
    /// （含 <c>..</c> 的原始写法），Windows 上交给 <c>Path.GetFullPath</c> 归一化
    /// （因为 DOS 盘符相对路径的语义要靠它）。判据里有两条按平台分别钉这件事。
    /// </remarks>
    public static string LocalDisplayPath(string cwd, string path)
    {
        ArgumentNullException.ThrowIfNull(cwd);
        ArgumentNullException.ThrowIfNull(path);

        var absoluteCwd = Path.IsPathRooted(cwd)
            ? cwd
            : Path.Combine(Directory.GetCurrentDirectory(), cwd);

        var raw = Path.IsPathRooted(path)
            ? path
            : Path.Combine(absoluteCwd, path);

        // Windows：交给运行时归一化（DOS 盘符相对路径要靠它）。
        if (OperatingSystem.IsWindows())
        {
            return Path.GetFullPath(path, cwd);
        }

        // POSIX：含 `..` 段时保留原始拼写（物理穿越），否则归一化。
        var hasParent = ContainsParentSegment(raw);
        return hasParent ? raw : Path.GetFullPath(path, cwd);
    }

    /// <summary>
    /// 把一个路径解析成绝对显示路径 ＋ realpath 身份
    /// （上游 <c>resolveLocalTarget</c>）。
    /// </summary>
    /// <param name="cwd">相对 <paramref name="path"/> 的基准目录。</param>
    /// <param name="path">绝对或相对路径；**空白串抛 <c>FS_NOT_FOUND</c>**。</param>
    /// <returns>绝对显示路径，以及由 realpath 派生的稳定目标键。</returns>
    /// <exception cref="FsError">
    /// 路径为空白、或某个祖先段不是目录（<c>FS_NOT_FOUND</c>）。
    /// </exception>
    public static Task<LocalTarget> ResolveLocalTargetAsync(string cwd, string path)
    {
        ArgumentNullException.ThrowIfNull(cwd);
        ArgumentNullException.ThrowIfNull(path);

        if (path.Trim().Length == 0)
        {
            throw new FsError("file_path must be a non-empty string", "FS_NOT_FOUND");
        }

        var displayPath = LocalDisplayPath(cwd, path);

        // ① 目标存在：优先用**文件自己的** realpath（把符号链接解析到目标）。
        if (TryRealPath(displayPath, out var real))
        {
            return Task.FromResult(new LocalTarget(displayPath, FsVocabulary.TargetKey(real)));
        }

        // ② 祖先段是文件（而非目录）：这条路径既不能存在也不能创建。
        if (AncestorIsFile(displayPath))
        {
            throw new FsError(
                $"cannot resolve \"{displayPath}\": a parent path segment is not a directory",
                "FS_NOT_FOUND");
        }

        // ③ 目标缺失：realpath 最近的已存在祖先，再拼回缺失后缀。
        var missing = new List<string> { Path.GetFileName(displayPath) };
        var ancestor = Path.GetDirectoryName(displayPath);

        while (!string.IsNullOrEmpty(ancestor))
        {
            if (TryRealPath(ancestor, out var realAncestor))
            {
                if (missing.Contains(".."))
                {
                    throw new FsError(
                        $"cannot resolve \"{displayPath}\": parent traversal crosses a missing directory",
                        "FS_NOT_FOUND");
                }

                if (AncestorIsFile(realAncestor))
                {
                    throw new FsError(
                        $"cannot resolve \"{displayPath}\": a parent path segment is not a directory",
                        "FS_NOT_FOUND");
                }

                var joined = Path.Combine([realAncestor, .. missing]);
                return Task.FromResult(new LocalTarget(displayPath, FsVocabulary.TargetKey(joined)));
            }

            var parent = Path.GetDirectoryName(ancestor);
            if (parent is null || string.Equals(parent, ancestor, StringComparison.Ordinal))
            {
                // 走到根还没找到存在的祖先：退回显示路径本身。
                return Task.FromResult(new LocalTarget(displayPath, FsVocabulary.TargetKey(displayPath)));
            }

            missing.Insert(0, Path.GetFileName(ancestor));
            ancestor = parent;
        }

        return Task.FromResult(new LocalTarget(displayPath, FsVocabulary.TargetKey(displayPath)));
    }

    /// <summary>
    /// 探测一个路径的版本、权限位、类型与大小；**路径不存在时返回 <see langword="null"/>**
    /// （上游 <c>probe</c>）。
    /// </summary>
    /// <param name="absolutePath">要 stat 的路径（通常是目标键；**跟随符号链接**）。</param>
    /// <returns>元数据；路径或其父段不存在时为 <see langword="null"/>。</returns>
    public static PathInfo? Probe(string absolutePath)
    {
        ArgumentNullException.ThrowIfNull(absolutePath);

        var info = new FileInfo(absolutePath);
        if (!info.Exists && !Directory.Exists(absolutePath))
        {
            // 父段是文件也归为「缺席」——不是权限/IO 故障。
            return null;
        }

        var isDir = Directory.Exists(absolutePath);
        var type = isDir ? FsEntryType.Directory : (ExistsAsFile(absolutePath) ? FsEntryType.File : FsEntryType.Other);

        return new PathInfo(
            VersionOf(info, isDir),
            ModeOf(info, isDir),
            type,
            isDir ? 0 : info.Length);
    }

    /// <summary>
    /// **不跟随最后一段符号链接**地探测一个路径（上游 <c>probeNoFollow</c>）。
    /// </summary>
    /// <param name="absolutePath">要按 <c>lstat</c> 语义检查的路径项。</param>
    /// <returns>路径项元数据；缺席时为 <see langword="null"/>。</returns>
    public static PathLinkInfo? ProbeNoFollow(string absolutePath)
    {
        ArgumentNullException.ThrowIfNull(absolutePath);

        var info = new FileInfo(absolutePath);
        if (info.LinkTarget is { } linkTarget)
        {
            var resolvedIsDir = Directory.Exists(Path.GetFullPath(linkTarget, Path.GetDirectoryName(absolutePath) ?? "."));
            return new PathLinkInfo(
                VersionOf(info, resolvedIsDir),
                ModeOf(info, resolvedIsDir),
                FsPathType.Symlink,
                info.Length);
        }

        if (!info.Exists && !Directory.Exists(absolutePath))
        {
            return null;
        }

        var isDir = Directory.Exists(absolutePath);
        var type = isDir
            ? FsPathType.Directory
            : (ExistsAsFile(absolutePath) ? FsPathType.File : FsPathType.Other);

        return new PathLinkInfo(VersionOf(info, isDir), ModeOf(info, isDir), type, isDir ? 0 : info.Length);
    }

    /// <summary>求一个路径的 realpath；不存在或解析失败时返回 <see langword="false"/>。</summary>
    /// <param name="path">要解析的路径。</param>
    /// <param name="real">realpath。</param>
    /// <returns>解析成功为 <see langword="true"/>。</returns>
    private static bool TryRealPath(string path, out string real)
    {
        try
        {
            var info = new FileInfo(path);
            if (info.LinkTarget is not null)
            {
                real = info.ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? Path.GetFullPath(path);
                return true;
            }

            if (info.Exists || Directory.Exists(path))
            {
                real = Path.GetFullPath(path);
                return true;
            }

            real = string.Empty;
            return false;
        }
        catch (IOException)
        {
            real = string.Empty;
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            real = string.Empty;
            return false;
        }
    }

    /// <summary>判断一条路径的**父段**是不是一个文件（而非目录）。</summary>
    /// <param name="path">路径。</param>
    /// <returns>父段是文件为 <see langword="true"/>。</returns>
    /// <remarks>
    /// <b>⚠️ 这是「<c>afile/child.txt</c>」那一条的落点。</b> Windows 上 <c>stat</c> 对
    /// 这种路径报 <c>ENOENT</c>（不是 POSIX 的 <c>ENOTDIR</c>），所以必须自己 stat 祖先
    /// 来恢复这个语义区别——否则「路径穿过一个文件」会被当成「路径还没建」。
    /// </remarks>
    private static bool AncestorIsFile(string path)
    {
        var parent = Path.GetDirectoryName(path);
        while (!string.IsNullOrEmpty(parent))
        {
            if (ExistsAsFile(parent))
            {
                return true;
            }

            if (Directory.Exists(parent))
            {
                return false;
            }

            parent = Path.GetDirectoryName(parent);
        }

        return false;
    }

    /// <summary>判断一个路径是否是**存在的普通文件**（不是目录、不是链接到的目录）。</summary>
    /// <param name="path">路径。</param>
    /// <returns>是普通文件为 <see langword="true"/>。</returns>
    private static bool ExistsAsFile(string path)
    {
        try
        {
            return File.Exists(path);
        }
        catch (IOException)
        {
            return false;
        }
    }

    /// <summary>
    /// 派生不透明的版本令牌（上游 <c>versionOf</c> 的等价物）。
    /// </summary>
    /// <param name="info">文件信息。</param>
    /// <param name="isDirectory">是不是目录。</param>
    /// <returns>版本令牌。</returns>
    /// <remarks>
    /// <b>形状差（§198）：</b> 上游用 <c>dev:ino:size:mtimeNs:ctimeNs</c>；
    /// .NET 没有常驻 inode／纳秒时间戳 API ⇒ 用
    /// <c>长度 ＋ 最后写入时间 ticks ＋ 创建时间 ticks</c>。判据只钉「是字符串」与「写后变化」。
    /// </remarks>
    private static FsVersion VersionOf(FileInfo info, bool isDirectory)
    {
        if (isDirectory)
        {
            var dir = new DirectoryInfo(info.FullName);
            return FsVocabulary.Version($"{dir.LastWriteTimeUtc.Ticks}:{dir.CreationTimeUtc.Ticks}");
        }

        return FsVocabulary.Version($"{info.Length}:{info.LastWriteTimeUtc.Ticks}:{info.CreationTimeUtc.Ticks}");
    }

    /// <summary>取权限位（低 9 位）；.NET 没有完整的 mode，退化成可写位。</summary>
    /// <param name="info">文件信息。</param>
    /// <param name="isDirectory">是不是目录。</param>
    /// <returns>权限位。</returns>
    /// <remarks>
    /// <b>形状差（§198）：</b> 上游读 <c>info.mode &amp; 0o777</c>；.NET 不暴露 POSIX mode，
    /// 只能从 <see cref="FileAttributes.ReadOnly"/> 推出可写位。判据**不钉 mode 的数值**——
    /// 那是平台私有的。
    /// </remarks>
    private static int ModeOf(FileInfo info, bool isDirectory)
    {
        _ = isDirectory;
        try
        {
            var attributes = info.Exists ? info.Attributes : FileAttributes.Normal;
            return (attributes & FileAttributes.ReadOnly) != 0 ? 0b100_100_100 : 0b111_101_101;
        }
        catch (IOException)
        {
            return 0b111_101_101;
        }
    }

    /// <summary>判断路径里是否含 <c>..</c> 段。</summary>
    /// <param name="path">路径。</param>
    /// <returns>含 <c>..</c> 段为 <see langword="true"/>。</returns>
    private static bool ContainsParentSegment(string path)
    {
        var separators = new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar, '/' };
        foreach (var segment in path.Split(separators, StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment == "..")
            {
                return true;
            }
        }

        return false;
    }
}
