namespace Dsh.Config;

using System.Text.RegularExpressions;
using Dsh.Infra;

/// <summary>pre-release flat credentials 文档的一次性迁移识别。</summary>
public static partial class CredentialMigrationRules
{
    /// <summary>这一版读的文档版本。</summary>
    public const int DocumentVersion = 1;

    [GeneratedRegex(@"^(%|---|\.\.\.)", RegexOptions.CultureInvariant)]
    private static partial Regex Directive();

    /// <summary>只有能证明是 flat layout 的文档才重写；其余返回 null，保留上游的响亮拒绝。</summary>
    public static string? RenderFlatLayoutMigration(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        object? document;
        try
        {
            document = YamlConfig.Load(text);
        }
        catch (Exception error) when (error is FormatException or InvalidOperationException)
        {
            return null;
        }

        if (document is not IDictionary<string, object?> map || map.Count == 0) return null;
        foreach (var line in text.Split('\n'))
        {
            if (Directive().IsMatch(line)) return null;
        }

        foreach (var (key, value) in map)
        {
            if (!CredentialGrammar.IsReferenceName(key) || value is not string scalar || scalar.Length == 0)
                return null;
        }

        var body = string.Join('\n', text.Split('\n').Select(line => line.Length == 0 ? line : "  " + line));
        return $"version: {DocumentVersion}\nrefs:\n{body}" + (text.EndsWith('\n') ? string.Empty : "\n");
    }
}
