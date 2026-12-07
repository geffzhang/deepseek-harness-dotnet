namespace Dsh.WorkingDirectory.Tests;

public sealed class DirectoryPickerBrowseRulesTests
{
    private static DirectoryListingCandidate Row(string name) => new(name, true, false);

    [Fact]
    public void T469OnlyOneRealPathSegmentIsAccepted()
    {
        Assert.True(DirectoryPickerBrowseRules.IsSingleSegment("child"));
        Assert.False(DirectoryPickerBrowseRules.IsSingleSegment("   "));
        Assert.False(DirectoryPickerBrowseRules.IsSingleSegment("."));
        Assert.False(DirectoryPickerBrowseRules.IsSingleSegment(".."));
        Assert.False(DirectoryPickerBrowseRules.IsSingleSegment("a/b"));
        Assert.False(DirectoryPickerBrowseRules.IsSingleSegment("a\\b"));
    }

    [Fact]
    public void T470BoundedInsertKeepsTheSortedHeadAndReportsEviction()
    {
        var window = new List<DirectoryListingCandidate> { Row("b"), Row("d") };

        Assert.False(DirectoryPickerBrowseRules.BoundedInsert(window, Row("c"), 3));
        Assert.True(DirectoryPickerBrowseRules.BoundedInsert(window, Row("a"), 3));
        Assert.True(DirectoryPickerBrowseRules.BoundedInsert(window, Row("z"), 3));
        Assert.True(DirectoryPickerBrowseRules.BoundedInsert(window, Row("zz"), 3));

        Assert.Equal(["a", "b", "c"], window.Select(item => item.Name));
    }

    [Fact]
    public void T471FullyQualifiedAcceptsPosixAndWindowsDriveOrUnc()
    {
        Assert.True(DirectoryPickerBrowseRules.FullyQualified("/home/x", false));
        Assert.False(DirectoryPickerBrowseRules.FullyQualified("x/y", false));
        Assert.True(DirectoryPickerBrowseRules.FullyQualified("C:\\projects", true));
        Assert.True(DirectoryPickerBrowseRules.FullyQualified("C:/projects", true));
        Assert.True(DirectoryPickerBrowseRules.FullyQualified("\\\\server\\share", true));
        Assert.True(DirectoryPickerBrowseRules.FullyQualified("//server/share/deep", true));
    }

    [Fact]
    public void T472WindowsRejectsDriveLessRootAndIncompleteUnc()
    {
        Assert.False(DirectoryPickerBrowseRules.FullyQualified("\\foo", true));
        Assert.False(DirectoryPickerBrowseRules.FullyQualified("/foo", true));
        Assert.False(DirectoryPickerBrowseRules.FullyQualified("C:relative", true));
        Assert.False(DirectoryPickerBrowseRules.FullyQualified("\\\\", true));
        Assert.False(DirectoryPickerBrowseRules.FullyQualified("\\\\server", true));
        Assert.False(DirectoryPickerBrowseRules.FullyQualified("\\\\server\\", true));
    }
}
