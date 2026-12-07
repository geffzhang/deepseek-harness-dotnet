namespace Dsh.WorkingDirectory.Tests;

public sealed class DirectoryPickerAutoRulesTests
{
    private static DirectoryPickerHostFacts Facts(
        string platform = "linux",
        string bindHost = "127.0.0.1",
        bool remote = false,
        bool ssh = false,
        string? display = null,
        string? wayland = null,
        bool chooser = true) => new(bindHost, remote, platform, ssh, display, wayland, chooser);

    [Fact]
    public void T473RemoteTrustNonLoopbackAndSshForceBrowse()
    {
        Assert.Equal(DirectoryPickerBackendKind.Browse, DirectoryPickerAutoRules.Resolve(Facts(remote: true, display: ":0")));
        Assert.Equal(DirectoryPickerBackendKind.Browse, DirectoryPickerAutoRules.Resolve(Facts(bindHost: "0.0.0.0", display: ":0")));
        Assert.Equal(DirectoryPickerBackendKind.Browse, DirectoryPickerAutoRules.Resolve(Facts(ssh: true, display: ":0")));
    }

    [Fact]
    public void T474DarwinAndWin32AttendedHostsUseNative()
    {
        Assert.Equal(DirectoryPickerBackendKind.Native, DirectoryPickerAutoRules.Resolve(Facts(platform: "darwin")));
        Assert.Equal(DirectoryPickerBackendKind.Native, DirectoryPickerAutoRules.Resolve(Facts(platform: "win32")));
    }

    [Fact]
    public void T475LinuxNeedsDisplayAndChooserWithBlankEnvTreatedAsUnset()
    {
        Assert.Equal(DirectoryPickerBackendKind.Native,
            DirectoryPickerAutoRules.Resolve(Facts(display: "", wayland: ":0")));
        Assert.Equal(DirectoryPickerBackendKind.Browse,
            DirectoryPickerAutoRules.Resolve(Facts(display: "", wayland: "")));
        Assert.Equal(DirectoryPickerBackendKind.Browse,
            DirectoryPickerAutoRules.Resolve(Facts(display: ":0", chooser: false)));
        Assert.Equal(DirectoryPickerBackendKind.Browse,
            DirectoryPickerAutoRules.Resolve(Facts(platform: "freebsd", display: ":0")));
    }

    [Fact]
    public void T476PathProbeSkipsEmptySegmentsAndFindsExecutableChooser()
    {
        var separator = OperatingSystem.IsWindows() ? ';' : ':';
        var zenity = Path.Join("/opt/bin", "zenity");
        var kdialog = Path.Join("/usr/bin", "kdialog");
        var value = string.Join(separator, ["", "/missing", "/opt/bin", "", "/usr/bin"]);

        Assert.True(DirectoryPickerAutoRules.HasLinuxChooserBinary(
            value, candidate => candidate == zenity || candidate == kdialog));
        Assert.False(DirectoryPickerAutoRules.HasLinuxChooserBinary(value, _ => false));
        Assert.False(DirectoryPickerAutoRules.HasLinuxChooserBinary(null, _ => true));
    }
}
