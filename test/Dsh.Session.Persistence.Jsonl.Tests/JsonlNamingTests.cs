namespace Dsh.Session.Persistence.Jsonl.Tests;

using Dsh.Cosmokit;
using Dsh.Session.Persistence.Jsonl;

/// <summary>世代文件名与压缩后缀（上游 <c>format.ts</c> 的名字半边）。</summary>
public sealed class JsonlNamingTests
{
    /// <summary>纯文本的日志后缀不带任何压缩段。</summary>
    [Fact]
    public void PlaintextSuffixIsBareJsonl()
    {
        Assert.Equal(string.Empty, JsonlNaming.CompressionSuffix(JsonlCompression.None));
        Assert.Equal(".jsonl", JsonlNaming.LogSuffix(JsonlCompression.None));
    }

    /// <summary>zstd 的后缀是 <c>.zstd</c>，接在 <c>.jsonl</c> 之后。</summary>
    [Fact]
    public void ZstdSuffixTrailsTheJsonlExtension()
    {
        Assert.Equal(".zstd", JsonlNaming.CompressionSuffix(JsonlCompression.Zstd));
        Assert.Equal(".jsonl.zstd", JsonlNaming.LogSuffix(JsonlCompression.Zstd));
    }

    /// <summary>第 0 代保留历史名，之后每代带小写数字段（上游注释逐字）。</summary>
    [Fact]
    public void GenerationZeroKeepsTheHistoricName()
    {
        Assert.Equal("session.jsonl", JsonlNaming.GenerationLogFilename(0, JsonlCompression.None));
        Assert.Equal("session.v1.jsonl", JsonlNaming.GenerationLogFilename(1, JsonlCompression.None));
        Assert.Equal("session.v4.jsonl", JsonlNaming.GenerationLogFilename(4, JsonlCompression.None));
    }

    /// <summary>压缩后缀接在世代名之后，顺序不能反。</summary>
    [Fact]
    public void CompressionSuffixFollowsTheGenerationSegment()
    {
        Assert.Equal("session.v4.jsonl.zstd", JsonlNaming.GenerationLogFilename(4, JsonlCompression.Zstd));
        Assert.Equal("session.jsonl.zstd", JsonlNaming.GenerationLogFilename(0, JsonlCompression.Zstd));
    }

    /// <summary>规范名在对应编码下解析回版本号。</summary>
    [Fact]
    public void ParsesCanonicalNamesForTheirOwnEncoding()
    {
        Assert.Equal(Optional<long>.Of(0), JsonlNaming.ParseGenerationLogFilename("session.jsonl", JsonlCompression.None));
        Assert.Equal(Optional<long>.Of(1), JsonlNaming.ParseGenerationLogFilename("session.v1.jsonl", JsonlCompression.None));
        Assert.Equal(Optional<long>.Of(0), JsonlNaming.ParseGenerationLogFilename("session.jsonl.zstd", JsonlCompression.Zstd));
        Assert.Equal(Optional<long>.Of(1), JsonlNaming.ParseGenerationLogFilename("session.v1.jsonl.zstd", JsonlCompression.Zstd));
    }

    /// <summary>
    /// 编码不匹配时先被后缀挡掉，不会落进世代名规则。
    /// </summary>
    /// <remarks>
    /// 纯文本模式下 <c>session.v1.jsonl.zstd</c> 不以空串结尾（空串恒成立）——它确实
    /// 进得了世代名规则，由那份规则判"不是规范名"。zstd 模式下反过来：剥掉 <c>.zstd</c>
    /// 之后是规范名。两边都必须答"不是这一代的日志"，但**理由不同**，
    /// 所以这里逐条钉住结论而不是只钉一边。
    /// </remarks>
    [Fact]
    public void RefusesNamesBelongingToTheOtherEncoding()
    {
        Assert.Equal(Optional<long>.Unset, JsonlNaming.ParseGenerationLogFilename("session.v1.jsonl.zstd", JsonlCompression.None));
        Assert.Equal(Optional<long>.Unset, JsonlNaming.ParseGenerationLogFilename("session.v1.jsonl", JsonlCompression.Zstd));
    }

    /// <summary>非规范名一律拒，不猜（前导零、大小写、显式 v0、备份、迁移中间态）。</summary>
    /// <param name="filename">候选名。</param>
    [Theory]
    [InlineData("session.v0.jsonl")]
    [InlineData("session.v01.jsonl")]
    [InlineData("session.V1.jsonl")]
    [InlineData("session.v1.backup.jsonl")]
    [InlineData("session.migration.deadbeef.tmp.jsonl")]
    [InlineData("session.jsonl.bak")]
    [InlineData("session")]
    [InlineData("other.v1.jsonl")]
    public void RefusesNoncanonicalNames(string filename) =>
        Assert.Equal(Optional<long>.Unset, JsonlNaming.ParseGenerationLogFilename(filename, JsonlCompression.None));

    /// <summary>空文件名不崩，答"不是日志"。</summary>
    [Fact]
    public void EmptyNameIsNotAGeneration()
    {
        Assert.Equal(Optional<long>.Unset, JsonlNaming.ParseGenerationLogFilename(string.Empty, JsonlCompression.None));
        Assert.Equal(Optional<long>.Unset, JsonlNaming.ParseGenerationLogFilename(string.Empty, JsonlCompression.Zstd));
    }
}
