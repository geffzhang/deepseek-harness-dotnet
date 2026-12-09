namespace Dsh.Infra.Tests;

public sealed class FileSizeTextTests
{
    [Fact]
    public void T769FormatsBytesAndKilobytes()
    {
        Assert.Equal("312B", FileSizeText.Of(312));
        Assert.Equal("4.3KB", FileSizeText.Of(4.25 * 1024));
        Assert.Equal("13KB", FileSizeText.Of(12.5 * 1024));
    }

    [Fact]
    public void T770FormatsMegabytesAndGigabytes()
    {
        Assert.Equal("1.5MB", FileSizeText.Of(1.5 * 1024 * 1024));
        Assert.Equal("13MB", FileSizeText.Of(12.5 * 1024 * 1024));
        Assert.Equal("2.4GB", FileSizeText.Of(2447 * 1024d * 1024));
        Assert.Equal("13GB", FileSizeText.Of(12.5 * 1024d * 1024 * 1024));
    }

    [Fact]
    public void T771RoundsAwayFromZeroAtDecimalAndIntegerBoundaries()
    {
        Assert.Equal("9.5KB", FileSizeText.Of(9.5 * 1024));
        Assert.Equal("10KB", FileSizeText.Of(9.5 * 1024 + 0.5 * 1024));
        Assert.Equal("2.5MB", FileSizeText.Of(2.5 * 1024 * 1024));
    }

    [Fact]
    public void T772UsesBinaryThresholdsNotDecimalOnes()
    {
        Assert.Equal("1000B", FileSizeText.Of(1000));
        Assert.Equal("1.0KB", FileSizeText.Of(1024));
        Assert.Equal("1.0MB", FileSizeText.Of(1024 * 1024));
        Assert.Equal("1.0GB", FileSizeText.Of(1024d * 1024 * 1024));
    }
}
