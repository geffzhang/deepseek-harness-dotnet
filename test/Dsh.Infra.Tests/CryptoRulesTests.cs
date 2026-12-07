namespace Dsh.Infra.Tests;

public sealed class CryptoRulesTests
{
    [Fact]
    public void T581Base64EncodesBinaryAndCrossesChunkBoundary()
    {
        Assert.Equal("", CryptoRules.BytesToBase64([]));
        Assert.Equal("AAEC/w==", CryptoRules.BytesToBase64([0, 1, 2, 255]));

        var large = new byte[0x8000 + 3];
        Array.Fill(large, (byte)'a');
        large[^3] = 0;
        large[^2] = 1;
        large[^1] = 255;
        var encoded = CryptoRules.BytesToBase64(large);
        Assert.Equal(large, Convert.FromBase64String(encoded));
        Assert.Equal(((large.Length + 2) / 3) * 4, encoded.Length);
    }

    [Fact]
    public void T582UuidPinsVersionAndVariantBits()
    {
        var bytes = Enumerable.Range(0, 16).Select(index => (byte)index).ToArray();
        Assert.Equal("00010203-0405-4607-8809-0a0b0c0d0e0f", CryptoRules.RandomUuid(() => bytes));

        var allOnes = Enumerable.Repeat((byte)0xff, 16).ToArray();
        Assert.Equal("ffffffff-ffff-4fff-bfff-ffffffffffff", CryptoRules.RandomUuid(() => allOnes));
    }

    [Fact]
    public void T583UuidKeepsAllOtherRandomBytes()
    {
        var bytes = Enumerable.Repeat((byte)0x12, 16).ToArray();
        bytes[6] = 0x3a;
        bytes[8] = 0x7f;
        Assert.Equal("12121212-1212-4a12-bf12-121212121212", CryptoRules.RandomUuid(() => bytes));
    }

    [Fact]
    public void T584UuidRequiresExactlySixteenBytes()
    {
        Assert.Throws<ArgumentException>(() => CryptoRules.RandomUuid(() => []));
        Assert.Throws<ArgumentException>(() => CryptoRules.RandomUuid(() => new byte[17]));
    }
}
