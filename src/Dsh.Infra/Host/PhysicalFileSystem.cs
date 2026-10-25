namespace Dsh.Infra.Host;

/// <inheritdoc />
/// <remarks>
/// <para>
/// <b>UTF-8 无 BOM。</b> .NET 的 <c>File.WriteAllText</c> 默认写 UTF-8 无 BOM，与 node 的
/// <c>fs.writeFile(..., 'utf8')</c> 一致。这一点必须一致：B2 的会话 JSONL 与 dsh 是同一份
/// 字节格式，多出来的 BOM 会让第一行不再是合法 JSON，而错误会出现在读的那一侧、离现场很远。
/// </para>
/// <para>
/// <b>枚举结果按序数升序返回。</b> 文件系统的原始返回顺序在不同平台/不同次运行都不同，
/// 放任它外泄，上层就会出现"偶发不同顺序"的 bug。
/// </para>
/// </remarks>
public sealed class PhysicalFileSystem : IFileSystem
{
    private static readonly System.Text.UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>共享实例。文件系统没有状态，共享是安全的。</summary>
    public static PhysicalFileSystem Instance { get; } = new();

    /// <inheritdoc />
    public bool FileExists(string path) => File.Exists(path);

    /// <inheritdoc />
    public bool DirectoryExists(string path) => Directory.Exists(path);

    /// <inheritdoc />
    public Task<string> ReadAllTextAsync(string path, CancellationToken cancellationToken = default) =>
        File.ReadAllTextAsync(path, Utf8NoBom, cancellationToken);

    /// <inheritdoc />
    public Task WriteAllTextAsync(string path, string contents, CancellationToken cancellationToken = default)
    {
        EnsureParentDirectory(path);
        return File.WriteAllTextAsync(path, contents, Utf8NoBom, cancellationToken);
    }

    /// <inheritdoc />
    public Task AppendAllTextAsync(string path, string contents, CancellationToken cancellationToken = default)
    {
        EnsureParentDirectory(path);
        return File.AppendAllTextAsync(path, contents, Utf8NoBom, cancellationToken);
    }

    /// <inheritdoc />
    public void DeleteFile(string path) => File.Delete(path);

    /// <inheritdoc />
    public void CreateDirectory(string path) => Directory.CreateDirectory(path);

    /// <inheritdoc />
    public IReadOnlyList<string> EnumerateFiles(string path, string searchPattern, bool recursive)
    {
        if (!Directory.Exists(path))
        {
            return [];
        }

        var options = new EnumerationOptions
        {
            RecurseSubdirectories = recursive,
            MatchCasing = MatchCasing.CaseSensitive,
            AttributesToSkip = 0,
            IgnoreInaccessible = false,
        };

        var files = Directory.EnumerateFiles(path, searchPattern, options).ToList();
        files.Sort(StringComparer.Ordinal);
        return files;
    }

    /// <inheritdoc />
    public Task ReplaceFileAsync(string source, string destination, CancellationToken cancellationToken = default)
    {
        // File.Move(overwrite: true) 在 Windows 上落到 MoveFileEx(MOVEFILE_REPLACE_EXISTING)，
        // 在 Unix 上落到 rename(2)：两者都是"目标要么是旧的、要么是新的"，没有中间态。
        // **不能换成"删目标再移动"**——那中间有一段目标不存在的窗口，
        // 恰好在这时读配置的一方会得到"文件不存在"，而它会走 initial 分支把文件重建一遍。
        File.Move(source, destination, overwrite: true);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<bool> CanWriteAsync(string path, CancellationToken cancellationToken = default)
    {
        if (!File.Exists(path))
        {
            return Task.FromResult(false);
        }

        try
        {
            // 用 FileShare.ReadWrite 打开：别的进程只读着它不算"不可写"，
            // 只有真正独占的句柄才算。判定要试的是"我能不能写"，不是"别人有没有开"。
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
            return Task.FromResult(true);
        }
        catch (UnauthorizedAccessException)
        {
            return Task.FromResult(false);
        }
        catch (IOException)
        {
            return Task.FromResult(false);
        }
    }

    /// <summary>写入前补上父目录，避免"目录不存在"这种与业务无关的失败。</summary>
    private static void EnsureParentDirectory(string path)
    {
        var parent = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(parent))
        {
            Directory.CreateDirectory(parent);
        }
    }
}
