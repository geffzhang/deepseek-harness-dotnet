namespace Dsh.Infra.Tests;

public class ClipboardWriteRulesTests
{
    private static ClipboardWritePlan AsyncPlan(
        bool resolved = true,
        bool legacyAvailable = true) =>
        ClipboardWriteRules.Plan(
            "payload",
            hasClipboardObject: true,
            hasWriteText: true,
            legacyExecAvailable: legacyAvailable,
            asyncWriteResolved: resolved,
            legacyExecReturned: true,
            legacyExecThrew: false);

    private static ClipboardWritePlan LegacyPlan(
        string text = "payload",
        bool returned = true,
        bool threw = false,
        bool hasClipboardObject = false,
        bool hasWriteText = false,
        bool legacyAvailable = true) =>
        ClipboardWriteRules.Plan(
            text,
            hasClipboardObject: hasClipboardObject,
            hasWriteText: hasWriteText,
            legacyExecAvailable: legacyAvailable,
            asyncWriteResolved: false,
            legacyExecReturned: returned,
            legacyExecThrew: threw);

    [Fact]
    public void T1114AsyncWriteNeedsBothClipboardObjectAndWriteText()
    {
        Assert.True(ClipboardWriteRules.AsyncWriteAvailable(true, true));
        Assert.False(ClipboardWriteRules.AsyncWriteAvailable(true, false));
        Assert.False(ClipboardWriteRules.AsyncWriteAvailable(false, true));
        Assert.False(ClipboardWriteRules.AsyncWriteAvailable(false, false));
    }

    [Fact]
    public void T1115ChoosePathPrefersAsyncThenLegacy()
    {
        Assert.Equal(ClipboardHostPath.Async, ClipboardWriteRules.ChoosePath(true, true));
        Assert.Equal(ClipboardHostPath.Async, ClipboardWriteRules.ChoosePath(true, false));
        Assert.Equal(ClipboardHostPath.LegacyExec, ClipboardWriteRules.ChoosePath(false, true));
        Assert.Equal(ClipboardHostPath.None, ClipboardWriteRules.ChoosePath(false, false));
    }

    [Fact]
    public void T1116AsyncAcceptanceAndSuppressedRejection()
    {
        Assert.True(ClipboardWriteRules.AsyncAccepted(true));
        Assert.False(ClipboardWriteRules.AsyncAccepted(false));
        Assert.True(ClipboardWriteRules.FailureSuppressed(true, false, false, false));
        Assert.False(ClipboardWriteRules.FailureSuppressed(true, true, false, false));
    }

    [Fact]
    public void T1117AsyncRejectionDoesNotFallBackToLegacy()
    {
        var plan = AsyncPlan(resolved: false, legacyAvailable: true);

        Assert.Equal(ClipboardHostPath.Async, plan.Path);
        Assert.False(plan.Accepted);
        Assert.True(plan.AsyncAttempted);
        Assert.Equal("payload", plan.AsyncText);
        Assert.False(plan.LegacyAttempted);
        Assert.Null(plan.Command);
        Assert.Null(plan.TextareaValue);
        Assert.False(plan.TextareaCreated);
        Assert.False(plan.TextareaRemoved);
    }

    [Fact]
    public void T1118AsyncSuccessUsesExactTextWithoutLegacySideEffects()
    {
        var plan = AsyncPlan(resolved: true, legacyAvailable: true);

        Assert.Equal(ClipboardHostPath.Async, plan.Path);
        Assert.True(plan.Accepted);
        Assert.True(plan.AsyncAttempted);
        Assert.Equal("payload", plan.AsyncText);
        Assert.False(plan.LegacyAttempted);
        Assert.Null(plan.Command);
        Assert.False(plan.TextareaCreated);
    }

    [Fact]
    public void T1119LegacyCommandAndTextareaStyleConstants()
    {
        Assert.Equal(ClipboardWriteRules.CopyCommand, "copy");
        Assert.Equal(ClipboardWriteRules.ReadOnlyAttribute, "readonly");
        Assert.Equal(ClipboardWriteRules.TextareaPosition, "fixed");
        Assert.Equal(ClipboardWriteRules.TextareaLeft, "-9999px");

        var plan = LegacyPlan();
        Assert.Equal(ClipboardWriteRules.CopyCommand, plan.Command);
        Assert.Equal(ClipboardWriteRules.ReadOnlyAttribute, plan.ReadOnlyAttribute);
        Assert.Equal(ClipboardWriteRules.TextareaPosition, plan.TextareaPosition);
        Assert.Equal(ClipboardWriteRules.TextareaLeft, plan.TextareaLeft);
    }

    [Fact]
    public void T1120LegacyAcceptanceTreatsThrowAsRefusal()
    {
        Assert.True(ClipboardWriteRules.LegacyAccepted(true, false));
        Assert.False(ClipboardWriteRules.LegacyAccepted(false, false));
        Assert.False(ClipboardWriteRules.LegacyAccepted(true, true));
        Assert.False(ClipboardWriteRules.LegacyAccepted(false, true));
        Assert.True(ClipboardWriteRules.FailureSuppressed(false, true, true, true));
        Assert.False(ClipboardWriteRules.FailureSuppressed(false, true, true, false));
    }

    [Fact]
    public void T1121LegacyPlanCarriesExactTextEvenWhenEmpty()
    {
        var plan = LegacyPlan();
        Assert.Equal(ClipboardHostPath.LegacyExec, plan.Path);
        Assert.True(plan.Accepted);
        Assert.False(plan.AsyncAttempted);
        Assert.Null(plan.AsyncText);
        Assert.True(plan.LegacyAttempted);
        Assert.Equal("copy", plan.Command);
        Assert.Equal("payload", plan.TextareaValue);
        Assert.True(plan.TextareaCreated);
        Assert.True(plan.TextareaRemoved);

        var empty = LegacyPlan(text: string.Empty);
        Assert.True(empty.Accepted);
        Assert.Equal(string.Empty, empty.TextareaValue);
    }

    [Fact]
    public void T1122LegacyThrowStillRemovesTextareaAndReportsFalse()
    {
        var thrown = LegacyPlan(returned: true, threw: true);
        Assert.False(thrown.Accepted);
        Assert.True(thrown.TextareaCreated);
        Assert.True(thrown.TextareaRemoved);
        Assert.True(thrown.FailureSuppressed);

        var refused = LegacyPlan(returned: false, threw: false);
        Assert.False(refused.Accepted);
        Assert.True(refused.TextareaRemoved);
        Assert.False(refused.FailureSuppressed);
    }

    [Fact]
    public void T1123NoHostPathHasNoSideEffects()
    {
        var plan = ClipboardWriteRules.Plan(
            "payload",
            hasClipboardObject: false,
            hasWriteText: false,
            legacyExecAvailable: false,
            asyncWriteResolved: false,
            legacyExecReturned: false,
            legacyExecThrew: false);

        Assert.Equal(ClipboardHostPath.None, plan.Path);
        Assert.False(plan.Accepted);
        Assert.False(plan.AsyncAttempted);
        Assert.Null(plan.AsyncText);
        Assert.False(plan.LegacyAttempted);
        Assert.Null(plan.Command);
        Assert.Null(plan.TextareaValue);
        Assert.False(plan.TextareaCreated);
        Assert.False(plan.TextareaRemoved);
        Assert.False(plan.FailureSuppressed);
    }

    [Fact]
    public void T1124ClipboardObjectWithoutWriteTextFallsBackOnlyWhenLegacyExists()
    {
        var withLegacy = LegacyPlan(hasClipboardObject: true, hasWriteText: false, legacyAvailable: true);
        Assert.Equal(ClipboardHostPath.LegacyExec, withLegacy.Path);
        Assert.True(withLegacy.Accepted);
        Assert.False(withLegacy.AsyncAttempted);
        Assert.Null(withLegacy.AsyncText);
        Assert.True(withLegacy.LegacyAttempted);

        var withoutLegacy = LegacyPlan(hasClipboardObject: true, hasWriteText: false, legacyAvailable: false);
        Assert.Equal(ClipboardHostPath.None, withoutLegacy.Path);
        Assert.False(withoutLegacy.Accepted);

        var noClipboardObject = ClipboardWriteRules.Plan(
            "payload",
            hasClipboardObject: false,
            hasWriteText: true,
            legacyExecAvailable: true,
            asyncWriteResolved: true,
            legacyExecReturned: true,
            legacyExecThrew: false);
        Assert.Equal(ClipboardHostPath.LegacyExec, noClipboardObject.Path);
        Assert.True(noClipboardObject.Accepted);
        Assert.False(noClipboardObject.AsyncAttempted);
        Assert.Null(noClipboardObject.AsyncText);
        Assert.True(noClipboardObject.LegacyAttempted);
    }
}
