namespace Dsh.Tools;

/// <summary>一条 <c>--numstat</c> 记录（上游 <c>NumstatEntry</c>）。</summary>
/// <param name="Path">相对仓库根、斜杠分隔的路径。</param>
/// <param name="OldPath">检测到重命名时的旧路径；保留原路径的文件没有这一项。</param>
/// <param name="Added">新增行数（二进制文件为 0）。</param>
/// <param name="Deleted">删除行数（二进制文件为 0）。</param>
/// <param name="Binary">是否为二进制文件。</param>
public sealed record NumstatEntry(string Path, string? OldPath, int Added, int Deleted, bool Binary);

/// <summary>
/// <c>git diff-tree --numstat -z</c> 输出的解析（上游
/// <c>deliverables/workspace-changes/src/numstat.ts</c>）。
/// </summary>
/// <remarks>
/// <b>⚠️ 记录以 NUL 结尾，不是换行。</b> 结尾必须有 NUL，否则说明输出被截断——
/// 直接抛而不是"尽力解析"，因为半条记录会静默丢掉一个文件。
/// <para>
/// <b>⚠️ 只有前两个 tab 是字段分隔符。</b> 文件名本身可能含 tab（判据专门钉
/// <c>a\tb.txt</c>），所以第三段之后原样保留、不再切分。
/// </para>
/// <para>
/// <b>⚠️ 重命名记录的形状。</b> 首条记录的 path 为空，紧跟**两条**独立记录：旧路径、新路径。
/// 少一段就是 <c>malformed numstat rename record</c>。
/// </para>
/// <para>
/// <b>形状差：<c>Number()</c> 的容错。</b> 上游对非数字字段得到 <c>NaN</c>（类型仍是 number）；
/// C# 的 <c>int</c> 装不下 NaN。判据只喂合法数字与二进制哨兵 <c>-</c>，这里用
/// <c>int.TryParse</c>、失败取 0——比让 NaN 流出去更安全，且不改变判据覆盖的任何结果。
/// </para>
/// </remarks>
public static class NumstatParser
{
    /// <summary>解析完整的 numstat 输出。</summary>
    /// <param name="output"> <c>git diff-tree -r -M -z --numstat</c> 的完整 stdout。</param>
    /// <returns>按 git 输出顺序排列的记录。</returns>
    /// <exception cref="FormatException">输出被截断或记录畸形。</exception>
    public static IReadOnlyList<NumstatEntry> Parse(string output)
    {
        var queue = new List<string>(output.Split('\0'));
        if (queue.Count == 0 || queue[^1] != string.Empty)
        {
            throw new FormatException("numstat output is not NUL-terminated");
        }

        queue.RemoveAt(queue.Count - 1);

        var entries = new List<NumstatEntry>();
        var cursor = 0;
        while (cursor < queue.Count)
        {
            var record = queue[cursor];
            cursor += 1;

            // 只有前两个 tab 分隔字段；文件名保留自己的 tab。
            var first = record.IndexOf('\t', StringComparison.Ordinal);
            var second = first < 0 ? -1 : record.IndexOf('\t', first + 1);
            if (second < 0)
            {
                throw new FormatException($"malformed numstat record: {record}");
            }

            var added = record[..first];
            var deleted = record[(first + 1)..second];
            var path = record[(second + 1)..];

            var target = path;
            string? oldPath = null;
            if (target.Length == 0)
            {
                if (cursor + 1 >= queue.Count)
                {
                    throw new FormatException("malformed numstat rename record");
                }

                oldPath = queue[cursor];
                target = queue[cursor + 1];
                cursor += 2;
            }

            var binary = added == "-";
            entries.Add(new NumstatEntry(
                target,
                oldPath,
                binary ? 0 : ParseCount(added),
                binary ? 0 : ParseCount(deleted),
                binary));
        }

        return entries;
    }

    private static int ParseCount(string text) =>
        int.TryParse(text, System.Globalization.NumberStyles.Integer,
            System.Globalization.CultureInfo.InvariantCulture, out var value)
            ? value
            : 0;
}
