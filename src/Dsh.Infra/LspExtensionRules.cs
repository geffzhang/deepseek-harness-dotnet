namespace Dsh.Infra;

/// <summary>LSP provider 注册与扩展名路由的纯规则。</summary>
public static class LspExtensionRules
{
    /// <summary>品牌化 provider id；只标记类型，不验证（注册处才验）。</summary>
    public static string ProviderId(string id) => id;

    /// <summary>取最后一个扩展名，转小写并补前导点；dotfile 与无扩展名返回空串。</summary>
    public static string FinalExtension(string filePath)
    {
        ArgumentNullException.ThrowIfNull(filePath);
        var lastSlash = Math.Max(filePath.LastIndexOf('/'), filePath.LastIndexOf('\\'));
        var baseName = lastSlash >= 0 ? filePath[(lastSlash + 1)..] : filePath;
        var dot = baseName.LastIndexOf('.');
        return dot <= 0 ? string.Empty : baseName[dot..].ToLowerInvariant();
    }

    /// <summary>小写化并确保只有一个前导点；合法性由 IsValidExtension 判。</summary>
    public static string NormalizeExtension(string extension)
    {
        ArgumentNullException.ThrowIfNull(extension);
        var lower = extension.ToLowerInvariant();
        return lower.StartsWith('.') ? lower : "." + lower;
    }

    /// <summary>合法扩展名：一个点，后面至少一个非点、非分隔符字符。</summary>
    public static bool IsValidExtension(string extension)
    {
        if (extension.Length < 2 || extension[0] != '.') return false;
        for (var i = 1; i < extension.Length; i++)
        {
            if (extension[i] is '.' or '/' or '\\') return false;
        }
        return true;
    }

    /// <summary>所有校验先于产出：规范化、冲突检查通过后才返回路由表。</summary>
    public static IReadOnlyList<LspRouteInput> ValidateRegistration(
        string providerId,
        IEnumerable<KeyValuePair<string, string>> extensionToLanguage,
        IReadOnlyCollection<string> existingExtensions)
    {
        ArgumentNullException.ThrowIfNull(extensionToLanguage);
        ArgumentNullException.ThrowIfNull(existingExtensions);
        if (string.IsNullOrWhiteSpace(providerId))
            throw new LspRuleException("LSP_INVALID_PROVIDER", "an LSP provider id must be a non-empty string");

        var pending = new List<LspRouteInput>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in extensionToLanguage)
        {
            var extension = NormalizeExtension(entry.Key);
            if (!IsValidExtension(extension))
            {
                throw new LspRuleException(
                    "LSP_INVALID_PROVIDER",
                    $"LSP provider \"{providerId}\" maps an invalid extension \"{entry.Key}\"");
            }
            if (string.IsNullOrWhiteSpace(entry.Value))
            {
                throw new LspRuleException(
                    "LSP_INVALID_PROVIDER",
                    $"LSP provider \"{providerId}\" maps extension \"{extension}\" to an empty language id");
            }
            if (!seen.Add(extension))
            {
                throw new LspRuleException(
                    "LSP_INVALID_PROVIDER",
                    $"LSP provider \"{providerId}\" maps extension \"{extension}\" more than once");
            }
            pending.Add(new LspRouteInput(extension, entry.Value));
        }

        if (pending.Count == 0)
            throw new LspRuleException(
                "LSP_INVALID_PROVIDER",
                $"LSP provider \"{providerId}\" registers no file extensions");

        foreach (var route in pending)
        {
            if (existingExtensions.Contains(route.Extension, StringComparer.Ordinal))
            {
                throw new LspRuleException(
                    "LSP_CONFLICT",
                    $"extension \"{route.Extension}\" is already handled by another LSP provider");
            }
        }
        return pending;
    }
}

/// <summary>结构化 LSP 规则错误。</summary>
public sealed class LspRuleException(string code, string message) : Exception(message)
{
    /// <summary>给调用方路由的错误码。</summary>
    public string Code { get; } = code;
}

/// <summary>一条规范化后的扩展名路由。</summary>
public sealed record LspRouteInput(string Extension, string LanguageId);
