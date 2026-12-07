namespace Dsh.Session.Tests;

public sealed class SessionTelemetryUploadRulesTests
{
    [Fact]
    public void T521DisabledModeReadsNoTransportAndKeepsDefaultShutdown()
    {
        Assert.Equal(3000, SessionTelemetryRules.DefaultShutdownTimeoutMillis);
        Assert.Equal(3000, SessionTelemetryRules.ShutdownTimeoutFor(SessionTelemetryMode.Disabled, 1));
        Assert.Equal(3000, SessionTelemetryRules.ShutdownTimeoutFor(SessionTelemetryMode.FeedbackOnly, null));
        Assert.Equal(4500, SessionTelemetryRules.ShutdownTimeoutFor(SessionTelemetryMode.FeedbackOnly, 4500));

        SessionTelemetryRules.ValidateUploadConfig(SessionTelemetryMode.Disabled, null, -1, -1);
    }

    [Fact]
    public void T522UploadUrlMustBeNonEmptyHttpOrHttps()
    {
        SessionTelemetryRules.ValidateUploadConfig(SessionTelemetryMode.FeedbackOnly,
            "https://collector.example.com/v1/logs", null, null);

        Assert.Throws<ArgumentException>(() => SessionTelemetryRules.ValidateUploadConfig(
            SessionTelemetryMode.FeedbackOnly, "", null, null));
        Assert.Throws<ArgumentException>(() => SessionTelemetryRules.ValidateUploadConfig(
            SessionTelemetryMode.FeedbackOnly, "not a url", null, null));
        Assert.Throws<ArgumentException>(() => SessionTelemetryRules.ValidateUploadConfig(
            SessionTelemetryMode.FeedbackOnly, "ftp://collector.example.com/v1/logs", null, null));
    }

    [Fact]
    public void T523BatchAndShutdownBoundsAreEnforced()
    {
        Assert.Throws<ArgumentException>(() => SessionTelemetryRules.ValidateUploadConfig(
            SessionTelemetryMode.FeedbackOnly, "https://collector.example.com/v1/logs", 0, null));
        Assert.Throws<ArgumentException>(() => SessionTelemetryRules.ValidateUploadConfig(
            SessionTelemetryMode.FeedbackOnly, "https://collector.example.com/v1/logs", null, 0));
        Assert.Throws<ArgumentException>(() => SessionTelemetryRules.ValidateUploadConfig(
            SessionTelemetryMode.FeedbackOnly, "https://collector.example.com/v1/logs", null, 2_147_483_648));
    }

    [Fact]
    public void T524SeverityVocabularyMapsToOtElNumbers()
    {
        Assert.Equal(9, SessionTelemetryRules.SeverityNumber("info"));
        Assert.Equal(13, SessionTelemetryRules.SeverityNumber("warn"));
        Assert.Equal(17, SessionTelemetryRules.SeverityNumber("error"));
        Assert.Throws<ArgumentOutOfRangeException>(() => SessionTelemetryRules.SeverityNumber("trace"));
    }
}
