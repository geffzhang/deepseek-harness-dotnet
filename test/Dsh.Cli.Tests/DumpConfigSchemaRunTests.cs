namespace Dsh.Cli.Tests;

using Dsh.Loader;

/// <summary>
/// `N034`：--dump-config-schema 的产品路径真产出一份 JSON Schema，
/// 而不是只把调用记到接缝里。
/// </summary>
public sealed class DumpConfigSchemaRunTests
{
    [Fact]
    public async Task T2422ARealProfileProducesAJsonSchemaDocument()
    {
        var home = Path.Combine(Path.GetTempPath(), $"dsh-schema-{Guid.NewGuid():N}");
        Directory.CreateDirectory(home);
        var anchor = Path.Join(home, "install", "package.json");
        Directory.CreateDirectory(Path.GetDirectoryName(anchor)!);
        File.WriteAllText(anchor, "{\"name\":\"dsh-install\",\"version\":\"9.9.9\"}");

        try
        {
            var text = await RunDumpConfigSchema.GenerateAsync(
                "web", [], anchor, "9.9.9", home, "dsh", new PluginTable());

            Assert.EndsWith("\n", text, StringComparison.Ordinal);
            Assert.Contains("$schema", text, StringComparison.Ordinal);
            Assert.Contains("$defs", text, StringComparison.Ordinal);
            Assert.Contains("x-cordis", text, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(home))
            {
                Directory.Delete(home, recursive: true);
            }
        }
    }
}
