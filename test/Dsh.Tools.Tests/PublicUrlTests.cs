namespace Dsh.Tools.Tests;

/// <summary>
/// 对外公布根 URL 解析判据（上游 <c>bundle/web-app/tests/public-url.spec.ts</c> 2 条 it 全落）。
/// </summary>
/// <remarks>
/// <b>⚠️ 判据钉的是 <c>href</c>，C# 等价物是 <see cref="Uri.AbsoluteUri"/>。</b>
/// 形状差：<c>URL.parse</c> 对不可解析串返回 null，<c>Uri</c> 抛异常 —— 实现用
/// <c>Uri.TryCreate</c> 的 bool 表达"不可解析"。
/// </remarks>
public sealed class PublicUrlTests
{
    [Theory]
    [InlineData("https://app.example", "https://app.example/")]
    [InlineData("https://app.example/ui", "https://app.example/ui/")]
    [InlineData("https://app.example:8443/ui", "https://app.example:8443/ui/")]
    [InlineData("https://[::1]:8443/ui", "https://[::1]:8443/ui/")]
    [InlineData("HTTPS://app.example/UI", "https://app.example/UI/")]
    public void AcceptsCanonicalRootsAndNormalizesAMissingTrailingSlash(string value, string expectedHref)
    {
        Assert.Equal(expectedHref, PublicUrl.Parse(value).AbsoluteUri);
    }

    [Theory]
    // 每个拒绝分支一行；空白检查先于 scheme 检查。
    [InlineData("/web/ui", "publicUrl must be an absolute http or https URL of the form")]
    [InlineData("https://app.example/ui ", "publicUrl must not contain ASCII whitespace or control characters")]
    [InlineData("https://app.example/ui?x=1", "publicUrl must not include a query or fragment")]
    [InlineData("https:///ui", "publicUrl must name a host after http:// or https://")]
    [InlineData("https://user@example.com/", "publicUrl must not include credentials")]
    public void RejectsHazardousRootsNamingTheReason(string value, string message)
    {
        var error = Assert.Throws<ArgumentException>(() => PublicUrl.Parse(value));
        Assert.Contains(message, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RejectsAnUnparseableRootWithTheGenericMessage()
    {
        var error = Assert.Throws<ArgumentException>(() => PublicUrl.Parse("https://[broken/"));
        Assert.Contains("must be an absolute http or https URL", error.Message, StringComparison.Ordinal);
    }
}
