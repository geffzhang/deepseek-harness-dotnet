namespace Dsh.Infra;

/// <summary>一个 stdio profile 启动命令的逐字帮助描述。</summary>
public sealed record ProfileCommandSpec(
    string Name,
    string Description,
    string HelpFlags,
    string HelpDescription,
    string AfterText);

/// <summary>ACP 与 SDK profile 启动插件的纯描述与就绪服务名。</summary>
public static class ProfileStartupPolicy
{
    /// <summary>ACP bridge 等待的就绪服务。</summary>
    public const string AcpStartupService = "acpAppStartup";

    /// <summary>SDK JSON-RPC server 等待的就绪服务。</summary>
    public const string SdkStartupService = "sdkAppStartup";

    /// <summary>ACP profile 的零选项命令。</summary>
    public static ProfileCommandSpec AcpCommand() => new(
        "dsh --profile acp",
        "Serve automation clients over Agent Client Protocol stdio.",
        "-h, --help",
        "show this help",
        "\nExample:\n  dsh --profile acp     serve ACP until the client disconnects\n");

    /// <summary>SDK profile 的默认名。</summary>
    public static string ResolveSdkProfile(string? profile) => profile ?? "sdk";

    /// <summary>SDK profile 的零选项命令；profile 名进入命令语法与示例。</summary>
    public static ProfileCommandSpec SdkCommand(string? profile)
    {
        var resolved = ResolveSdkProfile(profile);
        return new ProfileCommandSpec(
            $"dsh --profile {resolved}",
            "Serve DeepSeek Harness SDK clients over stdio JSON-RPC.",
            "-h, --help",
            "show this help",
            $"\nExample:\n  dsh --profile {resolved}     serve one SDK runtime until its client disconnects\n");
    }
}
