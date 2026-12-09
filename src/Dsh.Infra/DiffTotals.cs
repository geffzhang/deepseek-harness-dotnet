namespace Dsh.Infra;

/// <summary>一次文件变更的显示文本；path 只作标题，不参与计数。</summary>
public sealed record DiffHunk(string Path, string? OldText, string NewText);

/// <summary>一次展示 diff 的增删计数。</summary>
public sealed record DiffChangeTotals(int Added, int Removed);

/// <summary>DiffBlock 的增删计数：有界精确匹配，超限按整片替换回退。</summary>
public static class DiffTotals
{
    private const int MaxEditLength = 256;

    /// <summary>跨 hunks 累加新增与删除行。</summary>
    public static DiffChangeTotals Of(IReadOnlyList<DiffHunk> hunks)
    {
        ArgumentNullException.ThrowIfNull(hunks);
        var added = 0;
        var removed = 0;
        foreach (var hunk in hunks)
        {
            var change = Count(ContentLines(hunk.OldText ?? string.Empty), ContentLines(hunk.NewText));
            added += change.Added;
            removed += change.Removed;
        }
        return new DiffChangeTotals(added, removed);
    }

    /// <summary>空文本零行；单个末尾换行是终止符而不是额外空行，内部空行保留。</summary>
    private static string[] ContentLines(string text)
    {
        if (text.Length == 0) return [];
        var body = text.EndsWith('\n') ? text[..^1] : text;
        return body.Split('\n');
    }

    private static DiffChangeTotals Count(string[] before, string[] after)
    {
        var (found, distance, k, x, trace) = Search(before, after);
        if (!found)
            return new DiffChangeTotals(after.Length, before.Length);

        var added = 0;
        var removed = 0;
        var off = MaxEditLength + 1;
        var currentX = x;
        var currentY = x - k;
        var currentK = k;
        for (var d = distance; d > 0; d -= 1)
        {
            var previous = trace[d];
            int previousK;
            if (currentK == -d
                || (currentK != d && previous[off + currentK - 1] < previous[off + currentK + 1]))
                previousK = currentK + 1;
            else
                previousK = currentK - 1;
            var previousX = previous[off + previousK];
            var previousY = previousX - previousK;

            while (currentX > previousX && currentY > previousY)
            {
                currentX -= 1;
                currentY -= 1;
            }
            if (currentX == previousX)
            {
                added += 1;
                currentY -= 1;
            }
            else
            {
                removed += 1;
                currentX -= 1;
            }
            currentX = previousX;
            currentY = previousY;
            currentK = previousK;
        }
        return new DiffChangeTotals(added, removed);
    }

    private static (bool Found, int Distance, int K, int X, int[][] Trace) Search(string[] before, string[] after)
    {
        var off = MaxEditLength + 1;
        var v = new int[MaxEditLength * 2 + 3];
        v[off + 1] = 0;
        var trace = new int[MaxEditLength + 1][];
        for (var d = 0; d <= MaxEditLength; d += 1)
        {
            trace[d] = (int[])v.Clone();
            for (var k = -d; k <= d; k += 2)
            {
                int x;
                if (k == -d || (k != d && v[off + k - 1] < v[off + k + 1]))
                    x = v[off + k + 1];
                else
                    x = v[off + k - 1] + 1;
                var y = x - k;
                while (x < before.Length && y < after.Length && before[x] == after[y])
                {
                    x += 1;
                    y += 1;
                }
                v[off + k] = x;
                if (x >= before.Length && y >= after.Length)
                    return (true, d, k, x, trace);
            }
        }
        return (false, 0, 0, 0, trace);
    }
}
