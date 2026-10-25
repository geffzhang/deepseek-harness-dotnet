namespace Dsh.Ai.Tests;

using Dsh.Ai;

/// <summary>API key 判定与消息创建的行为测试。</summary>
public sealed class ApiKeyTests
{
    [Fact]
    public void NormalizeApiKey_WhenValueIsEmpty_ShouldReportEmpty()
    {
        Assert.Equal(ApiKeyRejection.Empty, ApiKeys.NormalizeApiKey(string.Empty).Reason);
    }

    [Theory]
    [InlineData("   ")]
    [InlineData("\t\n")]
    [InlineData("\u00a0")]
    [InlineData("\ufeff")]
    public void NormalizeApiKey_WhenOnlyJsWhitespace_ShouldReportEmpty(string raw)
    {
        // 用的是 JS 的 trim 集合：\u00a0 与 \ufeff 在 JS 里都是空白，在 .NET 里后者不是。
        Assert.Equal(ApiKeyRejection.Empty, ApiKeys.NormalizeApiKey(raw).Reason);
    }

    [Fact]
    public void NormalizeApiKey_ShouldTrimSilentlyAroundALegalKey()
    {
        var check = ApiKeys.NormalizeApiKey("  sk-abc123  ");

        Assert.True(check.Ok);
        Assert.Equal("sk-abc123", check.Value);
    }

    [Fact]
    public void NormalizeApiKey_WhenValueCarriesASpace_ShouldReject()
    {
        Assert.Equal(ApiKeyRejection.IllegalCharacters, ApiKeys.NormalizeApiKey("sk abc").Reason);
    }

    [Theory]
    [InlineData("sk-é")]
    [InlineData("sk-\u007f")]
    [InlineData("sk-\u0000")]
    public void NormalizeApiKey_WhenValueCarriesAnUncarriableCharacter_ShouldReject(string raw)
    {
        Assert.Equal(ApiKeyRejection.IllegalCharacters, ApiKeys.NormalizeApiKey(raw).Reason);
    }

    [Fact]
    public void AssertUsableApiKey_WhenKeyIsLegal_ShouldReturnItTrimmed()
    {
        Assert.Equal("sk-abc", ApiKeys.AssertUsableApiKey(" sk-abc ", "dsh-ai", "DEEPSEEK_API_KEY"));
    }

    [Fact]
    public void AssertUsableApiKey_WhenKeyIsBlank_ShouldNameTheReferenceAndTheFix()
    {
        var error = Assert.Throws<LlmError>(
            () => ApiKeys.AssertUsableApiKey("  ", "dsh-ai", "DEEPSEEK_API_KEY"));

        Assert.Equal(LlmErrorCodes.InvalidCredential, error.Code);
        Assert.Contains("DEEPSEEK_API_KEY", error.Message, StringComparison.Ordinal);
        Assert.Contains("is blank", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AssertUsableApiKey_WhenKeyHasIllegalCharacters_ShouldNeverEchoTheKey()
    {
        var error = Assert.Throws<LlmError>(
            () => ApiKeys.AssertUsableApiKey("sk-secret value", "dsh-ai", "DEEPSEEK_API_KEY"));

        // 把秘密的任何一段回显进日志或界面，正是这条诊断要避免的那件事。
        Assert.DoesNotContain("secret", error.Message, StringComparison.Ordinal);
        Assert.Contains("no HTTP header can carry", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void NewMessageId_ShouldBeALowercaseUuidV4()
    {
        var id = Messages.NewMessageId().Value;

        Assert.Equal(36, id.Length);
        Assert.Equal(id.ToLowerInvariant(), id);
        Assert.True(Guid.TryParse(id, out _));
        // 会话日志里存的就是这个字符串，归一化器靠这个形状识别"这是随机 id"。
        Assert.Equal('4', id[14]);
    }

    [Fact]
    public void CreateSystemMessage_WhenTextIsEmpty_ShouldProduceNoBlocks()
    {
        // 空文本块会让适配器发一段空 content；空列表能让它整条省掉。
        Assert.Empty(Messages.CreateSystemMessage(string.Empty).Content);
    }

    [Fact]
    public void CreateSystemMessage_WhenTextIsPresent_ShouldProduceASingleTextBlock()
    {
        var message = Messages.CreateSystemMessage("you are dsh");

        var block = Assert.IsType<TextBlock>(Assert.Single(message.Content));
        Assert.Equal("you are dsh", block.Text);
        Assert.Equal(MessageRoles.System, message.Role);
        Assert.Equal("system-prompt", message.Source.Kind);
    }

    [Fact]
    public void CreateToolResultMessage_ShouldTagTheRoleAndTheCall()
    {
        var callId = new ToolCallId("call-1");
        var message = Messages.CreateToolResultMessage(callId, [new TextBlock("ok")], isError: true);

        Assert.Equal(MessageRoles.Tool, message.Role);
        Assert.Equal(callId, message.ToolCallId);
        Assert.True(message.IsError);
        Assert.Equal(callId, Assert.IsType<ToolMessageSource>(message.Source).CallId);
    }

    [Fact]
    public void CreateAssistantMessage_ShouldFixTheSourceKindToModel()
    {
        var message = Messages.CreateAssistantMessage([new TextBlock("hi")], "deepseek", "chat");

        Assert.Equal("model", message.Source.Kind);
        Assert.Equal("deepseek", message.Source.Provider);
    }

    [Fact]
    public void Message_ShouldKeepItsIdentityAcrossAContentRewrite()
    {
        var original = Messages.CreateUserMessage([new TextBlock("a")]);
        var rewritten = original with { Content = [new TextBlock("b")] };

        // 身份跨所有表示边界保持稳定；内容重写不许换 id。
        Assert.Equal(original.Id, rewritten.Id);
        Assert.Equal("b", Assert.IsType<TextBlock>(rewritten.Content[0]).Text);
    }

    [Fact]
    public void NewMessageId_ShouldNotRepeatItself()
    {
        Assert.NotEqual(Messages.NewMessageId(), Messages.NewMessageId());
    }
}

/// <summary>JS 字符串语义的钉死测试。</summary>
public sealed class JsTextTests
{
    [Theory]
    [InlineData('\u0009', true)]
    [InlineData('\u0020', true)]
    [InlineData('\u00a0', true)]
    [InlineData('\u2028', true)]
    [InlineData('\ufeff', true)]
    [InlineData('\u000b', true)]
    [InlineData('\u0085', false)]
    [InlineData('\u001c', false)]
    [InlineData('\u180e', false)]
    [InlineData('\u200b', false)]
    [InlineData('x', false)]
    public void IsWhitespace_ShouldMatchTheJsSetNotTheDotnetSet(char c, bool expected)
    {
        // 四个分歧点各有一个反例：\ufeff（JS 是、.NET 不是）、\u0085 / \u001c（.NET 是、JS 不是）、
        // \u180e（ES2016 起不是）、\u200b（谁都不是）。
        Assert.Equal(expected, JsText.IsWhitespace(c));
    }

    [Fact]
    public void Quote_ShouldEscapeOnlyWhatJsonStringifyEscapes()
    {
        Assert.Equal("\"a\\\"b\\\\c\"", JsText.Quote("a\"b\\c"));
        Assert.Equal("\"\\b\\f\\n\\r\\t\"", JsText.Quote("\b\f\n\r\t"));
        Assert.Equal("\"\\u0000\\u001f\"", JsText.Quote("\u0000\u001f"));
    }

    [Fact]
    public void Quote_ShouldNotEscapeSlashOrLineSeparatorsOrNonAscii()
    {
        // JSON.stringify 不转义 /、U+2028/U+2029、也不转义非 ASCII。
        // 换 JsonSerializer 的默认编码器会把 <、>、'、以及所有非 ASCII 都转掉。
        Assert.Equal("\"a/b\u2028\u2029中文<>&\"", JsText.Quote("a/b\u2028\u2029中文<>&"));
    }

    [Fact]
    public void Quote_WhenSurrogateIsPaired_ShouldPassItThrough()
    {
        Assert.Equal("\"\U0001F600\"", JsText.Quote("\U0001F600"));
    }

    [Fact]
    public void Quote_WhenSurrogateIsLone_ShouldEscapeIt()
    {
        Assert.Equal("\"\\ud800\"", JsText.Quote("\ud800"));
        Assert.Equal("\"\\udc00\"", JsText.Quote("\udc00"));
    }

    [Fact]
    public void Trim_ShouldRemoveOnlyJsWhitespace()
    {
        Assert.Equal("x", JsText.Trim(" \t\nx\r \ufeff"));
        Assert.Equal("\u001cy", JsText.Trim("\u001cy"));
    }

    [Fact]
    public void Slice_WhenEndExceedsLength_ShouldClampInsteadOfThrow()
    {
        Assert.Equal("abcd", JsText.Slice("abcd", 0, 15));
        Assert.Equal(string.Empty, JsText.Slice("ab", 5, 9));
        Assert.Equal("bcd", JsText.Slice("abcd", 1, 4));
    }

    [Fact]
    public void HasNonWhitespace_WhenOnlyBom_ShouldBeFalse()
    {
        Assert.False(JsText.HasNonWhitespace("\ufeff"));
        Assert.True(JsText.HasNonWhitespace("\ufeffx"));
    }
}

/// <summary>归属头的行为测试。</summary>
public sealed class AttributionTests
{
    [Fact]
    public void UserAgent_ShouldRenderProductVersionAndUrlComment()
    {
        var identity = new AppIdentity("acme", "1.2.3", "https://example.test");

        // 括号里的 +url 是 RFC 9110 §10.1.5 的 product + comment 语法，三段一个字符都不能省。
        Assert.Equal("acme/1.2.3 (+https://example.test)", AppIdentities.UserAgent(identity));
    }

    [Fact]
    public void AttributionHeaders_ShouldCarryALowercaseUserAgent()
    {
        var headers = AppIdentities.AttributionHeaders(new AppIdentity("acme", "1.2.3", "https://example.test"));

        Assert.Equal(["user-agent"], headers.Keys);
        Assert.Equal("acme/1.2.3 (+https://example.test)", headers["user-agent"]);
    }

    [Fact]
    public void Default_ShouldNameTheUpstreamProductAndRepository()
    {
        // 身份字段是公开的产品事实；版本号来自程序集元数据，因此与上游必然不同（C070）。
        Assert.Equal("deepseek-harness", AppIdentities.Default.Product);
        Assert.Equal("https://github.com/deepseek-ai/deepseek-harness", AppIdentities.Default.Url);
        Assert.False(string.IsNullOrWhiteSpace(AppIdentities.Default.Version));
        Assert.DoesNotContain("+", AppIdentities.Default.Version, StringComparison.Ordinal);
    }

    [Fact]
    public void AttributionHeaders_WhenIdentityIsOmitted_ShouldFallBackToDefault()
    {
        // 省略无法抑制归属——只有"换成自己的"这一条路。
        Assert.Equal(
            $"deepseek-harness/{AppIdentities.Default.Version} (+https://github.com/deepseek-ai/deepseek-harness)",
            AppIdentities.AttributionHeaders()["user-agent"]);
    }
}
