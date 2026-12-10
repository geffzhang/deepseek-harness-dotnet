namespace Dsh.Infra.Tests;

public class StateDotRulesTests
{
    [Fact]
    public void T980DefaultEdgeSeparatesOngoingFromSolidStates()
    {
        Assert.Equal(14, StateDotRules.DefaultEdge(StateDotState.Ongoing));
        Assert.Equal(10, StateDotRules.DefaultEdge(StateDotState.Done));
        Assert.Equal(10, StateDotRules.DefaultEdge(StateDotState.Warning));
        Assert.Equal(10, StateDotRules.DefaultEdge(StateDotState.Error));
        Assert.Equal(10, StateDotRules.DefaultEdge(StateDotState.Idle));
    }

    [Fact]
    public void T981ExplicitSizeUsesNullishOverrideWithoutClamping()
    {
        Assert.Equal(10, StateDotRules.Edge(StateDotState.Done, null));
        Assert.Equal(14, StateDotRules.Edge(StateDotState.Ongoing, null));
        Assert.Equal(0, StateDotRules.Edge(StateDotState.Ongoing, 0));
        Assert.Equal(18, StateDotRules.Edge(StateDotState.Done, 18));
        Assert.Equal(-1, StateDotRules.Edge(StateDotState.Done, -1));
    }

    [Fact]
    public void T982OnlyOngoingRendersSpinnerElement()
    {
        Assert.Equal(StateDotElement.Spinner, StateDotRules.Element(StateDotState.Ongoing));
        Assert.Equal(StateDotElement.Span, StateDotRules.Element(StateDotState.Done));
        Assert.Equal(StateDotElement.Span, StateDotRules.Element(StateDotState.Warning));
        Assert.Equal(StateDotElement.Span, StateDotRules.Element(StateDotState.Error));
        Assert.Equal(StateDotElement.Span, StateDotRules.Element(StateDotState.Idle));
    }

    [Fact]
    public void T983DataStateUsesUpstreamLowercaseNames()
    {
        Assert.Equal("done", StateDotRules.DataState(StateDotState.Done));
        Assert.Equal("warning", StateDotRules.DataState(StateDotState.Warning));
        Assert.Equal("ongoing", StateDotRules.DataState(StateDotState.Ongoing));
        Assert.Equal("error", StateDotRules.DataState(StateDotState.Error));
        Assert.Equal("idle", StateDotRules.DataState(StateDotState.Idle));
    }

    [Fact]
    public void T984AriaHiddenAndSpinnerViewBoxAreFixed()
    {
        Assert.True(StateDotRules.AriaHidden);
        Assert.Equal("0 0 24 24", StateDotRules.SpinnerViewBox);
    }

    [Fact]
    public void T985StepClassNeedsNonOngoingAndStepAppearance()
    {
        Assert.True(StateDotRules.UseStepClass(StateDotState.Done, StateDotAppearance.Step));
        Assert.True(StateDotRules.UseStepClass(StateDotState.Warning, StateDotAppearance.Step));
        Assert.False(StateDotRules.UseStepClass(StateDotState.Done, StateDotAppearance.Dot));
        Assert.False(StateDotRules.UseStepClass(StateDotState.Ongoing, StateDotAppearance.Step));
        Assert.False(StateDotRules.UseStepClass(StateDotState.Idle, StateDotAppearance.Dot));
    }

    [Fact]
    public void T986CheckIconOnlyAppearsForDoneStep()
    {
        Assert.True(StateDotRules.ShowCheckIcon(StateDotState.Done, StateDotAppearance.Step));
        Assert.False(StateDotRules.ShowCheckIcon(StateDotState.Done, StateDotAppearance.Dot));
        Assert.False(StateDotRules.ShowCheckIcon(StateDotState.Warning, StateDotAppearance.Step));
        Assert.False(StateDotRules.ShowCheckIcon(StateDotState.Error, StateDotAppearance.Step));
        Assert.False(StateDotRules.ShowCheckIcon(StateDotState.Idle, StateDotAppearance.Step));
        Assert.False(StateDotRules.ShowCheckIcon(StateDotState.Ongoing, StateDotAppearance.Step));
    }

    [Fact]
    public void T987CheckIconSizeTrimsTwoPixelsFromEdge()
    {
        Assert.Equal(8, StateDotRules.CheckIconSize(10));
        Assert.Equal(12, StateDotRules.CheckIconSize(14));
        Assert.Equal(1, StateDotRules.CheckIconSize(3));
        Assert.Equal(-2, StateDotRules.CheckIconSize(0));
    }
}
