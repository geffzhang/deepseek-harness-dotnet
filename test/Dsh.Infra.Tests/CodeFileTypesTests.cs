namespace Dsh.Infra.Tests;

public sealed class CodeFileTypesTests
{
    [Fact]
    public void T737ExactFileNameWinsOverExtension()
    {
        Assert.Equal("node", CodeFileTypes.Classify("package.json", "json"));
        Assert.Equal("docker", CodeFileTypes.Classify("dockerfile", "txt"));
        Assert.Equal("shell", CodeFileTypes.Classify(".bashrc", "bashrc"));
    }

    [Fact]
    public void T738PrefixAndSuffixRulesWinOverExtension()
    {
        Assert.Equal("docker", CodeFileTypes.Classify("dockerfile.dev", "dev"));
        Assert.Equal("env", CodeFileTypes.Classify(".env.production", "production"));
        Assert.Equal("angular", CodeFileTypes.Classify("hero.component.ts", "ts"));
        Assert.Equal("typescript", CodeFileTypes.Classify("hero.widget.ts", "ts"));
    }

    [Fact]
    public void T739DartUsesFlutterContextOnlyWhenPubspecSaysSo()
    {
        var flutter = new Dictionary<string, string?>
        {
            ["project\\pubspec.yaml"] = "dependencies:\n  flutter:\n    sdk: flutter\n",
        };
        Assert.Equal("flutter", CodeFileTypes.Classify("main.dart", "dart", flutter));

        var plain = new Dictionary<string, string?> { ["/project/pubspec.yaml"] = "name: app\n" };
        Assert.Equal("dart", CodeFileTypes.Classify("main.dart", "dart", plain));
        Assert.Equal("dart", CodeFileTypes.Classify("main.dart", "dart"));
    }

    [Fact]
    public void T740ExtensionFallbackAndLinkExtensions()
    {
        Assert.Equal("typescript", CodeFileTypes.Classify("index", "ts"));
        Assert.Null(CodeFileTypes.Classify("notes", "txt"));
        Assert.True(CodeFileTypes.IsLinkCodeExtension("TS"));
        Assert.False(CodeFileTypes.IsLinkCodeExtension("txt"));
        Assert.True(CodeFileTypes.IsCodeFileType("typescript"));
        Assert.False(CodeFileTypes.IsCodeFileType("plain"));
    }
}
