namespace Dsh.Infra.Fakes;

/// <summary>
/// 内存文件系统。
/// </summary>
/// <remarks>
/// <para>
/// <b>路径按序数比较、区分大小写。</b> 与 Linux 一致。Windows 开发机上"大小写不敏感"
/// 会让 <c>Session.Log</c> 与 <c>session.log</c> 被当成同一个文件，而生产环境（容器里）
/// 它们是两个——这种 bug 只在部署后才出现，是最难查的一类。假实现刻意选择严格的那一侧。
/// </para>
/// <para>
/// <b>分隔符统一折叠成 <c>/</c>。</b> 调用方写 <c>a\b</c> 还是 <c>a/b</c> 都落在同一个键上，
/// 因为本仓的路径文本最终要写进 JSONL，而那里的分隔符必须是确定的。
/// </para>
/// <para>
/// <b>不模拟权限、不模拟磁盘满、不模拟并发写。</b> 这些不是 B0 需要的行为；
/// 需要时再补，而不是现在就猜它们"大概应该怎样"。
/// </para>
/// </remarks>
public sealed class InMemoryFileSystem : IFileSystem
{
    private readonly Dictionary<string, string> _files = new(StringComparer.Ordinal);
    private readonly HashSet<string> _directories = new(StringComparer.Ordinal) { "/" };

    /// <summary>文件内容快照（键为规范化后的路径）。</summary>
    public IReadOnlyDictionary<string, string> Files => _files;

    /// <summary>已创建的目录（规范化后）。</summary>
    public IReadOnlyCollection<string> Directories => _directories;

    /// <summary>写入过多少次，按顺序记录（用于断言"写了几次"这类行为）。</summary>
    public List<string> Writes { get; } = [];

    /// <summary>预置一个文件，不记账到 <see cref="Writes"/>。</summary>
    /// <param name="path">路径。</param>
    /// <param name="contents">内容。</param>
    /// <returns>自身，便于链式构造。</returns>
    public InMemoryFileSystem WithFile(string path, string contents)
    {
        var key = Normalize(path);
        _files[key] = contents;
        EnsureParentDirectories(key);
        return this;
    }

    /// <inheritdoc />
    public bool FileExists(string path) => _files.ContainsKey(Normalize(path));

    /// <inheritdoc />
    public bool DirectoryExists(string path) => _directories.Contains(Normalize(path));

    /// <inheritdoc />
    public Task<string> ReadAllTextAsync(string path, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var key = Normalize(path);
        return _files.TryGetValue(key, out var contents)
            ? Task.FromResult(contents)
            : throw new FileNotFoundException($"no such file: {key}", key);
    }

    /// <inheritdoc />
    public Task WriteAllTextAsync(string path, string contents, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var key = Normalize(path);
        _files[key] = contents;
        Writes.Add(key);
        EnsureParentDirectories(key);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task AppendAllTextAsync(string path, string contents, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var key = Normalize(path);
        _files[key] = _files.TryGetValue(key, out var existing) ? existing + contents : contents;
        Writes.Add(key);
        EnsureParentDirectories(key);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public void DeleteFile(string path)
    {
        var key = Normalize(path);
        if (!_files.Remove(key))
        {
            throw new FileNotFoundException($"no such file: {key}", key);
        }
    }

    /// <inheritdoc />
    public void CreateDirectory(string path) => _directories.Add(Normalize(path));

    /// <inheritdoc />
    public IReadOnlyList<string> EnumerateFiles(string path, string searchPattern, bool recursive)
    {
        var root = Normalize(path);
        var prefix = root == "/" ? "/" : root + "/";

        var matches = new List<string>();
        foreach (var candidate in _files.Keys)
        {
            if (!candidate.StartsWith(prefix, StringComparison.Ordinal))
            {
                continue;
            }

            var relative = candidate[prefix.Length..];
            if (!recursive && relative.Contains('/', StringComparison.Ordinal))
            {
                continue;
            }

            var fileName = relative[(relative.LastIndexOf('/') + 1)..];
            if (Matches(fileName, searchPattern))
            {
                matches.Add(candidate);
            }
        }

        matches.Sort(StringComparer.Ordinal);
        return matches;
    }

    /// <inheritdoc />
    public Task ReplaceFileAsync(string source, string destination, CancellationToken cancellationToken = default)
    {
        var from = Normalize(source);
        var to = Normalize(destination);

        if (!_files.TryGetValue(from, out var contents))
        {
            throw new FileNotFoundException("source file not found", source);
        }

        // 语义与 rename(2) 一致：目标被整体替换、来源消失。
        _files.Remove(from);
        _files[to] = contents;
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<bool> CanWriteAsync(string path, CancellationToken cancellationToken = default) =>
        Task.FromResult(_files.ContainsKey(Normalize(path)) || _directories.Contains(Normalize(path)));

    /// <summary>只支持三种模式：<c>*</c>、<c>*.ext</c>、精确名。多支持一种就多一处不一致。</summary>
    private static bool Matches(string fileName, string searchPattern)
    {
        if (searchPattern == "*")
        {
            return true;
        }

        if (searchPattern.StartsWith("*.", StringComparison.Ordinal))
        {
            return fileName.EndsWith(searchPattern[1..], StringComparison.Ordinal);
        }

        return string.Equals(fileName, searchPattern, StringComparison.Ordinal);
    }

    private void EnsureParentDirectories(string key)
    {
        var index = key.LastIndexOf('/');
        while (index > 0)
        {
            _directories.Add(key[..index]);
            index = key.LastIndexOf('/', index - 1);
        }
    }

    /// <summary>把路径折叠成 <c>/</c> 分隔的规范键。</summary>
    /// <param name="path">原始路径。</param>
    /// <returns>规范键。</returns>
    internal static string Normalize(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);

        var unified = path.Replace('\\', '/');
        var builder = new System.Text.StringBuilder(unified.Length + 1);
        if (!unified.StartsWith('/'))
        {
            builder.Append('/');
        }

        var previousSlash = false;
        foreach (var ch in unified)
        {
            if (ch == '/')
            {
                if (previousSlash)
                {
                    continue;
                }

                previousSlash = true;
            }
            else
            {
                previousSlash = false;
            }

            builder.Append(ch);
        }

        if (builder.Length > 1 && builder[^1] == '/')
        {
            builder.Length--;
        }

        return builder.ToString();
    }
}
