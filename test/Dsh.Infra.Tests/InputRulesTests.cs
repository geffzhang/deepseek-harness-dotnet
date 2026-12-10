namespace Dsh.Infra.Tests;

public class InputRulesTests
{
    [Fact]
    public void T1037WrapperAndInputElementsAreFixed()
    {
        Assert.Equal("span", InputRules.WrapperElement);
        Assert.Equal("input", InputRules.InputElement);
    }

    [Fact]
    public void T1038IconIsVisibleForAnyNonNullNode()
    {
        Assert.False(InputRules.IconVisible(null));
        Assert.True(InputRules.IconVisible("icon"));
        Assert.True(InputRules.IconVisible(string.Empty));
        Assert.True(InputRules.Project(icon: string.Empty).IconVisible);
    }

    [Fact]
    public void T1039CustomClassIgnoresNullAndEmptyButKeepsWhitespace()
    {
        Assert.False(InputRules.UseCustomClass(null));
        Assert.False(InputRules.UseCustomClass(string.Empty));
        Assert.True(InputRules.UseCustomClass("extra"));
        Assert.True(InputRules.UseCustomClass(" "));
        Assert.False(InputRules.Project().CustomClass);
        Assert.True(InputRules.Project(className: " ").CustomClass);
    }

    [Fact]
    public void T1040InputClassRefAndNativeAttributesStayOnInput()
    {
        Assert.True(InputRules.InputClassAlways);
        Assert.Equal("input", InputRules.RefTarget);
        Assert.True(InputRules.NativeAttributesOnInput);

        var view = InputRules.Project();
        Assert.True(view.InputClassAlways);
        Assert.Equal("input", view.RefTarget);
        Assert.True(view.NativeAttributesOnInput);
    }

    [Fact]
    public void T1041ProjectionCarriesIconAndClassTogether()
    {
        var view = InputRules.Project(icon: "leading", className: "search");

        Assert.Equal("span", view.WrapperElement);
        Assert.Equal("input", view.InputElement);
        Assert.True(view.IconVisible);
        Assert.True(view.CustomClass);
    }

    [Fact]
    public void T1042DefaultProjectionHasNoIconAndNoCustomClass()
    {
        var view = InputRules.Project();

        Assert.False(view.IconVisible);
        Assert.False(view.CustomClass);
        Assert.Equal("span", view.WrapperElement);
        Assert.Equal("input", view.InputElement);
    }

    [Fact]
    public void T1043CustomClassDoesNotChangeElementOrRefTarget()
    {
        var view = InputRules.Project(className: "layout");

        Assert.Equal("span", view.WrapperElement);
        Assert.Equal("input", view.InputElement);
        Assert.Equal("input", view.RefTarget);
        Assert.False(view.IconVisible);
    }
}
