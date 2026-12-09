namespace Dsh.Infra.Tests;

public class CardCopyFeedbackTests
{
    [Fact]
    public void T830SuccessFeedbackLastsOneSecondAndBlocksAnotherCopy()
    {
        using var feedback = new CardCopyFeedback();
        feedback.Copy("value");
        feedback.Resolve(true);
        Assert.True(feedback.Copied);
        feedback.Copy("value");
        Assert.Equal(1, feedback.WriteCalls);
        feedback.Advance(999);
        Assert.True(feedback.Copied);
        feedback.Advance(1);
        Assert.False(feedback.Copied);
        feedback.Copy("value");
        Assert.Equal(2, feedback.WriteCalls);
    }

    [Fact]
    public void T831RefusedWriteIsSilentAndLeavesTheControlCopyable()
    {
        using var feedback = new CardCopyFeedback();
        feedback.Copy("value");
        feedback.Resolve(false);
        Assert.False(feedback.Copied);
        Assert.False(feedback.InFlight);
        feedback.Advance(10_000);
        Assert.False(feedback.Copied);
        feedback.Copy("value again");
        Assert.Equal(2, feedback.WriteCalls);
        Assert.Equal("value again", feedback.LastWrittenText);
    }

    [Fact]
    public void T832ActivationsCoalesceWhileTheWriteIsInFlight()
    {
        using var feedback = new CardCopyFeedback();
        feedback.Copy("value");
        feedback.Copy("value");
        feedback.Copy("value");
        Assert.Equal(1, feedback.WriteCalls);
        Assert.True(feedback.InFlight);
        feedback.Resolve(true);
        Assert.True(feedback.Copied);
    }

    [Fact]
    public void T833ClosingTheCardInvalidatesAnInFlightWrite()
    {
        using var feedback = new CardCopyFeedback();
        feedback.Copy("value");
        feedback.Close();
        feedback.Resolve(true);
        Assert.False(feedback.Copied);
        feedback.Advance(10_000);
        Assert.False(feedback.Copied);
        feedback.Copy("after reopen");
        feedback.Resolve(true);
        Assert.True(feedback.Copied);
    }

    [Fact]
    public void T834UnmountInvalidatesAnInFlightWrite()
    {
        var feedback = new CardCopyFeedback();
        feedback.Copy("value");
        feedback.Dispose();
        feedback.Resolve(true);
        Assert.False(feedback.Copied);
        feedback.Advance(10_000);
        Assert.False(feedback.Copied);
        feedback.Copy("after unmount");
        Assert.Equal(1, feedback.WriteCalls);
    }
}
