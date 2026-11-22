namespace Dsh.Tools.Tests;

using Dsh.Ai;

/// <summary>
/// DeepSeek API-key 门控的模型发现判据（上游 <c>llm-deepseek-api-key/tests</c> 的 3 条）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 本组的全部价值在"缺"与"坏"的分流。</b> 三条上游判据恰好覆盖三档：
/// 没有 key（含空串）⇒ 空目录；有正确 key ⇒ 目录；key 含换行 ⇒ 抛 <c>INVALID_CREDENTIAL</c>。
/// </para>
/// <para>
/// 判据不查"目录里有什么模型"——那属于 provider 协议层（`Dsh.Ai.DeepSeek`）。
/// 这里只钉"这个门什么时候开、什么时候空、什么时候炸"。
/// </para>
/// </remarks>
public sealed class DeepSeekApiKeyDiscoveryTests
{
    private static readonly IReadOnlyList<string> Catalog = ["deepseek-flash", "deepseek-pro"];

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void HidesModelsWithoutAnApiKey(string? key)
    {
        // 没配、或配了空串：都算"缺"。空串按"缺"处理是刻意的——
        // 环境变量被导出成空值是常见的事，与"从没配过"在意图上是一回事。
        var models = DeepSeekApiKeyDiscovery.Discover(() => key, () => Catalog);

        Assert.Empty(models);
    }

    [Fact]
    public void AdvertisesConfiguredModelsWithAnApiKey()
    {
        var models = DeepSeekApiKeyDiscovery.Discover(() => "fixture-api-key", () => Catalog);

        Assert.Equal(Catalog, models);
    }

    [Fact]
    public void ReportsMalformedCredentialsDuringDiscovery()
    {
        // 含换行的 key：HTTP 头发不出去。这是"配错了"，不是"还没配"——
        // 必须抛，不能静默返回空目录（否则用户会以为这个 provider 没有模型）。
        var error = Assert.Throws<LlmError>(
            () => DeepSeekApiKeyDiscovery.Discover(() => "invalid\nheader", () => Catalog));

        Assert.Equal(LlmErrorCodes.InvalidCredential, error.Code);
    }

    [Fact]
    public void NeverEchoesTheKeyInTheDiagnostic()
    {
        const string secret = "sk-very-secret-value\nbroken";
        var error = Assert.Throws<LlmError>(
            () => DeepSeekApiKeyDiscovery.Discover(() => secret, () => Catalog));

        // key 本身绝不进消息——只报"去哪改"。
        Assert.DoesNotContain("very-secret", error.Message, StringComparison.Ordinal);
        Assert.Contains(DeepSeekApiKeyDiscovery.DefaultApiKeyReference, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void DoesNotInvokeTheCatalogWhenCredentialsAreMissing()
    {
        var catalogCalls = 0;
        DeepSeekApiKeyDiscovery.Discover<int>(() => null, () =>
        {
            catalogCalls += 1;
            return [1, 2, 3];
        });

        // 缺凭据时连目录都不该构造——那通常是一次网络发现。
        Assert.Equal(0, catalogCalls);
    }

    [Fact]
    public void TrimsUsableKeysAndReturnsThem()
    {
        // 首尾空白被规范化掉：手写的 .env 常带行尾空格。
        var key = DeepSeekApiKeyDiscovery.ResolveForDiscovery(() => "  fixture-api-key  ");
        Assert.Equal("fixture-api-key", key);
    }
}
