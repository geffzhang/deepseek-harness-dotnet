namespace Dsh.Tools.Fs;

using Dsh.Tools;

/// <summary>
/// 结果期的上下文 diff 计算（上游 <c>fs/tool-fs/src/diff.ts</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>这是「呈现层」的 diff，不是补丁生成器。</b> 存储层返回改动前后的全文，
/// 这一层把它切成「一处改动一张卡片」——每张卡片带
/// <see cref="DiffContext"/> 行上下文，供 UI 画内联块。它与 `patch`／`diff` 工具
/// 的产物不是一个东西：**不产生 <c>---</c>／<c>@@</c> 头，也不做行号**。
/// </para>
/// <para>
/// <b>为什么一 hunk 一张卡片，而不是整份合成一张。</b> 上游原话「matching per-site
/// editor blocks」：散落的多处替换（`replaceAll`）在编辑器里是**几个独立的块**，
/// 合成一张会让「这里有 2 处改动」退化成一整段上下文。
/// </para>
/// <para>
/// <b>算法：Myers 差分 ＋ 上下文合并。</b> 与 <c>diff</c> 包的 <c>structuredPatch</c>
/// 同语义：改动之间相隔不超过 <c>2 × context</c> 行时并入同一 hunk，否则分开。
/// </para>
/// </remarks>
public static class FsResultDiff
{
    /// <summary>每处改动两侧显示的上下文行数（上游 <c>DIFF_CONTEXT</c>）。</summary>
    /// <remarks>
    /// <b>它是公开常量、且被判据直接钉住</b>——因为这个数字会出现在模型看到的
    /// 卡片里，改它等于改模型的输入，不能悄悄变。
    /// </remarks>
    public const int DiffContext = 3;

    /// <summary>算出一处改动一个 <see cref="FileDiff"/>，各带上下文行。</summary>
    /// <param name="path">盖在每条 diff 上的路径（模型看到的 <c>file_path</c>）。</param>
    /// <param name="before">改动前的文本（后端的 LF 归一化 diff 基准）。</param>
    /// <param name="after">改动后的文本，同一基准。</param>
    /// <returns>按文件顺序排列的每处改动；两段文本相同时为空。</returns>
    public static IReadOnlyList<FileDiff> ComputeHunkDiffs(string path, string before, string after)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);

        var oldLines = SplitLines(before);
        var newLines = SplitLines(after);
        var edits = MyersDiff(oldLines, newLines);
        var hunks = GroupHunks(edits, oldLines.Length, newLines.Length, DiffContext);

        var diffs = new List<FileDiff>(hunks.Count);
        foreach (var hunk in hunks)
        {
            var oldPart = new List<string>();
            var newPart = new List<string>();
            for (var index = hunk.Start; index <= hunk.End; index++)
            {
                var edit = edits[index];
                switch (edit.Kind)
                {
                    case EditKind.Equal:
                        // 上下文行两侧都出现。
                        oldPart.Add(oldLines[edit.OldIndex]);
                        newPart.Add(newLines[edit.NewIndex]);
                        break;
                    case EditKind.Delete:
                        oldPart.Add(oldLines[edit.OldIndex]);
                        break;
                    case EditKind.Insert:
                        newPart.Add(newLines[edit.NewIndex]);
                        break;
                    default:
                        throw new InvalidOperationException("unreachable diff edit kind");
                }
            }

            diffs.Add(new FileDiff(
                path,
                oldPart.Count > 0 ? string.Join("\n", oldPart) : null,
                string.Join("\n", newPart)));
        }

        return diffs;
    }

    /// <summary>
    /// 把不透明的 live／重放结果元数据收窄成非空的 diff 列表。
    /// </summary>
    /// <param name="meta">结果元数据。</param>
    /// <returns>校验通过的 hunk；缺失或畸形时返回 <see langword="null"/>。</returns>
    /// <remarks>
    /// <b>畸形返回 <see langword="null"/> 而不是抛。</b> 这段代码在**重放**路径上跑，
    /// 一份手改过或旧版本的会话日志不该让整个会话打不开——呈现层可以退回通用卡片。
    /// </remarks>
    public static IReadOnlyList<FileDiff>? DiffsFromMeta(object? meta)
    {
        if (meta is not Dictionary<string, object?> map)
        {
            return null;
        }

        if (!map.TryGetValue("diffs", out var raw) || raw is not IReadOnlyList<object?> entries || entries.Count == 0)
        {
            return null;
        }

        var diffs = new List<FileDiff>(entries.Count);
        foreach (var entry in entries)
        {
            var diff = AsFileDiff(entry);
            if (diff is null)
            {
                return null;
            }

            diffs.Add(diff);
        }

        return diffs;
    }

    /// <summary>即使 diff 为空也读出操作的文件路径。</summary>
    /// <param name="meta">不透明的持久化结果元数据。</param>
    /// <returns>记录的路径；旧版或畸形元数据时为 <see langword="null"/>。</returns>
    /// <remarks>
    /// <b>为什么它单独存在。</b> 一次「写入了相同内容」的操作产出的 diff 列表是空的，
    /// 但 UI 仍要显示「改了哪个文件」——路径与 hunk 必须能分开读。
    /// </remarks>
    public static string? PathFromMeta(object? meta)
    {
        if (meta is not Dictionary<string, object?> map)
        {
            return null;
        }

        return map.TryGetValue("path", out var raw) && raw is string path && path.Length > 0 ? path : null;
    }

    private static FileDiff? AsFileDiff(object? value)
    {
        if (value is not Dictionary<string, object?> map)
        {
            return null;
        }

        if (!map.TryGetValue("path", out var pathRaw) || pathRaw is not string path)
        {
            return null;
        }

        object? oldRaw = null;
        _ = map.TryGetValue("oldText", out oldRaw);
        if (oldRaw is not null && oldRaw is not string)
        {
            return null;
        }

        if (!map.TryGetValue("newText", out var newRaw) || newRaw is not string newText)
        {
            return null;
        }

        return new FileDiff(path, (string?)oldRaw, newText);
    }

    /// <summary>
    /// 切行：保留「末尾有无换行」的区别。
    /// </summary>
    /// <remarks>
    /// <b><c>"a\n"</c> 与 <c>"a"</c> 是两段不同文本</b>（后者没有结尾换行）。
    /// 用 <see cref="string.Split(char)"/> 会把前者切成末尾的空段、把后者切成一段，
    /// 恰好保留这个区别——但空文本必须切成**零段**而不是一段空串，否则
    /// 「空文件 → 新内容」会多出一个不存在的旧行。
    /// </remarks>
    private static string[] SplitLines(string text)
    {
        if (text.Length == 0)
        {
            return [];
        }

        var parts = text.Split('\n');
        // 以换行结尾时 Split 会多出一个空段；它代表「文件在最后一行后结束」，不是一行内容。
        if (parts.Length > 1 && parts[^1].Length == 0)
        {
            return parts[..^1];
        }

        return parts;
    }

    private enum EditKind
    {
        Equal,
        Delete,
        Insert,
    }

    private readonly record struct Edit(EditKind Kind, int OldIndex, int NewIndex);

    /// <summary>Myers 差分：给出把 <paramref name="oldLines"/> 变成 <paramref name="newLines"/> 的编辑序列。</summary>
    /// <remarks>
    /// <b>为什么需要真差分而不是逐行比对。</b> 逐行比对在「中间插入一行」之后会把
    /// 后面每一行都标成改动——diff 卡片就会把整个文件后半段染红。
    /// Myers 找的是最短编辑脚本，插入只占一行。
    /// </remarks>
    private static List<Edit> MyersDiff(string[] oldLines, string[] newLines)
    {
        var n = oldLines.Length;
        var m = newLines.Length;
        var max = n + m;
        var v = new Dictionary<int, int> { [1] = 0 };
        var trace = new List<Dictionary<int, int>>();

        for (var d = 0; d <= max; d++)
        {
            trace.Add(new Dictionary<int, int>(v));
            for (var k = -d; k <= d; k += 2)
            {
                var down = k == -d || (k != d && v.GetValueOrDefault(k - 1) < v.GetValueOrDefault(k + 1));
                var x = down ? v.GetValueOrDefault(k + 1) : v.GetValueOrDefault(k - 1) + 1;
                var y = x - k;
                while (x < n && y < m && string.Equals(oldLines[x], newLines[y], StringComparison.Ordinal))
                {
                    x++;
                    y++;
                }

                v[k] = x;
                if (x >= n && y >= m)
                {
                    return Backtrack(trace, oldLines, newLines, d);
                }
            }
        }

        return [];
    }

    private static List<Edit> Backtrack(
        List<Dictionary<int, int>> trace,
        string[] oldLines,
        string[] newLines,
        int finalD)
    {
        var edits = new List<Edit>();
        var x = oldLines.Length;
        var y = newLines.Length;

        for (var d = finalD; d > 0; d--)
        {
            var v = trace[d];
            var k = x - y;
            var down = k == -d || (k != d && v.GetValueOrDefault(k - 1) < v.GetValueOrDefault(k + 1));
            var prevK = down ? k + 1 : k - 1;
            var prevX = v.GetValueOrDefault(prevK);
            var prevY = prevX - prevK;

            while (x > prevX && y > prevY)
            {
                x--;
                y--;
                edits.Add(new Edit(EditKind.Equal, x, y));
            }

            if (down)
            {
                y--;
                edits.Add(new Edit(EditKind.Insert, x, y));
            }
            else
            {
                x--;
                edits.Add(new Edit(EditKind.Delete, x, y));
            }
        }

        while (x > 0 && y > 0)
        {
            x--;
            y--;
            edits.Add(new Edit(EditKind.Equal, x, y));
        }

        edits.Reverse();
        return edits;
    }

    private readonly record struct HunkRange(int Start, int End);

    /// <summary>
    /// 把编辑序列切成 hunk：改动之间相隔不超过 <c>2 × context</c> 行时并成一块。
    /// </summary>
    /// <remarks>
    /// <b>这是「一处改动一张卡片」的判据所在。</b> 上限 6 行（2×3）时，
    /// 相隔 12 行的两处改动必须分成两张卡片；而相隔 2 行的两处会并成一张
    /// （中间那 2 行上下文在两张卡片里都会出现，分开反而重复）。
    /// </remarks>
    private static List<HunkRange> GroupHunks(List<Edit> edits, int oldCount, int newCount, int context)
    {
        var hunks = new List<HunkRange>();
        var index = 0;
        while (index < edits.Count)
        {
            // 跳过该 hunk 之前的上下文之外的相等行。
            while (index < edits.Count && edits[index].Kind == EditKind.Equal)
            {
                index++;
            }

            if (index >= edits.Count)
            {
                break;
            }

            // 向前回溯 context 行作为上上下文。
            var start = index;
            var back = 0;
            while (start > 0 && back < context && edits[start - 1].Kind == EditKind.Equal)
            {
                start--;
                back++;
            }

            // 向前推进：吞掉改动，直到「相等行超过 2×context」为止。
            var end = index;
            while (end < edits.Count)
            {
                if (edits[end].Kind != EditKind.Equal)
                {
                    end++;
                    continue;
                }

                var run = 0;
                var probe = end;
                while (probe < edits.Count && edits[probe].Kind == EditKind.Equal)
                {
                    probe++;
                    run++;
                }

                if (probe >= edits.Count)
                {
                    // 尾部相等行：只保留 context 行（end 指向第一行尾部上下文，故 -1）。
                    end = Math.Min(end + context - 1, edits.Count - 1);
                    break;
                }

                if (run > 2 * context)
                {
                    // 间隔够远 ⇒ 本 hunk 到此为止（含 context 行）。
                    end = end + context - 1;
                    break;
                }

                end = probe;
            }

            hunks.Add(new HunkRange(start, Math.Min(end, edits.Count - 1)));
            index = end + 1;
        }

        _ = oldCount;
        _ = newCount;
        return hunks;
    }
}
