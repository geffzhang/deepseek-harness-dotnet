namespace Dsh.Session.Format.Tests;

using Dsh.Cosmokit;

/// <summary>规范日志文件名 —— 上游 <c>filename.spec.ts</c> 的逐条对等物。</summary>
/// <remarks>
/// 两条上游用例在这里变成两条。区别只有"哪些非法输入造不出来"：
/// <c>-0</c>、<c>1.5</c>、<c>MAX_SAFE_INTEGER + 1</c> 里只有最后一条能用一个
/// <see langword="long"/> 表达出来，另外两条被参数类型挡在门外（`C125`）。
/// </remarks>
public sealed class SessionFormatLogFilenameTests
{
    [Fact]
    public void NamesGenerationZeroWithoutAVersionComponent()
    {
        Assert.Equal("session.jsonl", SessionFormatLogFilename.For(0));
        Assert.Equal("session.v1.jsonl", SessionFormatLogFilename.For(1));
        Assert.Equal("session.v27.jsonl", SessionFormatLogFilename.For(27));

        // 负版本被拒；`-0` 与 `1.5` 在本仓不可达（参数是 long）。
        Assert.Contains(
            "non-negative safe integer",
            Assert.Throws<SessionFormatException>(() => SessionFormatLogFilename.For(-1)).Message,
            StringComparison.Ordinal);
        Assert.Contains(
            "non-negative safe integer",
            Assert.Throws<SessionFormatException>(
                () => SessionFormatLogFilename.For(SessionFormatJson.MaxSafeInteger + 1)).Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public void ParsesOnlyCanonicalRawGenerationNames()
    {
        Assert.Equal(Optional<long>.Of(0), SessionFormatLogFilename.Parse("session.jsonl"));
        Assert.Equal(Optional<long>.Of(1), SessionFormatLogFilename.Parse("session.v1.jsonl"));
        Assert.Equal(Optional<long>.Of(27), SessionFormatLogFilename.Parse("session.v27.jsonl"));
        Assert.False(SessionFormatLogFilename.Parse("session.v9007199254740992.jsonl").HasValue);

        foreach (var name in new[]
        {
            "session.v0.jsonl",
            "session.v01.jsonl",
            "session.V1.jsonl",
            "session.v1.backup.jsonl",
            "session.migration.deadbeef.tmp.jsonl",
            "session.v1.jsonl.zstd",
            "session.1.jsonl",
        })
        {
            Assert.False(SessionFormatLogFilename.Parse(name).HasValue);
        }

        // JS 的 `$`（无 m 标志）不接受末尾换行；.NET 的 `$` 接受。
        // 这里用 `\z`，所以这一条也必须被拒。
        Assert.False(SessionFormatLogFilename.Parse("session.jsonl\n").HasValue);
    }
}
