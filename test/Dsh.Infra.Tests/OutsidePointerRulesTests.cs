namespace Dsh.Infra.Tests;

public class OutsidePointerRulesTests
{
    private static readonly IReadOnlySet<string> Root = new HashSet<string>(StringComparer.Ordinal)
    {
        "root", "trigger", "inline-surface",
    };

    private static readonly IReadOnlySet<string> Portal = new HashSet<string>(StringComparer.Ordinal)
    {
        "portal-surface", "portal-child",
    };

    [Fact]
    public void T813ClosesOutsideTheRootButNotInside()
    {
        Assert.False(OutsidePointerRules.ShouldClose(true, "root", Root));
        Assert.False(OutsidePointerRules.ShouldClose(true, "trigger", Root));
        Assert.False(OutsidePointerRules.ShouldClose(true, "inline-surface", Root));
        Assert.True(OutsidePointerRules.ShouldClose(true, "body", Root));
    }

    [Fact]
    public void T814CountsThePortaledSurfaceAsInside()
    {
        Assert.False(OutsidePointerRules.ShouldClose(true, "portal-surface", Root, Portal));
        Assert.False(OutsidePointerRules.ShouldClose(true, "portal-child", Root, Portal));
        Assert.True(OutsidePointerRules.ShouldClose(true, "body", Root, Portal));
    }

    [Fact]
    public void T815ClosedSurfaceIgnoresEveryPointer()
    {
        Assert.False(OutsidePointerRules.ShouldClose(false, "body", Root));
        Assert.False(OutsidePointerRules.ShouldClose(false, "body", Root, Portal));
        Assert.False(OutsidePointerRules.ShouldClose(false, "portal-surface", Root, Portal));
    }

    [Fact]
    public void T816NonNodeTargetNeverCloses()
    {
        Assert.False(OutsidePointerRules.ShouldClose(true, null, Root));
        Assert.False(OutsidePointerRules.ShouldClose(true, null, Root, Portal));
    }
}
