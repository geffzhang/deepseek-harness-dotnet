namespace Dsh.SystemPrompt.Tests;

using Dsh.Ai;
using Dsh.Session;

public sealed class HarnessDevContextRulesTests
{
    private const string SourcePrefix = "The DeepSeek Harness implementation checkout is at ";
    private const string SourceSuffix = ". The checkout location and current working directory are separate values and may differ; "
        + "never infer the working directory from this path. Use pwd to determine the current working directory. "
        + "Use this checkout only to inspect or extend DSH itself.";
    private const string WebPrefix = "You are interacting with the user through the DeepSeek Harness Web GUI at ";
    private const string WebSuffix = ". When the user refers to \"this page\", \"this GUI\", or \"this app\" without naming another target, they mean this GUI. "
        + "The browser provides no implicit DOM, route, or screenshot context. "
        + "The client-plugin HMR receiver is active, but client-plugin changes reload without a refresh only while "
        + "`pnpm run dev:web` is also running from this same checkout to rebuild their bundles; verify that watcher before promising automatic updates. "
        + "Every other change — the apps/web shell and plain packages — requires rebuilding the affected Web artifacts and verifying this existing URL after a page refresh. "
        + "Starting another server does not update this GUI. "
        + "The apps/web Vite entry builds the shell but is not a standalone application because only dsh web injects window.__DSH_BOOT__. "
        + "Do not start a replacement server unless the user asks; if one is needed, use a managed background job and verify its exact URL.";

    private static SystemMessageEvent SystemEvent(string text) =>
        new(1, 1, Messages.CreateSystemMessage(text)) { SurfaceOp = SurfaceOp.Append };

    [Fact]
    public void T493LegacyParagraphBoundariesAreVerbatimAndSingleLine()
    {
        Assert.Equal(SourcePrefix, HarnessDevContextRules.LegacySourcePrefix);
        Assert.Equal(SourceSuffix, HarnessDevContextRules.LegacySourceSuffix);
        Assert.Equal(WebPrefix, HarnessDevContextRules.LegacyWebPrefix);
        Assert.Equal(WebSuffix, HarnessDevContextRules.LegacyWebSuffix);

        var prompt = $"before {SourcePrefix}/checkout{SourceSuffix} after";
        Assert.Equal($"{SourcePrefix}/checkout{SourceSuffix}",
            HarnessDevContextRules.LegacyParagraph(prompt, SourcePrefix, SourceSuffix));

        Assert.Null(HarnessDevContextRules.LegacyParagraph(
            $"{SourcePrefix}/check\nout{SourceSuffix}", SourcePrefix, SourceSuffix));
        Assert.Null(HarnessDevContextRules.LegacyParagraph("no legacy paragraph", SourcePrefix, SourceSuffix));
    }

    [Fact]
    public void T494EmptyAndMultiBlockVersionsKeepThePreviousState()
    {
        var state = new LegacyPromptState("old source", "old web");

        Assert.Same(state, HarnessDevContextRules.Fold(state, new SystemMessageEvent(1, 1,
            new SystemMessage(new MessageId("empty-text"), [new TextBlock("")]))
        {
            SurfaceOp = SurfaceOp.Append,
        }));
        Assert.Same(state, HarnessDevContextRules.Fold(state, new SystemMessageEvent(1, 1,
            new SystemMessage(new MessageId("two-blocks"), [new TextBlock("a"), new TextBlock("b")]))
        {
            SurfaceOp = SurfaceOp.Append,
        }));
    }

    [Fact]
    public void T495SingleNonEmptyVersionCapturesBothParagraphs()
    {
        var prompt = $"{SourcePrefix}/checkout{SourceSuffix}\n{WebPrefix}http://localhost:8080{WebSuffix}";

        var state = HarnessDevContextRules.Fold(LegacyPromptState.Empty, SystemEvent(prompt));

        Assert.Equal($"{SourcePrefix}/checkout{SourceSuffix}", state.Source);
        Assert.Equal($"{WebPrefix}http://localhost:8080{WebSuffix}", state.Web);
    }

    [Fact]
    public void T496EarlierParagraphsSurviveALaterEmptiedVersion()
    {
        var prompt = $"{SourcePrefix}/checkout{SourceSuffix}\n{WebPrefix}http://localhost:8080{WebSuffix}";
        var first = HarnessDevContextRules.Fold(LegacyPromptState.Empty, SystemEvent(prompt));

        var afterEmpty = HarnessDevContextRules.Fold(first, new SystemMessageEvent(1, 1,
            new SystemMessage(new MessageId("empty-text"), [new TextBlock("")]))
        {
            SurfaceOp = SurfaceOp.Append,
        });
        var afterUnrelated = HarnessDevContextRules.Fold(first, SystemEvent("an unrelated system prompt"));

        Assert.Same(first, afterEmpty);
        Assert.Null(afterUnrelated.Source);
        Assert.Null(afterUnrelated.Web);
    }
}
