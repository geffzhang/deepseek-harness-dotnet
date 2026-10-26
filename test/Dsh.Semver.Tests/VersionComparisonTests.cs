namespace Dsh.Semver.Tests;

/// <summary>
/// 顺序的对照表：上游 `semver.compare` 的符号当期望值，覆盖 SemVer 2.0.0 的那条优先级链
/// （`alpha &lt; alpha.1 &lt; alpha.beta &lt; beta &lt; beta.2 &lt; beta.11 &lt; rc.1 &lt; 正式版`）
/// 以及「构建元数据不参与比较」。
/// </summary>
public sealed class VersionComparisonTests
{
    public static TheoryData<string> ComparisonPairs
    {
        get
        {
            var data = new TheoryData<string>();
            foreach (var row in Golden.Comparisons)
            {
                data.Add(Key(row.Left, row.Right));
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(ComparisonPairs))]
    public void OrdersExactlyLikeUpstream(string pair)
    {
        var row = Golden.Comparisons.Single(candidate => Key(candidate.Left, candidate.Right) == pair);
        var left = SemVer.TryParse(row.Left);
        var right = SemVer.TryParse(row.Right);
        Assert.NotNull(left);
        Assert.NotNull(right);

        Assert.True(row.Sign == Math.Sign(left.CompareTo(right)), $"{row.Left} vs {row.Right}: upstream {row.Sign} / port {Math.Sign(left.CompareTo(right))}");

        // 反对称：反过来比必须是相反号。
        Assert.Equal(-row.Sign, Math.Sign(right.CompareTo(left)));
        Assert.Equal(row.Sign == 0, left.Equals(right));
    }

    private static string Key(string left, string right) => $"{left} <> {right}";
}
