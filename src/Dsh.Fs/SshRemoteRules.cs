namespace Dsh.Fs;

using System.Text.Json;
using System.Text.Json.Nodes;

/// <summary>远端文件系统的错误映射与 wire target 观察门（上游 <c>ssh/fs-ssh</c> 的纯逻辑面）。</summary>
public static class SshRemoteRules
{
    /// <summary>保留上游明确声明的三个远端码；其余一律收敛成 IO 失败。</summary>
    public static FsError MapRemoteFailure(string message, string? remoteCode, Exception? cause = null)
    {
        var code = remoteCode is FsErrorCodes.StaleVersion
            or FsErrorCodes.SandboxDenied
            or FsErrorCodes.NotObserved
            ? remoteCode
            : FsErrorCodes.IoError;
        return new FsError(message, code, cause);
    }

    /// <summary>取消原因 primitive string 原样落进消息；其余原因只保留稳定的 "cancelled"。</summary>
    public static FsError Aborted(object? reason, Exception? cause = null) =>
        new(reason is string text ? text : "cancelled", FsErrorCodes.Aborted, cause);

    /// <summary>校验并读取远端 resolver 返回的 target 观察；畸形字节按 IO 失败拒绝。</summary>
    public static FsTarget ParseWireTarget(JsonNode? raw)
    {
        if (raw is not JsonObject value
            || value["targetKey"] is not JsonValue key
            || key.GetValueKind() != JsonValueKind.String
            || key.GetValue<string>() is not { Length: > 0 } targetKey
            || !targetKey.StartsWith('/')
            || value["displayPath"] is not JsonValue display
            || display.GetValueKind() != JsonValueKind.String
            || display.GetValue<string>() is not { } displayPath)
        {
            throw new FsError("malformed target observation", FsErrorCodes.IoError);
        }
        return new FsTarget(FsTargetKey.Of(targetKey), displayPath);
    }
}
