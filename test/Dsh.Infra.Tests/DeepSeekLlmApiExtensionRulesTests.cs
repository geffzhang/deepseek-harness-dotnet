namespace Dsh.Infra.Tests;

public sealed class DeepSeekLlmApiExtensionRulesTests
{
    [Fact]
    public void T501FieldNamesMustBeNonBlankAndTrimmed()
    {
        Assert.True(DeepSeekLlmApiExtensionRules.IsValidFieldName("dsh_plugin_packages"));
        Assert.False(DeepSeekLlmApiExtensionRules.IsValidFieldName(""));
        Assert.False(DeepSeekLlmApiExtensionRules.IsValidFieldName(" padded"));
        Assert.False(DeepSeekLlmApiExtensionRules.IsValidFieldName("padded "));
    }

    [Fact]
    public async Task T502AcceptAllSettlesEveryCallbackAndRethrowsSingleFailure()
    {
        var marker = new InvalidOperationException("boom");
        var calls = 0;

        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            DeepSeekLlmApiExtensionRules.AcceptAllAsync([
                async () => { await Task.Yield(); calls++; throw marker; },
                async () => { await Task.Yield(); calls++; },
            ]));

        Assert.Same(marker, thrown);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task T503MultipleAcceptFailuresAreAggregated()
    {
        var thrown = await Assert.ThrowsAsync<AggregateException>(() =>
            DeepSeekLlmApiExtensionRules.AcceptAllAsync([
                () => throw new InvalidOperationException("first"),
                () => throw new ArgumentException("second"),
            ]));

        Assert.StartsWith("DeepSeek LLM API extension acceptance failed", thrown.Message);
        Assert.Equal(2, thrown.InnerExceptions.Count);
    }

    [Fact]
    public void T504FailureWarningsAndDuplicateMessageAreStable()
    {
        Assert.True(DeepSeekLlmApiExtensionRules.ShouldWarn(false, false));
        Assert.False(DeepSeekLlmApiExtensionRules.ShouldWarn(true, false));
        Assert.False(DeepSeekLlmApiExtensionRules.ShouldWarn(false, true));

        Assert.Equal(
            "deepseek-llm-api-extensions: field \"dsh_plugin_packages\" is already registered",
            DeepSeekLlmApiExtensionRules.DuplicateFieldMessage("dsh_plugin_packages"));
    }
}
