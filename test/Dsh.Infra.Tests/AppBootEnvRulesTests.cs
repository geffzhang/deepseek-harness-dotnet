namespace Dsh.Infra.Tests;

public sealed class AppBootEnvRulesTests
{
    [Fact]
    public void T589BootstrapNamesAndPrefixesAreCaseInsensitive()
    {
        Assert.True(AppBootEnvRules.IsBootstrapOnly("path"));
        Assert.True(AppBootEnvRules.IsBootstrapOnly("NODE_OPTIONS"));
        Assert.True(AppBootEnvRules.IsBootstrapOnly("DSH_HOME"));
        Assert.True(AppBootEnvRules.IsBootstrapOnly("bash_func_x"));
        Assert.False(AppBootEnvRules.IsBootstrapOnly("MY_DSH_TOKEN_ALIAS"));
        Assert.False(AppBootEnvRules.IsBootstrapOnly("CUSTOM_VALUE"));
    }

    [Fact]
    public void T590OnlyHomeLayerMaySetProxyNames()
    {
        var values = new Dictionary<string, string> { ["HTTPS_PROXY"] = "http://proxy.test" };
        AppBootEnvRules.ValidateLayer("dsh", "/cwd/.env", "/home/.dsh/.env", true, values);
        Assert.Throws<InvalidOperationException>(() =>
            AppBootEnvRules.ValidateLayer("dsh", "/cwd/.env", "/home/.dsh/.env", false, values));

        Assert.Throws<InvalidOperationException>(() => AppBootEnvRules.ValidateLayer(
            "dsh", "/home/.dsh/.env", "/home/.dsh/.env", true,
            new Dictionary<string, string> { ["SSL_CERT_FILE"] = "cert.pem" }));
    }

    [Fact]
    public void T591RefusalNamesTheLayerAndTheWayOut()
    {
        var proxy = Assert.Throws<InvalidOperationException>(() => AppBootEnvRules.ValidateLayer(
            "dsh", "/cwd/.env", "/home/.dsh/.env", false,
            new Dictionary<string, string> { ["HTTP_PROXY"] = "http://proxy.test" }));
        Assert.Contains("/cwd/.env sets \"HTTP_PROXY\"", proxy.Message, StringComparison.Ordinal);
        Assert.Contains("put it in /home/.dsh/.env", proxy.Message, StringComparison.Ordinal);

        var ordinary = Assert.Throws<InvalidOperationException>(() => AppBootEnvRules.ValidateLayer(
            "dsh", "/cwd/.env", "/home/.dsh/.env", false,
            new Dictionary<string, string> { ["PATH"] = "/evil" }));
        Assert.Contains("export PATH instead of putting it in a .env file", ordinary.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void T592LayersAreOrderedAndInheritedValuesWin()
    {
        var layers = AppBootEnvRules.Merge(
            new Dictionary<string, string> { ["SHARED"] = "process", ["ONLY_PROCESS"] = "1" },
            new EnvLayer("project-env", "/cwd/.env",
                new Dictionary<string, string> { ["SHARED"] = "project", ["ONLY_PROJECT"] = "1" }),
            new EnvLayer("user-env", "/home/.dsh/.env",
                new Dictionary<string, string> { ["SHARED"] = "user", ["PROXY"] = "http://proxy.test" }));

        Assert.Equal(["process", "project-env", "user-env"], layers.Select(layer => layer.Source).ToArray());
        Assert.Equal("process", AppBootEnvRules.Resolve(layers, "SHARED"));
        Assert.Equal("1", AppBootEnvRules.Resolve(layers, "ONLY_PROJECT"));
        Assert.Equal("http://proxy.test", AppBootEnvRules.Resolve(layers, "PROXY"));
        Assert.Null(AppBootEnvRules.Resolve(layers, "ABSENT"));
    }
}
