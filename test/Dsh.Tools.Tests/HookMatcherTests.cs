namespace Dsh.Tools.Tests;

/// <summary>
/// hook matcher 判据（上游 <c>experimental/hook-protocol/tests/matcher.spec.ts</c>，10 条全落）。
/// </summary>
/// <remarks>
/// <b>⚠️ 两种方言对同一模式的解释不同。</b> Claude 字面量精确匹配、Codex 正则子串匹配——
/// 判据专门用同一个 <c>Bash</c>/<c>BashOutput</c> 对钉住这档差异。
/// </remarks>
public sealed class HookMatcherTests
{
    [Theory]
    [InlineData(MatcherMode.ClaudeCode)]
    [InlineData(MatcherMode.Codex)]
    public void AbsentEmptyAndStarMatchEverything(MatcherMode mode)
    {
        Assert.True(HookMatcher.Matches(null, "Bash", mode));
        Assert.True(HookMatcher.Matches("", "anything", mode));
        Assert.True(HookMatcher.Matches("*", "whatever", mode));
    }

    [Fact]
    public void ClaudeWordPatternIsALiteralExactMatch()
    {
        Assert.True(HookMatcher.Matches("Bash", "Bash", MatcherMode.ClaudeCode));
        Assert.False(HookMatcher.Matches("Bash", "BashOutput", MatcherMode.ClaudeCode)); // 字面量，不子串
    }

    [Fact]
    public void ClaudePipePatternIsLiteralAlternation()
    {
        Assert.True(HookMatcher.Matches("Edit|Write", "Edit", MatcherMode.ClaudeCode));
        Assert.True(HookMatcher.Matches("Edit|Write", "Write", MatcherMode.ClaudeCode));
        Assert.False(HookMatcher.Matches("Edit|Write", "Read", MatcherMode.ClaudeCode));
        Assert.False(HookMatcher.Matches("Edit|Write", "EditFile", MatcherMode.ClaudeCode)); // 每支仍精确
    }

    [Fact]
    public void ClaudeNonWordPatternFallsThroughToRegex()
    {
        Assert.True(HookMatcher.Matches("^Bash$", "Bash", MatcherMode.ClaudeCode));
        Assert.True(HookMatcher.Matches("Bash.*", "BashOutput", MatcherMode.ClaudeCode));
        Assert.True(HookMatcher.Matches(@".*\.ts$", "foo.ts", MatcherMode.ClaudeCode));
        Assert.False(HookMatcher.Matches(@".*\.ts$", "foo.js", MatcherMode.ClaudeCode));
    }

    [Fact]
    public void CodexWordPatternIsAnUnanchoredRegex()
    {
        Assert.True(HookMatcher.Matches("Bash", "Bash", MatcherMode.Codex));
        Assert.True(HookMatcher.Matches("Bash", "BashOutput", MatcherMode.Codex)); // 子串命中，与 Claude 相反
    }

    [Fact]
    public void CodexRegexAlternationAndAnchorsWork()
    {
        Assert.True(HookMatcher.Matches("Edit|Write", "Edit", MatcherMode.Codex));
        Assert.True(HookMatcher.Matches("^Bash$", "Bash", MatcherMode.Codex));
        Assert.False(HookMatcher.Matches("^Bash$", "BashOutput", MatcherMode.Codex));
    }

    [Fact]
    public void InvalidRegexIsANonMatchNeverThrows()
    {
        Assert.False(HookMatcher.Matches("(", "x", MatcherMode.ClaudeCode));
        Assert.False(HookMatcher.Matches("[", "x", MatcherMode.Codex));
    }

    [Fact]
    public void DiagnosticAcceptsSentinelsLiteralsAndValidRegexes()
    {
        Assert.Null(HookMatcher.Diagnostic(null, MatcherMode.ClaudeCode));
        Assert.Null(HookMatcher.Diagnostic("", MatcherMode.Codex));
        Assert.Null(HookMatcher.Diagnostic("*", MatcherMode.Codex));
        Assert.Null(HookMatcher.Diagnostic("Edit|Write", MatcherMode.ClaudeCode));
        Assert.Null(HookMatcher.Diagnostic("^Bash$", MatcherMode.ClaudeCode));
        Assert.Null(HookMatcher.Diagnostic("Edit|Write", MatcherMode.Codex));
    }

    [Fact]
    public void DiagnosticReturnsAStableStringForInvalidRegexes()
    {
        Assert.Equal("invalid claude-code regex matcher \"(\"", HookMatcher.Diagnostic("(", MatcherMode.ClaudeCode));
        Assert.Equal("invalid codex regex matcher \"[\"", HookMatcher.Diagnostic("[", MatcherMode.Codex));
    }

    [Theory]
    [InlineData(MatcherMode.ClaudeCode)]
    [InlineData(MatcherMode.Codex)]
    public void AbsentAndEmptyHookPointsSelectNoCommands(MatcherMode mode)
    {
        Assert.Empty(HookMatcher.SelectHookGroups(null, "Bash", mode));
        Assert.Empty(HookMatcher.SelectHookGroups([], "Bash", mode));
    }

    [Fact]
    public void SelectsNonemptyMatchingGroupsInConfigOrderKeepingReferences()
    {
        var first = new MatcherGroup("*", ["first"]);
        var second = new MatcherGroup("^Bash$", ["second", "third"]);
        MatcherGroup[] groups =
        [
            new("*", []),
            first,
            new("Read", ["unmatched"]),
            second,
        ];

        var selected = HookMatcher.SelectHookGroups(groups, "Bash", MatcherMode.Codex);
        Assert.Equal([first, second], selected);
        Assert.Same(first, selected[0]);
        Assert.Same(second, selected[1]);
        Assert.Equal(4, groups.Length);
    }

    [Fact]
    public void KeepsClaudeLiteralDistinctFromCodexRegex()
    {
        var group = new MatcherGroup("Bash", ["matched"]);
        Assert.Empty(HookMatcher.SelectHookGroups([group], "BashOutput", MatcherMode.ClaudeCode));
        Assert.Equal([group], HookMatcher.SelectHookGroups([group], "BashOutput", MatcherMode.Codex));
    }
}
