namespace Dsh.Acp;

using System.Text;
using System.Text.RegularExpressions;

/// <summary>ACP 标准 MCP server 名称的归一化规则。</summary>
public static partial class AcpMcpNameRules
{
    [GeneratedRegex("^[A-Za-z0-9_-]{1,32}$", RegexOptions.CultureInvariant)]
    private static partial Regex ValidServerName();

    /// <summary>归一化名称；空白、控制字符或不合规则名字按上游拒绝或折叠。</summary>
    public static string Normalize(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (name.Trim().Length == 0 || name.Any(character => character < 0x20 || character == 0x7f))
        {
            throw AcpProtocolError.InvalidParams("mcpServers contains an invalid server name");
        }

        if (ValidServerName().IsMatch(name)) return name;

        var slug = name.Normalize(NormalizationForm.FormKD);
        slug = Regex.Replace(slug, "[^A-Za-z0-9_-]+", "_");
        slug = slug.Trim('_');
        if (slug.Length > 20) slug = slug[..20];
        return slug.Length == 0 ? "server" : slug;
    }
}
