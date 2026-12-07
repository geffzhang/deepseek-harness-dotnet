namespace Dsh.Tools;


/// <summary>workflow 致命错误的分类与监听器错误渲染纯规则。</summary>
public static class WorkflowErrorRules
{
    /// <summary>上游 `WorkflowErrorCode` 的闭合集合。</summary>
    public static IReadOnlyList<string> Codes { get; } =
    [
        "SCRIPT_PARSE", "META_INVALID", "INVALID_ARGUMENT", "UNSUPPORTED_OPTION",
        "UNSUPPORTED_SCHEMA", "AGENT_CAP", "ITEM_CAP", "AGENT_START", "AGENT_RESULT",
        "RESULT_UNSERIALIZABLE", "CANCELLED",
    ];

    /// <summary>只有本进程真正构造、且 Fatal 置位的 WorkflowError 才是致命错误。</summary>
    public static bool IsFatal(object? error) => error is WorkflowError { Fatal: true };

    /// <summary>渲染监听器抛出的任意值；连字符串化本身失败也要 containment。</summary>
    public static string RenderListenerError(object? error)
    {
        try
        {
            return error?.ToString() ?? "null";
        }
        catch
        {
            return "[unrenderable thrown value]";
        }
    }
}
