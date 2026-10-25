namespace Dsh.TestSupport.Normalization;

/// <summary>spill 文件名 → 完整匹配路径的有序映射。</summary>
/// <remarks>
/// 自己写而不是直接用 <see cref="Dictionary{TKey,TValue}"/>，是因为要保两条 JS <c>Map</c> 语义：
/// ① 枚举顺序 = **首次**插入顺序；② 同名重复 <c>set</c> 只更新值，**不移位**。
/// 这两条在这里都有实际意义——刷新回写按枚举顺序重写路径，顺序变了 diff 就变噪声。
/// </remarks>
public sealed class SnapshotSpillPathMap
{
    private readonly List<KeyValuePair<string, string>> _entries = [];

    /// <summary>条目数量。</summary>
    public int Count => _entries.Count;

    /// <summary>按首次插入顺序排列的条目。</summary>
    public IReadOnlyList<KeyValuePair<string, string>> Entries => _entries;

    /// <summary>写入一个条目；同名已存在时就地更新。</summary>
    /// <param name="name">spill 文件名。</param>
    /// <param name="path">完整匹配路径。</param>
    public void Set(string name, string path)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(path);

        for (var index = 0; index < _entries.Count; index++)
        {
            if (string.Equals(_entries[index].Key, name, StringComparison.Ordinal))
            {
                _entries[index] = new KeyValuePair<string, string>(name, path);
                return;
            }
        }

        _entries.Add(new KeyValuePair<string, string>(name, path));
    }

    /// <summary>按文件名取路径，不存在返回 <see langword="null"/>。</summary>
    /// <param name="name">spill 文件名。</param>
    /// <returns>完整路径或 <see langword="null"/>。</returns>
    public string? Get(string name)
    {
        ArgumentNullException.ThrowIfNull(name);

        foreach (var entry in _entries)
        {
            if (string.Equals(entry.Key, name, StringComparison.Ordinal))
            {
                return entry.Value;
            }
        }

        return null;
    }
}
