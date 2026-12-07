namespace Dsh.Infra.Tests;

using System.Text.Json.Nodes;

public sealed class PrimaryRuntimeRulesTests
{
    private static JsonObject Modern() => new()
    {
        ["desktopVersion"] = "1.2.3",
        ["platform"] = "linux",
        ["arch"] = "x64",
        ["payloadDigest"] = new string('a', 64),
        ["python"] = "3.12.1",
        ["node"] = "20.11.0",
        ["pnpm"] = "9.1.0",
        ["pythonPackages"] = new JsonObject
        {
            ["NumPy"] = "1.26.4",
            ["pandas"] = "2.1.4",
        },
    };

    [Fact]
    public void T529ModernManifestIsValidatedAndNormalized()
    {
        var manifest = PrimaryRuntimeRules.Parse(Modern());

        Assert.Equal("linux", manifest.Platform);
        Assert.Equal("x64", manifest.Arch);
        Assert.Equal("3.12.1", manifest.Python);
        Assert.Equal("20.11.0", manifest.Node);
        Assert.Equal("9.1.0", manifest.Pnpm);
        Assert.Equal(new string('a', 64), manifest.PayloadDigest);
        Assert.Equal("1.26.4", manifest.PythonPackages["numpy"]);
    }

    [Fact]
    public void T530LegacyComponentsNormalizeAndConflictsFailLoud()
    {
        var legacy = new JsonObject
        {
            ["desktopVersion"] = "1.2.3",
            ["platform"] = "win32",
            ["arch"] = "arm64",
            ["components"] = new JsonObject
            {
                ["python"] = "3.11.8",
                ["node"] = "20.0.0",
                ["pnpm"] = "8.15.0",
                ["numpy"] = "1.26.4",
                ["pandas"] = "2.0.0",
            },
        };

        var manifest = PrimaryRuntimeRules.Parse(legacy);
        Assert.Equal("3.11.8", manifest.Python);
        Assert.Equal("20.0.0", manifest.Node);
        Assert.Empty(manifest.PythonPackages);

        var mixed = Modern();
        mixed["components"] = new JsonObject { ["python"] = "3.11.8" };
        Assert.Throws<ArgumentException>(() => PrimaryRuntimeRules.Parse(mixed));

        var conflict = (JsonObject)legacy.DeepClone();
        conflict["pythonPackages"] = new JsonObject { ["numpy"] = "1.25.0" };
        var error = Assert.Throws<ArgumentException>(() => PrimaryRuntimeRules.Parse(conflict));
        Assert.Equal("primary runtime: conflicting numpy distribution version", error.Message);
    }

    [Fact]
    public void T531MalformedVersionsPlatformsDigestAndDuplicatesAreRejected()
    {
        void AssertInvalid(Action<JsonObject> mutate)
        {
            var value = Modern();
            mutate(value);
            Assert.Throws<ArgumentException>(() => PrimaryRuntimeRules.Parse(value));
        }

        AssertInvalid(value => value["platform"] = "freebsd");
        AssertInvalid(value => value["arch"] = "ia32");
        AssertInvalid(value => value["python"] = "3.12");
        AssertInvalid(value => value["pnpm"] = null);
        AssertInvalid(value => value.Remove("node"));
        AssertInvalid(value => value["payloadDigest"] = new string('A', 64));
        AssertInvalid(value => value["pythonPackages"] = new JsonObject
        {
            ["foo-bar"] = "1.0",
            ["foo_bar"] = "2.0",
        });
    }

    [Fact]
    public void T532DependencyPathsFollowTheTargetPlatform()
    {
        var manifest = PrimaryRuntimeRules.Parse(Modern());
        var paths = PrimaryRuntimeRules.Paths("/payload", manifest);
        var dependencies = Path.Combine("/payload", "dependencies");

        Assert.Equal(Path.Combine(dependencies, "python", "bin", "python3"), paths.Python);
        Assert.Equal(Path.Combine(dependencies, "python", "lib", "python3.12", "site-packages"), paths.PythonPackages);
        Assert.Equal(Path.Combine(dependencies, "node", "bin", "node"), paths.Node);
        Assert.Equal(Path.Combine(dependencies, "node", "node_modules"), paths.NodePackages);
        Assert.Equal(Path.Combine(dependencies, "pnpm", "bin", "pnpm.mjs"), paths.Pnpm);

        var windows = PrimaryRuntimeRules.Parse(new JsonObject
        {
            ["desktopVersion"] = "1.2.3",
            ["platform"] = "win32",
            ["arch"] = "x64",
            ["python"] = "3.11.8",
            ["pythonPackages"] = new JsonObject(),
        });
        var windowsPaths = PrimaryRuntimeRules.Paths("/payload", windows);
        Assert.Equal(Path.Combine(dependencies, "python", "python.exe"), windowsPaths.Python);
        Assert.Equal(Path.Combine(dependencies, "python", "Lib", "site-packages"), windowsPaths.PythonPackages);
        Assert.Null(windowsPaths.Node);
        Assert.Null(windowsPaths.Pnpm);
    }
}
