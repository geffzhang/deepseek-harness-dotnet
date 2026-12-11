namespace Dsh.Infra.Tests;

public class ReferenceChipRulesTests
{
    [Fact]
    public void T1264PlainRunKeepsTheSourceTextVerbatim()
    {
        const string source = "  # not a heading\n`not code` [x](y)  ";
        var run = ReferenceChipRules.PlainRun(source);
        Assert.Equal("plainRun", run.ClassName);
        Assert.Equal(source, run.Text);
    }

    [Fact]
    public void T1265ProjectionConstantsUseUpstreamLiterals()
    {
        Assert.Equal("plainRun", ReferenceChipRules.PlainRunClass);
        Assert.Equal("refChip", ReferenceChipRules.ChipClass);
        Assert.Equal("slashChip", ReferenceChipRules.SlashChipClass);
        Assert.Equal("refIcon", ReferenceChipRules.IconClass);
        Assert.Equal("fileMention", ReferenceChipRules.FileMentionClass);
        Assert.Equal(16, ReferenceChipRules.IconSize);
    }

    [Theory]
    [InlineData(ReferenceAppearance.Session, ReferenceIconKind.Session, "session")]
    [InlineData(ReferenceAppearance.File, ReferenceIconKind.File, "file")]
    [InlineData(ReferenceAppearance.Folder, ReferenceIconKind.Folder, "folder")]
    public void T1266DomainAppearancesCarryTheirIcon(
        ReferenceAppearance appearance, ReferenceIconKind icon, string attribute)
    {
        var chip = ReferenceChipRules.Project(appearance, "label", "title", activatable: false);
        Assert.Equal(appearance, chip.Appearance);
        Assert.Equal(icon, chip.Icon);
        Assert.Equal("refIcon", chip.IconClassName);
        Assert.Equal(16, chip.IconSize);
        Assert.Equal(attribute, chip.DataRefChip);
    }

    [Theory]
    [InlineData(ReferenceAppearance.Skill, "skill")]
    [InlineData(ReferenceAppearance.Command, "command")]
    public void T1267SlashAppearancesHaveNoReferenceIcon(ReferenceAppearance appearance, string attribute)
    {
        var chip = ReferenceChipRules.Project(appearance, "label", "title", activatable: false);
        Assert.Null(chip.Icon);
        Assert.Null(chip.IconClassName);
        Assert.Equal(16, chip.IconSize);
        Assert.Equal(attribute, chip.DataRefChip);
        Assert.Contains("slashChip", chip.ClassTokens);
    }

    [Fact]
    public void T1268EveryAppearanceHasItsOwnDataAttribute()
    {
        var attributes = Enum.GetValues<ReferenceAppearance>()
            .Select(appearance => ReferenceChipRules.Project(appearance, "l", "t", false).DataRefChip)
            .ToArray();
        Assert.Equal(
            ["session", "file", "folder", "skill", "command"],
            attributes);
    }

    [Fact]
    public void T1269ClassTokensFollowTheClsxBranches()
    {
        Assert.Equal(
            ["refChip"],
            ReferenceChipRules.Project(ReferenceAppearance.File, "l", "t", false).ClassTokens);
        Assert.Equal(
            ["refChip", "fileMention"],
            ReferenceChipRules.Project(ReferenceAppearance.File, "l", "t", true).ClassTokens);
        Assert.Equal(
            ["refChip", "slashChip"],
            ReferenceChipRules.Project(ReferenceAppearance.Skill, "l", "t", false).ClassTokens);
        Assert.Equal(
            ["refChip", "slashChip", "fileMention"],
            ReferenceChipRules.Project(ReferenceAppearance.Command, "l", "t", true).ClassTokens);
        Assert.DoesNotContain(
            string.Empty,
            Enum.GetValues<ReferenceAppearance>()
                .SelectMany(appearance => ReferenceChipRules.Project(appearance, "l", "t", true).ClassTokens));
    }

    [Fact]
    public void T1270ActivationDecidesButtonOrSpan()
    {
        Assert.False(ReferenceChipRules.Project(ReferenceAppearance.File, "l", "t", false).IsButton);
        Assert.True(ReferenceChipRules.Project(ReferenceAppearance.File, "l", "t", true).IsButton);
    }

    [Fact]
    public void T1271LabelAndTitleStayVerbatim()
    {
        const string label = "  docs/ readme.md  ";
        const string title = "A & B\n第二行";
        var chip = ReferenceChipRules.Project(ReferenceAppearance.File, label, title, true);
        Assert.Equal(label, chip.Label);
        Assert.Equal(title, chip.Title);
    }

    [Fact]
    public void T1272SingleClickAndKeyboardActivate()
    {
        Assert.True(ReferenceChipRules.CanActivate(1, true));
        Assert.True(ReferenceChipRules.CanActivate(1, null));
        Assert.True(ReferenceChipRules.CanActivate(0, true));
    }

    [Fact]
    public void T1273RepeatedClicksNeverActivate()
    {
        Assert.False(ReferenceChipRules.CanActivate(2, true));
        Assert.False(ReferenceChipRules.CanActivate(3, true));
        Assert.False(ReferenceChipRules.CanActivate(2, null));
    }

    [Fact]
    public void T1274PointerSelectionBlocksButKeyboardSelectionDoesNot()
    {
        Assert.False(ReferenceChipRules.CanActivate(1, false));
        Assert.True(ReferenceChipRules.CanActivate(0, false));
    }

    [Fact]
    public void T1275AbsentSelectionIsTreatedAsCollapsed()
    {
        Assert.True(ReferenceChipRules.CanActivate(1, null));
        Assert.True(ReferenceChipRules.CanActivate(0, null));
        Assert.False(ReferenceChipRules.CanActivate(1, false));
    }
}
