namespace Dsh.Infra.Tests;

public sealed class ShortcutConfigurationRulesTests
{
    [Fact]
    public void T757ClassifiesReservedUnsupportedAndModifierlessBindings()
    {
        var desktop = ShortcutConfigurationRules.BindingIssueFor(
            N("KeyC", null, ShortcutModifier.Primary), ShortcutRuntime.Desktop, ShortcutPlatform.Windows);
        Assert.Null(desktop);

        var web = ShortcutConfigurationRules.BindingIssueFor(
            N("KeyC", null, ShortcutModifier.Primary), ShortcutRuntime.Web, ShortcutPlatform.Windows);
        Assert.Equal(ShortcutIssue.Reserved, web);

        var noModifier = ShortcutConfigurationRules.BindingIssueFor(
            N("KeyB", null), ShortcutRuntime.Web, ShortcutPlatform.Windows);
        Assert.Equal(ShortcutIssue.ModifierRequired, noModifier);

        var chord = ShortcutConfigurationRules.BindingIssueFor(
            N("KeyB", "KeyJ"), ShortcutRuntime.Web, ShortcutPlatform.Windows);
        Assert.Equal(ShortcutIssue.UnsupportedKey, chord);
    }

    [Fact]
    public void T758DetectsExactAndChordContainmentOverlaps()
    {
        var exact = N("KeyB", null, ShortcutModifier.Control);
        var same = N("KeyB", null, ShortcutModifier.Primary);
        Assert.True(ShortcutConfigurationRules.OverlappingBindings(exact, same));

        var chord = N("KeyB", "KeyJ", ShortcutModifier.Control);
        Assert.True(ShortcutConfigurationRules.OverlappingBindings(exact, chord));
        Assert.True(ShortcutConfigurationRules.OverlappingBindings(chord, exact));
        Assert.False(ShortcutConfigurationRules.OverlappingBindings(chord, N("KeyB", "KeyK", ShortcutModifier.Control)));
        Assert.False(ShortcutConfigurationRules.OverlappingBindings(exact, N("KeyB", null, ShortcutModifier.Alt)));
    }

    [Fact]
    public void T759EffectiveRowsResolveOverridesConflictsAndFixedOwners()
    {
        var definitions = new[]
        {
            Def("a.toggle", "KeyB", ShortcutModifier.Primary),
            Def("b.toggle", "KeyB", ShortcutModifier.Primary),
            Def("f.toggle", "KeyF", ShortcutModifier.Control, fixedBinding: true),
            Def("g.toggle", "KeyF", ShortcutModifier.Control),
        };
        var document = Doc(new Dictionary<string, Dictionary<string, NormalizedShortcutBinding?>>());

        var rows = ShortcutConfigurationRules.EffectiveShortcuts(
            definitions, document, ShortcutRuntime.Desktop, ShortcutPlatform.Windows);
        Assert.Equal(new[] { "a.toggle", "b.toggle", "g.toggle" }, rows.Select(row => row.Id).ToArray());
        Assert.Equal(new[] { "b.toggle" }, rows[0].Conflicts);
        Assert.Equal(new[] { "a.toggle" }, rows[1].Conflicts);
        Assert.Equal(new[] { "f.toggle" }, rows[2].Conflicts);

        var overridden = ShortcutConfigurationRules.Edit(
            document,
            new SetShortcutEdit("a.toggle", new ShortcutBinding("KeyB", null, [ShortcutModifier.Primary])),
            ShortcutRuntime.Desktop,
            ShortcutPlatform.Windows);
        var changed = ShortcutConfigurationRules.EffectiveShortcuts(
            definitions, overridden, ShortcutRuntime.Desktop, ShortcutPlatform.Windows);
        Assert.True(changed[0].Modified);
        Assert.Empty(changed[0].Conflicts);
        Assert.Equal(new[] { "a.toggle" }, changed[1].Conflicts);
    }

    [Fact]
    public void T760EditsStayInsideCurrentProfile()
    {
        var dormant = N("KeyM", null, ShortcutModifier.Control);
        var document = Doc(new Dictionary<string, Dictionary<string, NormalizedShortcutBinding?>>
        {
            ["desktop:macos"] = new(StringComparer.Ordinal) { ["x.toggle"] = dormant },
            ["desktop:windows"] = new(StringComparer.Ordinal) { ["old.toggle"] = N("KeyX", null, ShortcutModifier.Control) },
        });

        var set = ShortcutConfigurationRules.Edit(
            document,
            new SetShortcutEdit("new.toggle", new ShortcutBinding("KeyK", null, [ShortcutModifier.Primary])),
            ShortcutRuntime.Desktop,
            ShortcutPlatform.Windows);
        Assert.Equal(2, set.SchemaVersion);
        AssertNormalized(dormant, set.Profiles["desktop:macos"]["x.toggle"]);
        AssertNormalized(N("KeyK", null, ShortcutModifier.Control), set.Profiles["desktop:windows"]["new.toggle"]);

        var reset = ShortcutConfigurationRules.Edit(
            set, new ResetAllShortcutEdit(), ShortcutRuntime.Desktop, ShortcutPlatform.Windows);
        Assert.Empty(reset.Profiles["desktop:windows"]);
        AssertNormalized(dormant, reset.Profiles["desktop:macos"]["x.toggle"]);
    }

    private static void AssertNormalized(NormalizedShortcutBinding? expected, NormalizedShortcutBinding? actual)
    {
        Assert.NotNull(actual);
        Assert.Equal(expected!.Code, actual.Code);
        Assert.Equal(expected.SecondCode, actual.SecondCode);
        Assert.Equal(expected.Modifiers, actual.Modifiers);
    }

    private static NormalizedShortcutBinding N(
        string code, string? secondCode, params ShortcutModifier[] modifiers) =>
        ShortcutBindingRules.Normalize(
            new ShortcutBinding(code, secondCode, modifiers), ShortcutPlatform.Windows);

    private static ShortcutDefinition Def(
        string id, string code, ShortcutModifier modifier, bool fixedBinding = false)
    {
        var binding = new ShortcutBinding(code, null, [modifier]);
        return fixedBinding
            ? new ShortcutDefinition(id, new Dictionary<string, ShortcutBinding>(StringComparer.Ordinal), [binding])
            : new ShortcutDefinition(id, new Dictionary<string, ShortcutBinding>(StringComparer.Ordinal)
            {
                ["desktop:windows"] = binding,
            });
    }

    private static ShortcutDocument Doc(
        Dictionary<string, Dictionary<string, NormalizedShortcutBinding?>> profiles) => new(1, profiles);
}
