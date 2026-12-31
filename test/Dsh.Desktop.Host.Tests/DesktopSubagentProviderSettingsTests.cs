namespace Dsh.Desktop.Host.Tests;

using System.Text.Json.Nodes;
using Dsh.AgentLoop;
using Dsh.TestSupport.Fixtures;

/// <summary>
/// N037 Host 设置装配判据：桌面 <c>config.json</c> 的四后端外部 provider 配置解析、校验与真宿主注册。
/// </summary>
public sealed class DesktopSubagentProviderSettingsTests
{
    [Fact]
    public void T3114ReadsFourConfiguredBackendsWithDefaultsAndExplicitFields()
    {
        using var files = FileSystemFixture.Create("desktop-provider-settings-all");
        var path = files.PathOf("config.json");
        File.WriteAllText(path, Config(
            """
            {"backend":"dsh-sdk","providerName":"sdk-child","dshHome":"C:/dsh-home","provider":"deepseek-official",
             "model":"deepseek-v4-flash","maxTokens":4096,"shutdownTimeoutMs":250,
             "env":{"DSH_CHILD_KEY":"value"},"disposeEofGraceMs":1200,"disposeGraceMs":900}
            """,
            """
            {"backend":"acp","command":"node","args":["acp-server.js"],"permission":"allow"}
            """,
            """
            {"backend":"codex","providerName":"codex-child","model":"gpt-5","permissionMode":"approveForMe"}
            """,
            """
            {"backend":"claude-code","permissionMode":"plan","model":"claude-sonnet"}
            """));

        var providers = DesktopSubagentProviderSettings.Read(path);
        Assert.Equal(4, providers.Count);
        Assert.Equal("dsh-sdk", providers[0].Backend);
        Assert.Equal("sdk-child", providers[0].ProviderName);
        var sdk = Assert.IsType<ConfiguredSdkProvider>(providers[0]);
        Assert.Equal("C:/dsh-home", sdk.Config.DshHome);
        Assert.Equal("deepseek-v4-flash", sdk.Config.Model);
        Assert.Equal(4096, sdk.Config.MaxTokens);
        Assert.Equal(250, sdk.Config.ShutdownTimeoutMs);
        Assert.Equal(1200, sdk.Config.DisposeEofGraceMs);
        Assert.Equal("value", sdk.Config.Env["DSH_CHILD_KEY"]);
        Assert.Equal(SdkSubagentConfig.DefaultProfile, sdk.Config.Profile);

        Assert.Equal("acp", providers[1].Backend);
        Assert.Equal(AcpSubagentConfig.DefaultProviderName, providers[1].ProviderName);
        var acp = Assert.IsType<ConfiguredAcpProvider>(providers[1]);
        Assert.Equal("node", acp.Config.Command);
        Assert.Equal(["acp-server.js"], acp.Config.Args);
        Assert.Equal(AcpSubagentPermissionPolicy.Allow, acp.Config.Permission);

        Assert.Equal("codex-child", providers[2].ProviderName);
        var codex = Assert.IsType<ConfiguredCodexProvider>(providers[2]);
        Assert.Equal(CodexSubagentConfig.DefaultCommand, codex.Config.Command);
        Assert.Equal(CodexSubagentConfig.DefaultArgs, codex.Config.Args);
        Assert.Equal("gpt-5", codex.Config.Model);
        Assert.Equal(CodexSubagentPermissionMode.ApproveForMe, codex.Config.PermissionMode);

        Assert.Equal(ClaudeCodeSubagentConfig.DefaultProviderName, providers[3].ProviderName);
        var claude = Assert.IsType<ConfiguredClaudeCodeProvider>(providers[3]);
        Assert.Equal("claude", claude.Config.Command);
        Assert.Equal("claude-sonnet", claude.Config.Model);
        Assert.Equal(ClaudeCodeSubagentPermissionMode.Plan, claude.Config.PermissionMode);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("""[{"id":"delegation","name":"desktop-subagent","config":{"provider":"spawn"}}]""")]
    [InlineData("""[{"id":"providers","name":"desktop-subagent-providers","config":{"providers":[]}}]""")]
    public void T3115AbsentEntryAndEmptyProvidersYieldNoConfiguration(string document)
    {
        using var files = FileSystemFixture.Create("desktop-provider-settings-empty");
        var path = files.PathOf("config.json");
        File.WriteAllText(path, document);
        Assert.Empty(DesktopSubagentProviderSettings.Read(path));
    }

    [Fact]
    public void T3116RejectsDuplicateProviderNames()
    {
        using var files = FileSystemFixture.Create("desktop-provider-settings-dup");
        var path = files.PathOf("config.json");
        File.WriteAllText(path, Config(
            """{"backend":"codex","providerName":"same"}""",
            """{"backend":"claude-code","providerName":"same"}"""));

        var error = Assert.Throws<InvalidOperationException>(() => DesktopSubagentProviderSettings.Read(path));
        Assert.Contains("duplicate provider name", error.Message);
    }

    [Fact]
    public void T3117RejectsUnknownBackend()
    {
        using var files = FileSystemFixture.Create("desktop-provider-settings-unknown");
        var path = files.PathOf("config.json");
        File.WriteAllText(path, Config("""{"backend":"mystery"}"""));

        var error = Assert.Throws<InvalidOperationException>(() => DesktopSubagentProviderSettings.Read(path));
        Assert.Contains("unknown backend", error.Message);
    }

    [Theory]
    [InlineData("""{"backend":"acp","command":"node","permission":"maybe"}""", "unknown acp permission")]
    [InlineData("""{"backend":"codex","permissionMode":"auto"}""", "unknown codex permissionMode")]
    [InlineData("""{"backend":"claude-code","permissionMode":"reject"}""", "unknown claude-code permissionMode")]
    public void T3118RejectsInvalidPermissionEnums(string entry, string expected)
    {
        using var files = FileSystemFixture.Create("desktop-provider-settings-enum");
        var path = files.PathOf("config.json");
        File.WriteAllText(path, Config(entry));

        var error = Assert.Throws<InvalidOperationException>(() => DesktopSubagentProviderSettings.Read(path));
        Assert.Contains(expected, error.Message);
    }

    [Theory]
    [InlineData("""{"backend":"codex","disposeGraceMs":-1}""", "positive finite number")]
    [InlineData("""{"backend":"dsh-sdk","dshHome":"relative/path"}""", "absolute path")]
    [InlineData("""{"backend":"dsh-sdk","dshHome":"C:/dsh","maxTokens":0}""", "positive integer")]
    [InlineData("""{"backend":"acp"}""", "nonempty 'command'")]
    [InlineData("""{"backend":"codex","env":["not-an-object"]}""", "object of strings")]
    public void T3119RejectsInvalidNumbersAndMissingRequiredFields(string entry, string expected)
    {
        using var files = FileSystemFixture.Create("desktop-provider-settings-fields");
        var path = files.PathOf("config.json");
        File.WriteAllText(path, Config(entry));

        var error = Assert.ThrowsAny<Exception>(() => DesktopSubagentProviderSettings.Read(path));
        Assert.Contains(expected, error.Message);
    }

    [Theory]
    [InlineData("{}", "top-level array")]
    [InlineData("{not json", "not valid JSON")]
    [InlineData("""[{"name":"desktop-subagent-providers","config":{"providers":{}}}]""", "providers to be an array")]
    [InlineData(
        """[{"name":"desktop-subagent-providers","config":{"providers":[]}},{"name":"desktop-subagent-providers","config":{"providers":[]}}]""",
        "duplicate configuration entry")]
    public void T3120RejectsMalformedConfigDocument(string document, string expected)
    {
        using var files = FileSystemFixture.Create("desktop-provider-settings-malformed");
        var path = files.PathOf("config.json");
        File.WriteAllText(path, document);

        var error = Assert.Throws<InvalidOperationException>(() => DesktopSubagentProviderSettings.Read(path));
        Assert.Contains(expected, error.Message);
    }

    [Fact]
    public async Task T3121HostStartRegistersAllConfiguredProvidersAndUnmountsOnDispose()
    {
        using var files = FileSystemFixture.Create("desktop-provider-settings-host");
        var path = files.PathOf("config.json");
        File.WriteAllText(path, Config(
            """{"backend":"dsh-sdk","providerName":"sdk-child","dshHome":"C:/dsh-home"}""",
            """{"backend":"acp","providerName":"acp-child","command":"node"}""",
            """{"backend":"codex","providerName":"codex-child"}""",
            """{"backend":"claude-code","providerName":"claude-child"}"""));

        var boot = await DesktopHost.StartAsync(files.Root, path);
        try
        {
            var runtime = boot.Context.Get<SubagentRuntime>(SubagentRuntime.ServiceName)!;
            Assert.Equal(["acp-child", "claude-child", "codex-child", "fork", "sdk-child", "spawn"], runtime.ProviderNames);
        }
        finally
        {
            await boot.Context.Fiber.DisposeAsync().WaitAsync(TimeSpan.FromSeconds(10));
        }
    }

    [Fact]
    public async Task T3122HostStartWithDefaultConfigRegistersNoExternalProviders()
    {
        using var files = FileSystemFixture.Create("desktop-provider-settings-default");
        var path = files.PathOf("config.json");
        await File.WriteAllTextAsync(path, "[]\n");

        var boot = await DesktopHost.StartAsync(files.Root, path);
        try
        {
            var runtime = boot.Context.Get<SubagentRuntime>(SubagentRuntime.ServiceName)!;
            // 默认配置没有外部 provider；进程内 spawn/fork 由宿主默认装配（对齐上游 base bundle）。
            Assert.Equal(["fork", "spawn"], runtime.ProviderNames);
        }
        finally
        {
            await boot.Context.Fiber.DisposeAsync().WaitAsync(TimeSpan.FromSeconds(10));
        }
    }

    [Fact]
    public async Task T3123HostStartFailsLoudlyOnInvalidProviderConfig()
    {
        using var files = FileSystemFixture.Create("desktop-provider-settings-loud");
        var path = files.PathOf("config.json");
        File.WriteAllText(path, Config("""{"backend":"not-a-backend"}"""));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => DesktopHost.StartAsync(files.Root, path));
        Assert.Contains("unknown backend", error.Message);
    }

    [Fact]
    public async Task T3124HostStartPreservesDesktopSubagentModelSelectionAlongsideProviders()
    {
        using var files = FileSystemFixture.Create("desktop-provider-settings-coexist");
        var path = files.PathOf("config.json");
        File.WriteAllText(path,
            """
            [
              {"id":"delegation","name":"desktop-subagent","config":{
                "provider":"spawn",
                "modelSelection":{"enabled":true,"allowedModels":[{"provider":"p","model":"m"}]}
              }},
              {"id":"providers","name":"desktop-subagent-providers","config":{
                "providers":[{"backend":"codex","providerName":"codex-child"}]
              }}
            ]
            """);

        var boot = await DesktopHost.StartAsync(files.Root, path);
        try
        {
            var runtime = boot.Context.Get<SubagentRuntime>(SubagentRuntime.ServiceName)!;
            Assert.Equal(["codex-child", "fork", "spawn"], runtime.ProviderNames);
        }
        finally
        {
            await boot.Context.Fiber.DisposeAsync().WaitAsync(TimeSpan.FromSeconds(10));
        }
    }

    [Fact]
    public async Task T3125InstallRollsBackAlreadyRegisteredProvidersOnLaterFailure()
    {
        using var files = FileSystemFixture.Create("desktop-provider-settings-rollback");
        var path = files.PathOf("config.json");
        await File.WriteAllTextAsync(path, "[]\n");
        var badPath = files.PathOf("bad.json");
        File.WriteAllText(badPath, Config(
            """{"backend":"codex","providerName":"codex-child"}""",
            """{"backend":"acp","command":"node","permission":"maybe"}"""));

        var boot = await DesktopHost.StartAsync(files.Root, path);
        try
        {
            var runtime = boot.Context.Get<SubagentRuntime>(SubagentRuntime.ServiceName)!;
            Assert.Throws<InvalidOperationException>(
                () => DesktopSubagentProviderSettings.Install(boot.Context, badPath));
            Assert.Equal(["fork", "spawn"], runtime.ProviderNames);
        }
        finally
        {
            await boot.Context.Fiber.DisposeAsync().WaitAsync(TimeSpan.FromSeconds(10));
        }
    }

    private static string Config(params string[] providers) =>
        "[{\"id\":\"providers\",\"name\":\"desktop-subagent-providers\",\"config\":{\"providers\":["
        + string.Join(",", providers) + "]}}]";
}
