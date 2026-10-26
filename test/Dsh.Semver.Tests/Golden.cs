using System.Text.Json;

namespace Dsh.Semver.Tests;

/// <summary>一条版本解析对照：上游的 `valid` / `parse().version` / `parse().build` / `isExactPluginVersion`。</summary>
internal sealed record VersionRow(string Input, bool Valid, string? Version, string[] Build, bool Exact);

/// <summary>一条比较对照：上游 `semver.compare(left, right)` 的符号。</summary>
internal sealed record ComparisonRow(string Left, string Right, int Sign);

/// <summary>一条范围对照：某个版本在某个范围、某个 `includePrerelease` 下的结论。</summary>
internal sealed record RangeRow(string Version, string Range, bool IncludePrerelease, bool Satisfies);

/// <summary>
/// `golden/semver-7.8.5.json` 的只读视图。表由 `generate-golden.mjs` 用真的 `semver@7.8.5` 算出，
/// 所以这里一个期望值都不许写——只许读。
/// </summary>
internal static class Golden
{
    private static readonly Lazy<JsonDocument> Table = new(Load);
    private static readonly Lazy<IReadOnlyList<VersionRow>> VersionRows = new(ReadVersions);
    private static readonly Lazy<IReadOnlyList<ComparisonRow>> ComparisonRows = new(ReadComparisons);
    private static readonly Lazy<IReadOnlyList<RangeRow>> RangeRows = new(ReadRanges);

    public static IReadOnlyList<VersionRow> Versions => VersionRows.Value;

    public static IReadOnlyList<ComparisonRow> Comparisons => ComparisonRows.Value;

    public static IReadOnlyList<RangeRow> Ranges => RangeRows.Value;

    public static string GeneratedBy => Table.Value.RootElement.GetProperty("generatedBy").GetString()!;

    /// <summary>上游对两处边界的实测结论（本仓要与它一致，所以不是「我们的意见」）。</summary>
    public static bool Observation(string name) => Table.Value.RootElement.GetProperty("observations").GetProperty(name).GetBoolean();

    private static JsonDocument Load()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "golden", "semver-7.8.5.json");
        if (!File.Exists(path))
        {
            throw new InvalidOperationException($"missing golden semver table: {path}; it is a build item of this test project");
        }

        return JsonDocument.Parse(File.ReadAllBytes(path));
    }

    private static IReadOnlyList<VersionRow> ReadVersions() =>
    [
        .. Table.Value.RootElement.GetProperty("versions").EnumerateArray().Select(row => new VersionRow(
            row.GetProperty("input").GetString()!,
            row.GetProperty("valid").GetBoolean(),
            row.GetProperty("version").GetString(),
            [.. row.GetProperty("build").EnumerateArray().Select(value => value.GetString()!)],
            row.GetProperty("exact").GetBoolean())),
    ];

    private static IReadOnlyList<ComparisonRow> ReadComparisons() =>
    [
        .. Table.Value.RootElement.GetProperty("comparisons").EnumerateArray().Select(row => new ComparisonRow(
            row.GetProperty("left").GetString()!,
            row.GetProperty("right").GetString()!,
            row.GetProperty("sign").GetInt32())),
    ];

    private static IReadOnlyList<RangeRow> ReadRanges() =>
    [
        .. Table.Value.RootElement.GetProperty("ranges").EnumerateArray().Select(row => new RangeRow(
            row.GetProperty("version").GetString()!,
            row.GetProperty("range").GetString()!,
            row.GetProperty("includePrerelease").GetBoolean(),
            row.GetProperty("satisfies").GetBoolean())),
    ];
}
