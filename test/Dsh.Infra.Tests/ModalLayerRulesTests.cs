namespace Dsh.Infra.Tests;

public class ModalLayerRulesTests
{
    [Fact]
    public void T852ForegroundIsTheLastMatchingDialogOrMenu()
    {
        Assert.True(ModalLayerRules.MatchesModalSelector(new ModalElement("d", "dialog", true)));
        Assert.False(ModalLayerRules.MatchesModalSelector(new ModalElement("d", "dialog", false)));
        Assert.True(ModalLayerRules.MatchesModalSelector(new ModalElement("m", "menu", false)));

        var order = new[]
        {
            new ModalElement("d1", "dialog", true),
            new ModalElement("plain", "dialog", false),
            new ModalElement("d2", "dialog", true),
            new ModalElement("tail", "button", false),
        };
        Assert.Equal("d2", ModalLayerRules.SelectForeground(order));
        Assert.Null(ModalLayerRules.SelectForeground([new ModalElement("plain", "dialog", false)]));
    }

    [Fact]
    public void T853CloseTargetsOnlyTheForegroundLayer()
    {
        var lowerCalls = 0;
        var upperCalls = 0;
        var lower = new ModalRegistration("lower", () => lowerCalls += 1);
        var upper = new ModalRegistration("upper", () => upperCalls += 1);
        var stack = new[] { lower, upper };

        ModalLayerRules.CloseTopModal(stack, "lower");
        Assert.Equal(0, upperCalls);
        ModalLayerRules.CloseTopModal(stack, "upper");
        Assert.Equal(1, upperCalls);
        Assert.Equal(0, lowerCalls);
        ModalLayerRules.CloseTopModal([], null);
    }

    [Fact]
    public void T854CloseCallbackIsReadAtRequestTimeAndLayerStaysRegistered()
    {
        var first = 0;
        var second = 0;
        var layer = new ModalRegistration("dialog", () => first += 1);
        layer.SetClose(() => second += 1);
        var stack = new[] { layer };

        ModalLayerRules.CloseTopModal(stack, "dialog");
        Assert.Equal(0, first);
        Assert.Equal(1, second);
        // 调用方拒绝关闭时层仍在栈里，下一次请求仍用同一个入口。
        ModalLayerRules.CloseTopModal(stack, "dialog");
        Assert.Equal(2, second);
    }

    [Fact]
    public void T855AnchorsOutsideTheTopLayerYieldKeyboardInput()
    {
        var members = new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal)
        {
            ["lower"] = new HashSet<string>(StringComparer.Ordinal) { "lower" },
            ["upper"] = new HashSet<string>(StringComparer.Ordinal) { "upper", "inside" },
        };
        var stack = new[]
        {
            new ModalRegistration("lower", () => { }),
            new ModalRegistration("upper", () => { }),
        };

        Assert.False(ModalLayerRules.IsBehindModal(stack, null, members));
        Assert.False(ModalLayerRules.IsBehindModal(stack, "upper", members));
        Assert.False(ModalLayerRules.IsBehindModal(stack, "inside", members));
        Assert.True(ModalLayerRules.IsBehindModal(stack, "lower", members));
        Assert.True(ModalLayerRules.IsBehindModal(stack, "outside", members));
        Assert.False(ModalLayerRules.IsBehindModal([], "outside", members));
    }
}
