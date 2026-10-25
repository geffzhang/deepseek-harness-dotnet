namespace Dsh.TestSupport.Tests.Normalization;

using Dsh.TestSupport.Json;
using Dsh.TestSupport.Normalization;

/// <summary><c>sourceEventSeqs</c> 区间编码。</summary>
public sealed class SeqRangesTests
{
    [Fact]
    public void Encode_WhenRunIsThreeOrLonger_ShouldCollapseToInclusivePair()
    {
        Assert.Equal("[[1,3]]", SeqRanges.Encode([1L, 2L, 3L]).ToCompactJson());
        Assert.Equal("[[1,4],9]", SeqRanges.Encode([1L, 2L, 3L, 4L, 9L]).ToCompactJson());
    }

    [Fact]
    public void Encode_WhenRunIsShorterThanThree_ShouldKeepSingleValues()
    {
        // [7,7] 比 7 占更多字节——压缩反而变大，所以两连不算盈利。
        Assert.Equal("[7,8]", SeqRanges.Encode([7L, 8L]).ToCompactJson());
        Assert.Equal("[7]", SeqRanges.Encode([7L]).ToCompactJson());
    }

    [Fact]
    public void Encode_WhenValuesAreNotStrictlyIncreasing_ShouldReturnThemVerbatim()
    {
        // 上游在这里**不报错**：非单调不是本函数的责任，它只负责不压缩。
        Assert.Equal("[3,1,2]", SeqRanges.Encode([3L, 1L, 2L]).ToCompactJson());
    }

    [Fact]
    public void Decode_WhenRangesAndSinglesInterleave_ShouldExpandInOrder()
    {
        var decoded = SeqRanges.Decode(JsonValue.Parse("[[1,3],5,6,[9,10]]"));

        Assert.Equal("[1,2,3,5,6,9,10]", decoded.ToCompactJson());
    }

    [Fact]
    public void Decode_WhenGivenAlreadyExpandedArray_ShouldBeIdentity()
    {
        // golden 里的 sourceEventSeqs 已是展开态，再解码必须不变——幂等的基础。
        var encoded = JsonValue.Parse("[1,2,3,5,6,9,10]");

        Assert.Equal("[1,2,3,5,6,9,10]", SeqRanges.Decode(encoded).ToCompactJson());
    }

    [Fact]
    public void Decode_WhenNumberUsesExponentSpelling_ShouldTreatItAsItsNumericValue()
    {
        // 上游拿到的值已经是 double：1e3 就是 1000，Number.isSafeInteger(1000) 为真。
        // 若这里按"源拼写不是整数文本"拒绝，就会与上游分叉。
        Assert.Equal("[1000]", SeqRanges.Decode(JsonValue.Parse("[1e3]")).ToCompactJson());
    }

    [Theory]
    [InlineData("""{"a":1}""", "sourceEventSeqs must be an array")]
    [InlineData("[-1]", "sourceEventSeqs must contain non-negative safe integers")]
    [InlineData("[1.5]", "sourceEventSeqs must contain non-negative safe integers")]
    [InlineData("[9007199254740993]", "sourceEventSeqs must contain non-negative safe integers")]
    [InlineData("[[1],[2]]", "sourceEventSeqs range entries must be [start, end] pairs")]
    [InlineData("[[5,3]]", "sourceEventSeqs ranges require start <= end")]
    [InlineData("[[1,3],2]", "sourceEventSeqs ranges must be strictly increasing")]
    public void Decode_WhenStorageFormIsInvalid_ShouldThrow(string source, string expectedMessage)
    {
        var error = Assert.Throws<SessionLogFixtureException>(
            () => SeqRanges.Decode(JsonValue.Parse(source)));

        Assert.Equal(expectedMessage, error.Message);
    }

    [Fact]
    public void Decode_WhenExpandedCountExceedsMaxEntries_ShouldThrow()
    {
        var error = Assert.Throws<SessionLogFixtureException>(
            () => SeqRanges.Decode(JsonValue.Parse("[[1,10]]"), maxEntries: 5));

        Assert.Equal("sourceEventSeqs range exceeds its event sequence", error.Message);
    }
}
