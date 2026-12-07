namespace Dsh.Infra;

/// <summary>一个带完整字节的编码候选。</summary>
public interface IEncodedCandidate
{
    /// <summary>编码后字节数。</summary>
    int ByteLength { get; }
}

/// <summary>惰性候选执行的结果：首个合格项，或全数超标时的最小项。</summary>
public sealed record EncodingSelection<T>(T? Candidate, T? Smallest) where T : class, IEncodedCandidate
{
    /// <summary>是否所有候选都超过字节目标。</summary>
    public bool Exhausted => Candidate is null;
}

/// <summary>图片编码阶梯的纯规则。</summary>
public static class ImageEncodingRules
{
    /// <summary>共享质量阶梯（高到低）。</summary>
    public static IReadOnlyList<int> Qualities { get; } = [85, 75, 60];

    /// <summary>WebP 固定 effort。</summary>
    public const int WebpEffort = 0;

    /// <summary>按优先级执行惰性编码候选，首个合格即停。</summary>
    public static async Task<EncodingSelection<T>> FirstWithinLimit<T>(
        IReadOnlyList<Func<Task<T>>> attempts,
        int maxBytes) where T : class, IEncodedCandidate
    {
        ArgumentNullException.ThrowIfNull(attempts);
        if (attempts.Count == 0) throw new ArgumentException("image encoding requires at least one candidate");

        var smallest = await attempts[0]().ConfigureAwait(false);
        if (smallest.ByteLength <= maxBytes) return new EncodingSelection<T>(smallest, null);

        for (var index = 1; index < attempts.Count; index += 1)
        {
            var candidate = await attempts[index]().ConfigureAwait(false);
            if (candidate.ByteLength <= maxBytes) return new EncodingSelection<T>(candidate, null);
            if (candidate.ByteLength < smallest.ByteLength) smallest = candidate;
        }
        return new EncodingSelection<T>(null, smallest);
    }

    /// <summary>结果是否为「全数超标」。</summary>
    public static bool IsExhausted<T>(EncodingSelection<T> selection) where T : class, IEncodedCandidate
    {
        ArgumentNullException.ThrowIfNull(selection);
        return selection.Candidate is null;
    }
}
