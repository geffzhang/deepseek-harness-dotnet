namespace Dsh.Tools;

/// <summary>可被 <see cref="SubsequenceRanker.RankByName{T}"/> 排序的具名候选项。</summary>
public interface INamedRankItem
{
    /// <summary>主搜索键（菜单名）。</summary>
    string Name { get; }

    /// <summary>次搜索键（本地化显示标签）；缺席时只按 Name 匹配。</summary>
    string? Label { get; }
}

/// <summary>
/// `/` 菜单候选的共享排序（上游 <c>client/ui-primitives/src/rank-by-name.ts</c>）：
/// query 必须是候选名或显示标签的**大小写不敏感有序子序列**；前缀命中优先，其次是最强对齐分，
/// 最后是输入顺序。
/// </summary>
/// <remarks>
/// <b>⚠️ 对齐分是一次 O(name × query) 的 DP，不是简单的最长公共子序列。</b>
/// 边界（名字开头、`-`/`_` 之后）与相邻命中加权，跳过的字符按位置扣分；同一个字符可以
/// 分别按"相邻"和"跳字"两条路径对齐，取更强的那条。手写贪心会在
/// `aab` vs `ab`（相邻 vs 跳字）这类输入上排错——那是判据专门钉的。
/// <para>
/// <b>⚠️ 空 query 返回输入列表本身（同一引用），不是副本。</b> 上游判据用
/// <c>toBe(items)</c> 钉这一点；这里返回同一个 <see cref="IReadOnlyList{T}"/> 引用。
/// </para>
/// <para>
/// <b>⚠️ score 只比大小、不作为对外契约。</b> 具体数字是内部权重，判据钉的是排序后果
/// （哪个在前），不是某个分数常量。
/// </para>
/// </remarks>
public static class SubsequenceRanker
{
    private sealed record Ranked<T>(T Item, int Index, bool Prefix, double Score);

    /// <summary>名字开头或分隔符之后的命中额外加分。</summary>
    private static int BoundaryBonus(string name, int index) =>
        index == 0 || name[index - 1] is '-' or '_' ? 8 : 0;

    /// <summary>
    /// 求最强有序子序列对齐分；query 不是 name 的子序列时返回 <see langword="null"/>。
    /// </summary>
    private static double? AlignmentScore(string name, string query)
    {
        if (query.Length > name.Length) return null;
        var noMatch = double.NegativeInfinity;

        var previous = new double[name.Length];
        Array.Fill(previous, noMatch);
        for (var index = 0; index < name.Length; index += 1)
        {
            if (name[index] == query[0])
            {
                previous[index] = 1 + BoundaryBonus(name, index) - index;
            }
        }

        for (var queryIndex = 1; queryIndex < query.Length; queryIndex += 1)
        {
            var current = new double[name.Length];
            Array.Fill(current, noMatch);
            var left = noMatch;
            var leftLeft = noMatch;
            var bestGapped = noMatch;
            for (var index = 0; index < previous.Length; index += 1)
            {
                var prior = previous[index];
                if (leftLeft != noMatch)
                {
                    bestGapped = Math.Max(bestGapped, leftLeft + index - 2);
                }

                if (name[index] == query[queryIndex])
                {
                    var bonus = 1 + BoundaryBonus(name, index);
                    var score = noMatch;
                    if (left != noMatch)
                    {
                        score = left + bonus + 4; // 相邻接续
                    }

                    if (bestGapped != noMatch)
                    {
                        score = Math.Max(score, bestGapped + bonus + 1 - index); // 跳字接续
                    }

                    current[index] = score;
                }

                leftLeft = left;
                left = prior;
            }

            previous = current;
        }

        var best = noMatch;
        foreach (var score in previous)
        {
            best = Math.Max(best, score);
        }

        return best == noMatch ? null : best;
    }

    /// <summary>按菜单 query 排序候选项。</summary>
    /// <typeparam name="T">保留原类型与载荷（返回的仍是原对象）。</typeparam>
    /// <param name="items">源顺序的候选。</param>
    /// <param name="rawQuery">触发符之后键入的文本（大小写不敏感）。</param>
    /// <returns>匹配项：前缀优先、分数降序、同源顺序；空 query 返回 <paramref name="items"/> 本身。</returns>
    public static IReadOnlyList<T> RankByName<T>(IReadOnlyList<T> items, string rawQuery)
        where T : INamedRankItem
    {
        var query = rawQuery.ToLowerInvariant();
        if (query.Length == 0) return items;

        var ranked = new List<Ranked<T>>();
        for (var index = 0; index < items.Count; index += 1)
        {
            var item = items[index];
            string[] keys = item.Label is null ? [item.Name] : [item.Name, item.Label];
            var prefix = false;
            double? score = null;
            foreach (var key in keys)
            {
                var lower = key.ToLowerInvariant();
                var keyScore = AlignmentScore(lower, query);
                if (keyScore is null) continue;
                prefix |= lower.StartsWith(query, StringComparison.Ordinal);
                score = score is null ? keyScore : Math.Max(score.Value, keyScore.Value);
            }

            if (score is not null)
            {
                ranked.Add(new Ranked<T>(item, index, prefix, score.Value));
            }
        }

        // index 是最终 tiebreaker，所以不依赖 List.Sort 的稳定性。
        ranked.Sort((l, r) =>
        {
            var byPrefix = r.Prefix.CompareTo(l.Prefix);
            if (byPrefix != 0) return byPrefix;
            var byScore = r.Score.CompareTo(l.Score);
            return byScore != 0 ? byScore : l.Index.CompareTo(r.Index);
        });
        return ranked.Select(match => match.Item).ToArray();
    }
}
