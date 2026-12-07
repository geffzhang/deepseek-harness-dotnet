namespace Dsh.Infra;

using System.Text.Json.Nodes;

/// <summary>远端 shell 事实。</summary>
public sealed record RemoteShellFacts(string Platform, string? DefaultShell);

/// <summary>SSH 子进程协议中可独立验证的纯规则。</summary>
public static class SshSubprocessRules
{
    /// <summary>可执行文件查询未命中的远端错误码。</summary>
    public const string ExecutableNotFoundCode = "SUBPROCESS_EXECUTABLE_NOT_FOUND";

    /// <summary>把 undefined 环境变量值编码成协议里的 null；未给环境则整个字段省略。</summary>
    public static IReadOnlyDictionary<string, string?>? EncodeEnvironment(
        IReadOnlyDictionary<string, string?>? environment) =>
        environment?.ToDictionary(
            pair => pair.Key,
            pair => pair.Value,
            StringComparer.Ordinal);

    /// <summary>远端 shell 事实必须是严格对象：posix/windows 加可选默认 shell。</summary>
    public static RemoteShellFacts ParseShellFacts(JsonObject value)
    {
        ArgumentNullException.ThrowIfNull(value);
        const string invalid = "invalid remote terminal environment";
        if (value.Count != 1 && value.Count != 2) throw new ArgumentException(invalid);
        if (value.Any(pair => pair.Key is not ("platform" or "defaultShell"))) throw new ArgumentException(invalid);
        if (value["platform"] is not JsonValue platformValue
            || !platformValue.TryGetValue<string>(out var platform)
            || platform is not ("posix" or "windows"))
        {
            throw new ArgumentException(invalid);
        }

        string? defaultShell = null;
        if (value.ContainsKey("defaultShell"))
        {
            if (value["defaultShell"] is not JsonValue shellValue
                || !shellValue.TryGetValue<string>(out defaultShell!))
            {
                throw new ArgumentException(invalid);
            }
        }
        return new RemoteShellFacts(platform, defaultShell);
    }

    /// <summary>只有查询未命中的远端错误码转换成可执行文件未找到。</summary>
    public static bool IsExecutableNotFound(string? code) => code == ExecutableNotFoundCode;

    /// <summary>校验收集输出的瞬时快照坐标；返回该快照之后的总字节数。</summary>
    public static int ValidateSnapshot(
        int tailBytes,
        int totalBytes,
        int maxBytes,
        int? previousTotalBytes)
    {
        if (tailBytes < 0 || tailBytes > maxBytes || totalBytes < tailBytes)
        {
            throw new ArgumentException("SSH helper returned invalid collected output coordinates");
        }
        if (previousTotalBytes is int previous && totalBytes < previous)
        {
            throw new ArgumentException("SSH helper rewound collected output");
        }
        return totalBytes;
    }
}
