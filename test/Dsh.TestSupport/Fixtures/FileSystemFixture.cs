namespace Dsh.TestSupport.Fixtures;

/// <summary>
/// 一次用例一个真实临时目录，用完整删（上游 <c>mkdtemp</c> ＋ <c>afterEach(rm -rf)</c> 的合体）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 为什么放进 <c>Dsh.TestSupport</c> 而不是各测试工程各写一份。</b>
/// <c>Dsh.AgentLoop.Tests</c> 里这个类**已经被私有地重复定义过三次**
/// （<c>ConfiguredStartFailureEdgesTests</c>／<c>EarlyFactoryTests</c>／<c>PhysicalResumeTests</c>），
/// 每份都只有「建目录 ＋ 删目录」。fs 族判据需要的操作多得多
/// （写读、<c>mkdir</c>、符号链接、<c>stat</c>、<c>realpath</c>、<c>readdir</c>、<c>chmod</c>），
/// 再各写一份就是第四次重复。**夹具是共享资产，不是每个文件的自留地。**
/// </para>
/// <para>
/// <b>⚠️ 清理必须「尽力而为」而不是「失败即红」。</b> 上游 <c>afterEach</c> 里删不掉会让用例失败；
/// 本仓不这么做——在 Windows 上，一个刚被别的句柄打开过的目录延迟几十毫秒才能删，
/// 而那与用例要判的行为无关。**把清理失败变成红单，等于让机器快慢决定判据对错。**
/// 这里吞掉删除异常，只在注释里留痕。
/// </para>
/// <para>
/// <b>⚠️ 目录名带随机后缀。</b> 并行跑多个测试类时，固定名字会互相踩。
/// </para>
/// </remarks>
public sealed class FileSystemFixture : IDisposable
{
    private bool _disposed;

    private FileSystemFixture(string root) => Root = root;

    /// <summary>临时目录的绝对路径（规范化后）。</summary>
    public string Root { get; }

    /// <summary>在系统临时目录下建一个新的用例目录。</summary>
    /// <param name="label">可选的标签，只用于让目录名在排障时好认。</param>
    /// <returns>夹具句柄。</returns>
    public static FileSystemFixture Create(string label = "dsh-fs")
    {
        var path = Path.Combine(
            Path.GetTempPath(),
            $"{label}-{Guid.NewGuid():N}");
        _ = Directory.CreateDirectory(path);
        return new FileSystemFixture(path);
    }

    /// <summary>把一个相对路径拼到根下，并保证父目录存在。</summary>
    /// <param name="relative">相对路径（用 <c>/</c> 分隔，与平台无关）。</param>
    /// <returns>绝对路径。</returns>
    /// <remarks>
    /// <b>用 <c>/</c> 而不是 <see cref="Path.Combine(string, string)"/> 串起来写</b>：
    /// 判据里的路径字面量照抄上游（它们全是 <c>/</c>），拼的时候统一替换成平台分隔符，
    /// 免得每处都写 <c>Path.Combine</c> 那串。
    /// </remarks>
    public string PathOf(string relative)
    {
        ArgumentNullException.ThrowIfNull(relative);
        return Path.Combine(Root, relative.Replace('/', Path.DirectorySeparatorChar));
    }

    /// <summary>写一个文件（自动建父目录），返回它的绝对路径。</summary>
    /// <param name="relative">相对路径。</param>
    /// <param name="content">UTF-8 文本内容。</param>
    /// <returns>绝对路径。</returns>
    public string WriteText(string relative, string content)
    {
        ArgumentNullException.ThrowIfNull(content);

        var full = PathOf(relative);
        var parent = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(parent))
        {
            _ = Directory.CreateDirectory(parent);
        }

        File.WriteAllText(full, content);
        return full;
    }

    /// <summary>写一个文件（自动建父目录），返回它的绝对路径。</summary>
    /// <param name="relative">相对路径。</param>
    /// <param name="content">原始字节。</param>
    /// <returns>绝对路径。</returns>
    public string WriteBytes(string relative, byte[] content)
    {
        ArgumentNullException.ThrowIfNull(content);

        var full = PathOf(relative);
        var parent = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(parent))
        {
            _ = Directory.CreateDirectory(parent);
        }

        File.WriteAllBytes(full, content);
        return full;
    }

    /// <summary>建一个目录（含父级），返回它的绝对路径。</summary>
    /// <param name="relative">相对路径。</param>
    /// <returns>绝对路径。</returns>
    public string MkDir(string relative) => Directory.CreateDirectory(PathOf(relative)).FullName;

    /// <summary>读一个文件的 UTF-8 文本。</summary>
    /// <param name="relative">相对路径。</param>
    /// <returns>文本内容。</returns>
    public string ReadText(string relative) => File.ReadAllText(PathOf(relative));

    /// <summary>读一个文件的原始字节。</summary>
    /// <param name="relative">相对路径。</param>
    /// <returns>字节内容。</returns>
    public byte[] ReadBytes(string relative) => File.ReadAllBytes(PathOf(relative));

    /// <summary>列一个目录的直接子项名（已排序，便于逐位比较）。</summary>
    /// <param name="relative">相对路径。</param>
    /// <returns>子项名。</returns>
    public IReadOnlyList<string> ListNames(string relative) =>
        [.. Directory.EnumerateFileSystemEntries(PathOf(relative))
            .Select(Path.GetFileName)
            .Where(name => name is not null)
            .Select(name => name!)
            .OrderBy(name => name, StringComparer.Ordinal)];

    /// <summary>看一个路径是否**存在**（跟随符号链接）。</summary>
    /// <param name="relative">相对路径。</param>
    /// <returns>存在为 <see langword="true"/>。</returns>
    public bool Exists(string relative) => File.Exists(PathOf(relative)) || Directory.Exists(PathOf(relative));

    /// <summary>看一个路径**作为链接本身**是否存在（不跟随）。</summary>
    /// <param name="relative">相对路径。</param>
    /// <returns>链接本身存在为 <see langword="true"/>。</returns>
    public bool LinkExists(string relative)
    {
        try
        {
            return new FileInfo(PathOf(relative)).LinkTarget is not null;
        }
        catch (IOException)
        {
            return false;
        }
    }

    /// <summary>建一个符号链接（Windows 上文件链接无需管理员权限）。</summary>
    /// <param name="linkRelative">链接的相对路径。</param>
    /// <param name="targetRelative">链接指向的相对路径。</param>
    /// <returns>链接的绝对路径。</returns>
    /// <remarks>
    /// <b>⚠️ 符号链接是本夹具存在的核心原因之一。</b> fs 判据里有 17 处 <c>symlink</c>：
    /// 它们判「不跟随最后一段」（<c>probeNoFollow</c>）、「<c>realpath</c> 的目标」、
    /// 「仓库自带的链接必须被拒」。少了这个能力，那一整族判据都落不了。
    /// </remarks>
    public string Symlink(string linkRelative, string targetRelative)
    {
        var link = PathOf(linkRelative);
        var parent = Path.GetDirectoryName(link);
        if (!string.IsNullOrEmpty(parent))
        {
            _ = Directory.CreateDirectory(parent);
        }

        File.CreateSymbolicLink(link, PathOf(targetRelative));
        return link;
    }

    /// <summary>建一个目录符号链接。</summary>
    /// <param name="linkRelative">链接的相对路径。</param>
    /// <param name="targetRelative">指向的相对目录。</param>
    /// <returns>链接的绝对路径。</returns>
    public string DirectorySymlink(string linkRelative, string targetRelative)
    {
        var link = PathOf(linkRelative);
        var parent = Path.GetDirectoryName(link);
        if (!string.IsNullOrEmpty(parent))
        {
            _ = Directory.CreateDirectory(parent);
        }

        Directory.CreateSymbolicLink(link, PathOf(targetRelative));
        return link;
    }

    /// <summary>删一个文件（不存在时不做事）。</summary>
    /// <param name="relative">相对路径。</param>
    public void DeleteFile(string relative)
    {
        var full = PathOf(relative);
        if (File.Exists(full))
        {
            File.Delete(full);
        }
    }

    /// <summary>把文件设成只读，返回一个「还原成可写」的动作。</summary>
    /// <param name="relative">相对路径。</param>
    /// <returns>还原动作。</returns>
    /// <remarks>
    /// <b>⚠️ 必须能还原。</b> 用例里造「只读导致写失败」的场景后，若不清掉只读位，
    /// 夹具的递归删除会失败、进而影响**后面**的用例——一个用例的副作用漏进下一个，
    /// 是偶发最难查的一种。
    /// </remarks>
    public Action MakeReadOnly(string relative)
    {
        var full = PathOf(relative);
        var attributes = File.GetAttributes(full);
        File.SetAttributes(full, attributes | FileAttributes.ReadOnly);

        return () =>
        {
            var current = File.GetAttributes(full);
            File.SetAttributes(full, current & ~FileAttributes.ReadOnly);
        };
    }

    /// <summary>
    /// 尽可能把一个目录设成「不可列」，返回还原动作。
    /// </summary>
    /// <param name="absoluteDirectory">目录的绝对路径。</param>
    /// <returns>还原动作。</returns>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 这是「尽力而为」，不是保证。</b> Windows 上没有 POSIX 那种 <c>mode 000</c>：
    /// 改 ACL 要 .NET 的 <c>DirectorySecurity</c>（需要额外包且受权限影响）。
    /// 本仓的做法是**把目录设成只读**——它在某些环境会阻止列举，在另一些（管理员/root-like）
    /// 不会。
    /// </para>
    /// <para>
    /// 所以判据必须写成「**列出来了就不判、抛了就必须是权限码**」（上游自己也这么写）。
    /// 夹具只负责「提供一个可能受限的目录」，不负责「保证它一定受限」。
    /// </para>
    /// </remarks>
    public static Action TryMakeReadOnlyDirectory(string absoluteDirectory)
    {
        ArgumentNullException.ThrowIfNull(absoluteDirectory);

        if (!OperatingSystem.IsWindows())
        {
            // POSIX：真正的 mode 变更要外部进程（chmod），本仓不调外部命令 ⇒ 无操作。
            return static () => { };
        }

        var attributes = File.GetAttributes(absoluteDirectory);
        File.SetAttributes(absoluteDirectory, attributes | FileAttributes.ReadOnly);

        return () =>
        {
            var current = File.GetAttributes(absoluteDirectory);
            File.SetAttributes(absoluteDirectory, current & ~FileAttributes.ReadOnly);
        };
    }

    /// <summary>取一个路径的规范真实路径（上游 <c>realpath</c>）。</summary>
    /// <param name="relative">相对路径。</param>
    /// <returns>规范化后的绝对路径。</returns>
    public string RealPath(string relative) => new FileInfo(PathOf(relative)).ResolveLinkTarget(true)?.FullName
        ?? System.IO.Path.GetFullPath(PathOf(relative));

    /// <summary>删掉整个目录；**清理失败不算用例失败**。</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        try
        {
            // 先清掉只读位：否则递归删除会在只读文件上失败，副作用漏进后面的用例。
            foreach (var entry in Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories))
            {
                var attributes = File.GetAttributes(entry);
                if ((attributes & FileAttributes.ReadOnly) != 0)
                {
                    File.SetAttributes(entry, attributes & ~FileAttributes.ReadOnly);
                }
            }

            Directory.Delete(Root, recursive: true);
        }
        catch (IOException)
        {
            // 尽力而为：删不掉不影响判据对错（见类注释）。
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
