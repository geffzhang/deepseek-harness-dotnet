namespace Dsh.Infra.Tests;

public class RiskConfirmationRulesTests
{
    [Fact]
    public void T1002ConfirmNeedsEnabledControlAndAcknowledgement()
    {
        Assert.False(RiskConfirmationRules.ConfirmDisabled(disabled: false, acknowledged: true));
        Assert.True(RiskConfirmationRules.ConfirmDisabled(disabled: false, acknowledged: false));
        Assert.True(RiskConfirmationRules.ConfirmDisabled(disabled: true, acknowledged: true));
        Assert.True(RiskConfirmationRules.ConfirmDisabled(disabled: true, acknowledged: false));
    }

    [Fact]
    public void T1003CheckboxDisabledFollowsOnlyCallerDisabled()
    {
        Assert.False(RiskConfirmationRules.CheckboxDisabled(disabled: false));
        Assert.True(RiskConfirmationRules.CheckboxDisabled(disabled: true));
    }

    [Fact]
    public void T1004ProjectionKeepsModalCheckedAndButtonVariants()
    {
        var view = RiskConfirmationRules.Project(open: true, acknowledged: true);

        Assert.True(view.ModalOpen);
        Assert.True(view.CheckboxChecked);
        Assert.True(view.CheckboxAutofocus);
        Assert.Equal(RiskConfirmationButtonVariant.Outline, view.CancelVariant);
        Assert.Equal(RiskConfirmationButtonVariant.Primary, view.ConfirmVariant);

        Assert.False(RiskConfirmationRules.Project(open: false, acknowledged: true).ModalOpen);
    }

    [Fact]
    public void T1005ProjectionKeepsCheckboxAndConfirmGatesIndependent()
    {
        var uncheckedEnabled = RiskConfirmationRules.Project(open: true, acknowledged: false);
        Assert.False(uncheckedEnabled.CheckboxDisabled);
        Assert.True(uncheckedEnabled.ConfirmDisabled);

        var uncheckedLocked = RiskConfirmationRules.Project(open: true, acknowledged: false, disabled: true);
        Assert.True(uncheckedLocked.CheckboxDisabled);
        Assert.True(uncheckedLocked.ConfirmDisabled);

        var acknowledged = RiskConfirmationRules.Project(open: true, acknowledged: true, disabled: true);
        Assert.True(acknowledged.CheckboxDisabled);
        Assert.True(acknowledged.ConfirmDisabled);
    }

    [Fact]
    public void T1006AcknowledgementChangePassesCheckboxValueThrough()
    {
        Assert.False(RiskConfirmationRules.AcknowledgementChange(checkboxChecked: false));
        Assert.True(RiskConfirmationRules.AcknowledgementChange(checkboxChecked: true));
    }

    [Fact]
    public void T1007FixedAutofocusAndWarningIconSize()
    {
        Assert.True(RiskConfirmationRules.ModalAutofocus);
        Assert.Equal(18, RiskConfirmationRules.WarningIconSize);
    }

    [Fact]
    public void T1008DefaultDisabledLeavesCheckboxEnabled()
    {
        var view = RiskConfirmationRules.Project(open: true, acknowledged: false);

        Assert.False(view.CheckboxDisabled);
        Assert.True(view.ConfirmDisabled);
    }
}
