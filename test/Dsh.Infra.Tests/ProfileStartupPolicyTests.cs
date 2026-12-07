namespace Dsh.Infra.Tests;

public sealed class ProfileStartupPolicyTests
{
    [Fact]
    public void T477AcpCommandIsVerbatim()
    {
        var spec = ProfileStartupPolicy.AcpCommand();

        Assert.Equal("dsh --profile acp", spec.Name);
        Assert.Equal("Serve automation clients over Agent Client Protocol stdio.", spec.Description);
        Assert.Equal("-h, --help", spec.HelpFlags);
        Assert.Equal("show this help", spec.HelpDescription);
        Assert.Equal("\nExample:\n  dsh --profile acp     serve ACP until the client disconnects\n", spec.AfterText);
    }

    [Fact]
    public void T478SdkProfileDefaultsToSdk()
    {
        Assert.Equal("sdk", ProfileStartupPolicy.ResolveSdkProfile(null));
        var spec = ProfileStartupPolicy.SdkCommand(null);
        Assert.Equal("dsh --profile sdk", spec.Name);
    }

    [Fact]
    public void T479SdkCommandUsesTheSelectedProfileEverywhere()
    {
        var spec = ProfileStartupPolicy.SdkCommand("custom");

        Assert.Equal("dsh --profile custom", spec.Name);
        Assert.Equal("Serve DeepSeek Harness SDK clients over stdio JSON-RPC.", spec.Description);
        Assert.Equal("\nExample:\n  dsh --profile custom     serve one SDK runtime until its client disconnects\n", spec.AfterText);
    }

    [Fact]
    public void T480StartupServicesAreStableAndDistinct()
    {
        Assert.Equal("acpAppStartup", ProfileStartupPolicy.AcpStartupService);
        Assert.Equal("sdkAppStartup", ProfileStartupPolicy.SdkStartupService);
        Assert.NotEqual(ProfileStartupPolicy.AcpStartupService, ProfileStartupPolicy.SdkStartupService);
    }
}
