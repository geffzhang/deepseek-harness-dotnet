namespace Dsh.Infra.Tests;

public class PathLabelRulesTests
{
    [Fact]
    public void T1066PartsReuseWorkspacePathRules()
    {
        Assert.Equal(("/work/project/", "notes.md"), PathLabelRules.Parts("/work/project/notes.md"));
        Assert.Equal((@"C:\work\project\", "notes.md"), PathLabelRules.Parts(@"C:\work\project\notes.md"));
        Assert.Equal((string.Empty, "notes.md"), PathLabelRules.Parts("notes.md"));
        Assert.Equal((string.Empty, "/"), PathLabelRules.Parts("/"));
    }

    [Fact]
    public void T1067DirectorySpanOnlyForNonEmptyDirectory()
    {
        Assert.False(PathLabelRules.DirectoryVisible(string.Empty));
        Assert.True(PathLabelRules.DirectoryVisible("/work/project/"));
        Assert.False(PathLabelRules.Project("notes.md").DirectoryVisible);
        Assert.True(PathLabelRules.Project("/work/notes.md").DirectoryVisible);
    }

    [Fact]
    public void T1068NameSpanIsAlwaysRendered()
    {
        Assert.True(PathLabelRules.NameSpanAlways);
        Assert.True(PathLabelRules.Project("notes.md").NameVisible);
        Assert.True(PathLabelRules.Project("/").NameVisible);
        Assert.True(PathLabelRules.Project("/work/").NameVisible);
    }

    [Fact]
    public void T1069ClippingUsesStrictGreaterThan()
    {
        Assert.True(PathLabelRules.Clipped(101, 100));
        Assert.False(PathLabelRules.Clipped(100, 100));
        Assert.False(PathLabelRules.Clipped(99, 100));
        Assert.False(PathLabelRules.Project("/work/notes.md", innerWidth: 100, outerWidth: 100).Clipped);
    }

    [Fact]
    public void T1070ClippedAttributeFollowsThePredicate()
    {
        Assert.True(PathLabelRules.ClippedAttribute(true));
        Assert.False(PathLabelRules.ClippedAttribute(false));
        Assert.True(PathLabelRules.Project("notes.md", 120, 80).Clipped);
        Assert.False(PathLabelRules.Project("notes.md", 80, 120).Clipped);
    }

    [Fact]
    public void T1071TitleDataAndRefAreFixed()
    {
        Assert.Equal("data-path-label", PathLabelRules.DataPathLabel);
        Assert.Equal("outer", PathLabelRules.RefTarget);

        var view = PathLabelRules.Project("/a/b.txt");
        Assert.Equal("/a/b.txt", view.Title);
        Assert.Equal("data-path-label", view.DataPathLabel);
        Assert.Equal("outer", view.RefTarget);
        Assert.False(view.CustomClass);
    }

    [Fact]
    public void T1072ProjectionCarriesSegmentsAndClassTogether()
    {
        var view = PathLabelRules.Project("C:\\work\\notes.md", 200, 100, "toolbar");

        Assert.Equal(@"C:\work\", view.Directory);
        Assert.Equal("notes.md", view.Name);
        Assert.True(view.DirectoryVisible);
        Assert.True(view.NameVisible);
        Assert.True(view.Clipped);
        Assert.True(view.CustomClass);
        Assert.True(PathLabelRules.UseCustomClass(" "));
        Assert.True(PathLabelRules.Project("/a/b.txt", className: " ").CustomClass);
        Assert.Equal("C:\\work\\notes.md", view.Title);
    }
}
