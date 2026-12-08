namespace Dsh.Infra;

using System.Text.RegularExpressions;

/// <summary>tool-lsp 的 file: URI 显示解析（上游 renderUri / filePath）。</summary>
public static partial class LspUriRendering
{
    [GeneratedRegex("^/[a-z](?::|%3a)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DrivePath();

    /// <summary>把目标 URI 按工作区所属世界渲染成相对或绝对显示路径。</summary>
    public static string RenderUri(string uri, string workspaceUri)
    {
        if (!uri.StartsWith("file:", StringComparison.Ordinal)) return uri;
        if (!Uri.TryCreate(uri, UriKind.Absolute, out var parsed)
            || !string.Equals(parsed.Scheme, "file", StringComparison.OrdinalIgnoreCase))
        {
            return uri;
        }

        if (!TryParse(uri, out var targetRaw)
            || !TryParse(workspaceUri, out var workspaceRaw)
            || workspaceRaw is null
            || !workspaceRaw.IsFile)
        {
            return uri;
        }

        var workspaceWindows = workspaceRaw.LooksWindows;
        var targetWindows = workspaceWindows && targetRaw!.LooksWindows;
        var workspacePath = BuildPath(workspaceRaw!, workspaceWindows);
        var targetPath = BuildPath(targetRaw!, targetWindows);
        if (workspacePath is null || targetPath is null) return uri;
        if (workspaceWindows != targetWindows) return DisplayAbsolute(targetPath, targetWindows);

        var relative = workspaceWindows
            ? Win32Relative(workspacePath, targetPath)
            : PosixRelative(workspacePath, targetPath);
        if (relative is null) return DisplayAbsolute(targetPath, targetWindows);
        var rendered = relative.Length == 0 ? "." : relative;
        return workspaceWindows ? rendered.Replace('\\', '/') : rendered;
    }

    private static bool TryParse(string value, out RawFileUri? raw)
    {
        raw = default;
        if (!value.StartsWith("file:", StringComparison.Ordinal)) return false;

        var rest = value[5..];
        string authority;
        string path;
        if (rest.StartsWith("//", StringComparison.Ordinal))
        {
            rest = rest[2..];
            var slash = rest.IndexOf('/');
            if (slash < 0)
            {
                authority = rest;
                path = "/";
            }
            else
            {
                authority = rest[..slash];
                path = rest[slash..];
            }
        }
        else if (rest.StartsWith('/'))
        {
            authority = string.Empty;
            path = rest;
        }
        else
        {
            authority = string.Empty;
            path = "/" + rest;
        }

        var query = path.IndexOfAny(['?', '#']);
        if (query >= 0) path = path[..query];
        if (authority.Contains('[') || authority.Contains(']')) return false;

        var looksWindows = authority.Length > 0 || DrivePath().IsMatch(path);
        for (var i = 0; i < path.Length; i++)
        {
            if (path[i] != '%') continue;
            if (i + 2 >= path.Length
                || !Uri.IsHexDigit(path[i + 1])
                || !Uri.IsHexDigit(path[i + 2])) return false;
            var code = Convert.ToInt32(path[(i + 1)..(i + 3)], 16);
            if (code is 0x00 or 0x2F) return false;
            if (looksWindows && code == 0x5C) return false;
            i += 2;
        }

        var decoded = Uri.UnescapeDataString(path);
        if (decoded.Contains('\0')) return false;
        raw = new RawFileUri(true, authority.ToLowerInvariant(), looksWindows, path, decoded);
        return true;
    }

    private static string? BuildPath(RawFileUri raw, bool windows)
    {
        if (!windows)
        {
            return raw.Decoded.StartsWith('/') ? raw.Decoded : "/" + raw.Decoded;
        }

        if (raw.Authority.Length > 0)
        {
            var tail = raw.Decoded.StartsWith('/') ? raw.Decoded[1..] : raw.Decoded;
            return "\\\\" + raw.Authority + "\\" + tail.Replace('/', '\\');
        }

        var decoded = raw.Decoded.StartsWith('/') ? raw.Decoded[1..] : raw.Decoded;
        return decoded.Replace('/', '\\');
    }

    private static string? PosixRelative(string workspace, string target)
    {
        var from = workspace.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var to = target.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var common = 0;
        while (common < from.Length && common < to.Length
               && string.Equals(from[common], to[common], StringComparison.Ordinal))
        {
            common++;
        }
        if (common < from.Length) return null;
        return string.Join('/', to.Skip(common));
    }

    private static string? Win32Relative(string workspace, string target)
    {
        var fromParts = WindowsParts(workspace);
        var toParts = WindowsParts(target);
        if (!string.Equals(fromParts.Root, toParts.Root, StringComparison.OrdinalIgnoreCase)) return null;

        var common = 0;
        while (common < fromParts.Segments.Count && common < toParts.Segments.Count
               && string.Equals(fromParts.Segments[common], toParts.Segments[common], StringComparison.OrdinalIgnoreCase))
        {
            common++;
        }
        if (common < fromParts.Segments.Count) return null;
        return string.Join('\\', toParts.Segments.Skip(common));
    }

    private static (string Root, IReadOnlyList<string> Segments) WindowsParts(string path)
    {
        if (path.StartsWith("\\\\", StringComparison.Ordinal))
        {
            var parts = path[2..].Split('\\', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) return ("\\\\", []);
            return ("\\\\" + parts[0].ToLowerInvariant() + "\\" + parts[1].ToLowerInvariant(), parts.Skip(2).ToArray());
        }
        if (path.Length >= 2 && char.IsAsciiLetter(path[0]) && path[1] == ':')
        {
            return (path[..2].ToLowerInvariant(),
                path[2..].Split('\\', StringSplitOptions.RemoveEmptyEntries));
        }
        return (string.Empty, path.Split('\\', StringSplitOptions.RemoveEmptyEntries));
    }

    private static string DisplayAbsolute(string path, bool windows) =>
        windows ? path.Replace('\\', '/') : path;

    private sealed record RawFileUri(
        bool IsFile,
        string Authority,
        bool LooksWindows,
        string EscapedPath,
        string Decoded);
}
