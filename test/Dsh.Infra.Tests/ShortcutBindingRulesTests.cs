namespace Dsh.Infra.Tests;

public sealed class ShortcutBindingRulesTests
{
    [Fact]
    public void T753NormalizesPrimarySortsCodesAndOrdersModifiers()
    {
        var windows = ShortcutBindingRules.Normalize(
            new ShortcutBinding("KeyB", null, [ShortcutModifier.Primary, ShortcutModifier.Control, ShortcutModifier.Shift]),
            ShortcutPlatform.Windows);
        Assert.Equal("KeyB", windows.Code);
        Assert.Null(windows.SecondCode);
        Assert.Equal(new[] { "control", "shift" }, windows.Modifiers);

        var macos = ShortcutBindingRules.Normalize(
            new ShortcutBinding("KeyB", null, [ShortcutModifier.Primary, ShortcutModifier.Shift]),
            ShortcutPlatform.Macos);
        Assert.Equal(new[] { "shift", "meta" }, macos.Modifiers);

        var chord = ShortcutBindingRules.Normalize(
            new ShortcutBinding("KeyJ", "KeyK", [ShortcutModifier.Alt, ShortcutModifier.Shift]),
            ShortcutPlatform.Linux);
        Assert.Equal("KeyJ", chord.Code);
        Assert.Equal("KeyK", chord.SecondCode);
        Assert.Equal(new[] { "alt", "shift" }, chord.Modifiers);
    }

    [Fact]
    public void T754BuildsStableIndexAndPlatformKeycaps()
    {
        var binding = ShortcutBindingRules.Normalize(
            new ShortcutBinding("KeyB", null, [ShortcutModifier.Primary, ShortcutModifier.Shift]),
            ShortcutPlatform.Windows);
        Assert.Equal("control+shift+KeyB", ShortcutBindingRules.BindingKey(binding));

        var mac = ShortcutBindingRules.Present(
            ShortcutBindingRules.Normalize(
                new ShortcutBinding("KeyB", null, [ShortcutModifier.Primary, ShortcutModifier.Shift, ShortcutModifier.Control]),
                ShortcutPlatform.Macos),
            ShortcutPlatform.Macos);
        Assert.Equal(new[] { "⌃", "⇧", "⌘", "B" }, mac.Keys);
        Assert.Equal("Control+Shift+Meta+B", mac.Aria);

        var slash = ShortcutBindingRules.Present(
            ShortcutBindingRules.Normalize(
                new ShortcutBinding("Slash", null, [ShortcutModifier.Primary]),
                ShortcutPlatform.Windows),
            ShortcutPlatform.Windows);
        Assert.Equal(new[] { "Ctrl", "+", "/" }, slash.Keys);
        Assert.Equal("Control+/", slash.Aria);

        var empty = ShortcutBindingRules.Present(null, ShortcutPlatform.Linux);
        Assert.Empty(empty.Keys);
        Assert.Null(empty.Aria);
    }

    [Fact]
    public void T755AdmitsWebCombinationsByPlatform()
    {
        foreach (var platform in new[] { ShortcutPlatform.Windows, ShortcutPlatform.Macos })
        {
            var primary = platform == ShortcutPlatform.Macos ? ShortcutModifier.Meta : ShortcutModifier.Control;
            Assert.True(ShortcutBindingRules.IsWebBindingAllowed(
                ShortcutBindingRules.Normalize(new ShortcutBinding("Comma", null, [primary]), platform), platform));
            Assert.False(ShortcutBindingRules.IsWebBindingAllowed(
                ShortcutBindingRules.Normalize(new ShortcutBinding("Comma", null, [ShortcutModifier.Alt]), platform), platform));
            Assert.True(ShortcutBindingRules.IsWebBindingAllowed(
                ShortcutBindingRules.Normalize(
                    new ShortcutBinding("KeyB", null, [ShortcutModifier.Control, ShortcutModifier.Alt, ShortcutModifier.Shift]),
                    platform), platform));
            Assert.False(ShortcutBindingRules.IsWebBindingAllowed(
                ShortcutBindingRules.Normalize(new ShortcutBinding("KeyB", "KeyJ", []), platform), platform));
        }

        Assert.True(ShortcutBindingRules.IsWebBindingAllowed(
            ShortcutBindingRules.Normalize(
                new ShortcutBinding("Slash", null, [ShortcutModifier.Primary]), ShortcutPlatform.Linux),
            ShortcutPlatform.Linux));
        Assert.False(ShortcutBindingRules.IsWebBindingAllowed(
            ShortcutBindingRules.Normalize(
                new ShortcutBinding("KeyB", null, [ShortcutModifier.Control]), ShortcutPlatform.Linux),
            ShortcutPlatform.Linux));
    }

    [Fact]
    public void T756RejectsUnsupportedAndDuplicatePhysicalCodes()
    {
        var unsupported = Assert.Throws<InvalidDataException>(() => ShortcutBindingRules.Normalize(
            new ShortcutBinding("Unidentified", null, []), ShortcutPlatform.Macos));
        Assert.Equal("Unsupported shortcut code: Unidentified", unsupported.Message);

        var duplicate = Assert.Throws<InvalidDataException>(() => ShortcutBindingRules.Normalize(
            new ShortcutBinding("KeyB", "KeyB", []), ShortcutPlatform.Windows));
        Assert.Equal("Shortcut keys must be distinct", duplicate.Message);
    }
}
