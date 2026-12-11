namespace Dsh.Infra.Tests;

public class MenuKeyboardRulesTests
{
    [Fact]
    public void T1136InterceptionRejectsAllGuards()
    {
        Assert.True(MenuKeyboardRules.ShouldIntercept(false, false, false, false, false, false));
        Assert.False(MenuKeyboardRules.ShouldIntercept(true, false, false, false, false, false));
        Assert.False(MenuKeyboardRules.ShouldIntercept(false, true, false, false, false, false));
        Assert.False(MenuKeyboardRules.ShouldIntercept(false, false, true, false, false, false));
        Assert.False(MenuKeyboardRules.ShouldIntercept(false, false, false, true, false, false));
        Assert.False(MenuKeyboardRules.ShouldIntercept(false, false, false, false, true, false));
        Assert.False(MenuKeyboardRules.ShouldIntercept(false, false, false, false, false, true));
    }

    [Fact]
    public void T1137PortalListCountsAsOwningTheKeyboard()
    {
        Assert.True(MenuKeyboardRules.OwnsKeyboard(true, false));
        Assert.True(MenuKeyboardRules.OwnsKeyboard(false, true));
        Assert.False(MenuKeyboardRules.OwnsKeyboard(false, false));
    }

    [Fact]
    public void T1138EscapeRepeatAndShiftHaveDifferentOutcomes()
    {
        var plain = MenuKeyboardRules.Escape(true, false, false, anchored: true, autoFocus: false);
        Assert.True(plain.PreventDefault);
        Assert.True(plain.Close);
        Assert.True(plain.Refocus);

        var autoFocusOnly = MenuKeyboardRules.Escape(true, false, false, anchored: false, autoFocus: true);
        Assert.True(autoFocusOnly.Close);
        Assert.True(autoFocusOnly.Refocus);

        var repeat = MenuKeyboardRules.Escape(true, false, true, anchored: true, autoFocus: false);
        Assert.True(repeat.PreventDefault);
        Assert.False(repeat.Close);
        Assert.False(repeat.Refocus);

        var shifted = MenuKeyboardRules.Escape(true, true, false, anchored: true, autoFocus: false);
        Assert.False(shifted.PreventDefault);
        Assert.False(shifted.Close);

        var otherKey = MenuKeyboardRules.Escape(false, false, false, anchored: true, autoFocus: false);
        Assert.False(otherKey.Close);
    }

    [Fact]
    public void T1139TabIgnoresOutsideAndShiftClosesWithRing()
    {
        var outside = MenuKeyboardRules.Tab(false, false, false, false, false, true);
        Assert.False(outside.PreventDefault);
        Assert.False(outside.Close);

        var notAnchored = MenuKeyboardRules.Tab(true, false, false, false, false, true);
        Assert.False(notAnchored.PreventDefault);

        var shifted = MenuKeyboardRules.Tab(true, true, true, true, true, true);
        Assert.True(shifted.PreventDefault);
        Assert.True(shifted.Close);
        Assert.True(shifted.RefocusWithRing);
        Assert.False(shifted.SelectFocusedRow);
        Assert.False(shifted.EnterList);
    }

    [Fact]
    public void T1140TabInsideListOnlyConsumesRealRows()
    {
        var row = MenuKeyboardRules.Tab(true, true, true, false, true, true);
        Assert.True(row.PreventDefault);
        Assert.True(row.SelectFocusedRow);
        Assert.False(row.EnterList);
        Assert.False(row.Close);

        var strip = MenuKeyboardRules.Tab(true, true, true, false, false, true);
        Assert.False(strip.PreventDefault);
        Assert.False(strip.SelectFocusedRow);
        Assert.False(strip.EnterList);
    }

    [Fact]
    public void T1141TabFromAnchorNeedsAnEnabledRow()
    {
        var enters = MenuKeyboardRules.Tab(true, true, false, false, false, true);
        Assert.True(enters.PreventDefault);
        Assert.True(enters.EnterList);
        Assert.False(enters.SelectFocusedRow);

        var native = MenuKeyboardRules.Tab(true, true, false, false, false, false);
        Assert.False(native.PreventDefault);
        Assert.False(native.EnterList);
    }

    [Fact]
    public void T1142OnlyFourKeysWalkTheMenuList()
    {
        Assert.Equal(MenuWalkKey.ArrowDown, MenuKeyboardRules.ParseWalkKey("ArrowDown"));
        Assert.Equal(MenuWalkKey.ArrowUp, MenuKeyboardRules.ParseWalkKey("ArrowUp"));
        Assert.Equal(MenuWalkKey.Home, MenuKeyboardRules.ParseWalkKey("Home"));
        Assert.Equal(MenuWalkKey.End, MenuKeyboardRules.ParseWalkKey("End"));
        Assert.Null(MenuKeyboardRules.ParseWalkKey("ArrowLeft"));
        Assert.Null(MenuKeyboardRules.ParseWalkKey("ArrowRight"));
        Assert.Null(MenuKeyboardRules.ParseWalkKey(null));
    }

    [Fact]
    public void T1143HomeEndAndEmptyListHaveTheirOwnTargets()
    {
        Assert.Equal(0, MenuKeyboardRules.WalkTarget(MenuWalkKey.Home, focusedIndex: 2, walkIndex: 1, rowCount: 4));
        Assert.Equal(3, MenuKeyboardRules.WalkTarget(MenuWalkKey.End, focusedIndex: 0, walkIndex: 2, rowCount: 4));
        Assert.Null(MenuKeyboardRules.WalkTarget(MenuWalkKey.ArrowDown, null, null, 0));
        Assert.Null(MenuKeyboardRules.WalkTarget(MenuWalkKey.Home, null, null, 0));
    }

    [Fact]
    public void T1144FocusedRowOverridesWalkIndexThenNearEndEntry()
    {
        Assert.Equal(2, MenuKeyboardRules.WalkTarget(MenuWalkKey.ArrowDown, focusedIndex: 1, walkIndex: 3, rowCount: 4));
        Assert.Equal(0, MenuKeyboardRules.WalkTarget(MenuWalkKey.ArrowUp, focusedIndex: 1, walkIndex: 3, rowCount: 4));
        Assert.Equal(1, MenuKeyboardRules.WalkTarget(MenuWalkKey.ArrowDown, focusedIndex: null, walkIndex: 0, rowCount: 4));
        Assert.Equal(2, MenuKeyboardRules.WalkTarget(MenuWalkKey.ArrowUp, focusedIndex: null, walkIndex: 3, rowCount: 4));
        Assert.Equal(0, MenuKeyboardRules.WalkTarget(MenuWalkKey.ArrowDown, null, null, 4));
        Assert.Equal(3, MenuKeyboardRules.WalkTarget(MenuWalkKey.ArrowUp, null, null, 4));
    }

    [Fact]
    public void T1145WalkWrapsAndNormalizesStaleIndex()
    {
        Assert.Equal(0, MenuKeyboardRules.WalkTarget(MenuWalkKey.ArrowDown, focusedIndex: 2, walkIndex: null, rowCount: 3));
        Assert.Equal(2, MenuKeyboardRules.WalkTarget(MenuWalkKey.ArrowUp, focusedIndex: 0, walkIndex: null, rowCount: 3));
        Assert.Equal(0, MenuKeyboardRules.WalkTarget(MenuWalkKey.ArrowDown, null, walkIndex: 5, rowCount: 3));
        Assert.Equal(1, MenuKeyboardRules.WalkTarget(MenuWalkKey.ArrowUp, null, walkIndex: 5, rowCount: 3));
    }

    [Fact]
    public void T1146AutoFocusOnlyTargetsFirstEnabledRow()
    {
        Assert.Equal(0, MenuKeyboardRules.AutoFocusIndex(true, 3));
        Assert.Null(MenuKeyboardRules.AutoFocusIndex(true, 0));
        Assert.Null(MenuKeyboardRules.AutoFocusIndex(false, 3));
    }

    [Fact]
    public void T1147BlurAndPostSelectionRefocusHaveTheirOwnGates()
    {
        Assert.False(MenuKeyboardRules.WindowBlurCloses(false));
        Assert.True(MenuKeyboardRules.WindowBlurCloses(true));
        Assert.True(MenuKeyboardRules.RefocusAfterSelection(false, true));
        Assert.False(MenuKeyboardRules.RefocusAfterSelection(true, true));
        Assert.False(MenuKeyboardRules.RefocusAfterSelection(false, false));
    }
}
