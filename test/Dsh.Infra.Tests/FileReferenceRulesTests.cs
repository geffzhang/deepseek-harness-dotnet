namespace Dsh.Infra.Tests;

public sealed class FileReferenceRulesTests
{
    [Fact]
    public void T545ActiveTokenRespectsBoundariesAndQuotes()
    {
        Assert.Null(FileReferenceRules.ActiveAtToken("mail me@example.com ", 19));
        Assert.Null(FileReferenceRules.ActiveAtToken("prefix@src/foo", 14));

        var plain = FileReferenceRules.ActiveAtToken("see @src/foo", 12);
        Assert.Equal(new ActiveAtToken("@src/foo", "src/foo", false), plain);

        var quoted = FileReferenceRules.ActiveAtToken("see @\"src/foo bar", 17);
        Assert.Equal(new ActiveAtToken("@\"src/foo bar", "src/foo bar", true), quoted);
    }

    [Fact]
    public void T546MentionFormattingKeepsQuotedDirectoriesOpen()
    {
        Assert.Equal("@src/foo",
            FileReferenceRules.FormatFileMention(new("src/foo", "file"), false));
        Assert.Equal("@\"src/foo bar\"",
            FileReferenceRules.FormatFileMention(new("src/foo bar", "file"), false));
        Assert.Equal("@\"src/foo bar/",
            FileReferenceRules.FormatFileMention(new("src/foo bar", "directory"), false));
        Assert.Equal("@\"src/foo/",
            FileReferenceRules.FormatFileMention(new("src/foo", "directory"), true));
        Assert.Null(FileReferenceRules.FormatFileMention(new("src/foo\nbar", "file"), false));
        Assert.Null(FileReferenceRules.FormatFileMention(new("src/foo\"bar", "file"), false));
    }

    [Fact]
    public void T547SearchConfigAndGlobalPathVisibilityAreValidated()
    {
        FileReferenceRules.ValidateFileSearchConfig(20, 50_000, [".git", "node_modules"]);
        Assert.Throws<ArgumentException>(() => FileReferenceRules.ValidateFileSearchConfig(0, 10, []));
        Assert.Throws<ArgumentException>(() => FileReferenceRules.ValidateFileSearchConfig(10, 0, []));
        Assert.Throws<ArgumentException>(() => FileReferenceRules.ValidateFileSearchConfig(10, 10, ["a/b"]));

        Assert.False(FileReferenceRules.VisibleForGlobalQuery(".hidden/file", "file"));
        Assert.False(FileReferenceRules.VisibleForGlobalQuery("src/.env", "file"));
        Assert.True(FileReferenceRules.VisibleForGlobalQuery("src/.env", ".env"));
    }

    [Fact]
    public void T548RankingPrefersExactThenPrefixThenDirectories()
    {
        var candidates = new[]
        {
            new FileReferenceCandidate("src/longer-index.ts", "file"),
            new FileReferenceCandidate("src/index.ts", "file"),
            new FileReferenceCandidate("src/index", "directory"),
            new FileReferenceCandidate("docs/readme.md", "file"),
        };

        var ranked = FileReferenceRules.RankCandidates(candidates, "index", 3);
        Assert.Equal(
            ["src/index", "src/index.ts", "src/longer-index.ts"],
            ranked.Select(candidate => candidate.Path));

        Assert.Empty(FileReferenceRules.RankCandidates(candidates, "nope", 10));
        Assert.Empty(FileReferenceRules.RankCandidates(candidates, "index", 0));
        var subsequence = FileReferenceRules.RankCandidates([new FileReferenceCandidate("src/a-b-c.ts", "file")], "abc", 10);
        Assert.Single(subsequence);

        var fuzzy = FileReferenceRules.RankCandidates(
        [
            new FileReferenceCandidate("a_b_c.ts", "file"),
            new FileReferenceCandidate("zz/a__b__c", "directory"),
        ], "abc", 10);
        Assert.Equal(["zz/a__b__c", "a_b_c.ts"], fuzzy.Select(candidate => candidate.Path));
    }
}
