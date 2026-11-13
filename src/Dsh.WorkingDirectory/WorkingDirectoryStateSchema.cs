namespace Dsh.WorkingDirectory;

using System.Text.Json;
using System.Text.Json.Nodes;

using Dsh.Schema;
using Dsh.Session.Format;

/// <summary>
/// <c>workingDirectory</c> 的状态与客户端视图共用的校验器
/// （上游 <c>zod.string().min(1).refine(isAbsolute).nullable()</c>，<c>index.ts:81</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>两份 <c>wire</c> 用同一份 schema，不是省事。</b> 上游把
/// <c>stateSchema</c> 与 <c>wire.viewSchema</c> 都写成 <c>directorySchema</c>：
/// 状态会被持久化缓存读回来（<c>(sessionId, key, ver, seq, val)</c>），视图会发给客户端，
/// 两边必须是同一条判据。只校验其中一边，"磁盘上有一行相对路径"就会从另一边溜出去。
/// </para>
/// <para>
/// <b>绝对性判定用 <see cref="SessionFormatPaths.IsAbsolute"/>，不是 <c>Path.IsPathFullyQualified</c>。</b>
/// 后者在 Windows 上把 <c>/ws/x</c> 判成相对路径，而上游那条"保留绝对执行世界根"的判据
/// 用的正是这种路径（<c>C129</c>／§199）。这里也**只判绝对性、不归一化**：<c>..</c> 与
/// <c>.</c> 原样留着，规范化属于执行侧的主机。
/// </para>
/// <para>
/// <b>归一化后返回的是原来那个节点。</b> 上游 zod 对字符串返回同一个原始值；本仓的
/// <c>JsonNode</c> 是有父节点的对象，复制一份会让"不关心的事件返回同一引用"这条契约
/// 在 <c>view</c> 那一层多出一次引用变化 —— 那会凭空多发一条变更通知。
/// </para>
/// </remarks>
internal sealed class WorkingDirectoryStateSchema : IConfigSchema
{
    /// <summary>唯一的实例（schema 无状态）。</summary>
    public static WorkingDirectoryStateSchema Instance { get; } = new();

    private WorkingDirectoryStateSchema()
    {
    }

    /// <inheritdoc />
    public ConfigValidationResult Validate(object? value)
    {
        if (value is null)
        {
            return ConfigValidationResult.Ok(null);
        }

        if (value is not JsonNode node)
        {
            return Invalid("working-directory state must be an absolute path string or null");
        }

        if (node.GetValueKind() != JsonValueKind.String)
        {
            return Invalid("working-directory state must be an absolute path string or null");
        }

        var path = node.GetValue<string>();
        if (path.Length == 0)
        {
            return Invalid("working-directory state must not be an empty path");
        }

        if (!SessionFormatPaths.IsAbsolute(path))
        {
            return Invalid("working-directory state must be an absolute path");
        }

        return ConfigValidationResult.Ok(node);
    }

    private static ConfigValidationResult Invalid(string message) =>
        ConfigValidationResult.Invalid(new ConfigIssue(message));
}
