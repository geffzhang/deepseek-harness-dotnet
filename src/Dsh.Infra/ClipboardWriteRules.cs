namespace Dsh.Infra;

/// <summary>宿主剪贴板写入实际采用哪条路径。</summary>
public enum ClipboardHostPath
{
    None,
    Async,
    LegacyExec,
}

/// <summary>writeClipboard 在给定宿主能力下的纯副作用计划。</summary>
public sealed record ClipboardWritePlan(
    ClipboardHostPath Path,
    bool Accepted,
    bool AsyncAttempted,
    string? AsyncText,
    bool LegacyAttempted,
    string? Command,
    string? TextareaValue,
    bool TextareaCreated,
    bool TextareaRemoved,
    bool FailureSuppressed,
    string ReadOnlyAttribute,
    string TextareaPosition,
    string TextareaLeft);

/// <summary>
/// 宿主剪贴板写入的纯规则：async API 优先、被拒后不回退、legacy execCommand 路径的
/// 命令/textarea 副作用与移除门。只报告宿主是否接受写入，不含真实 DOM、定时器与成功反馈。
/// 与 §955 CardCopyFeedback 的成功反馈状态机分开。
/// </summary>
public static class ClipboardWriteRules
{
    /// <summary>legacy 路径唯一使用的命令串。</summary>
    public const string CopyCommand = "copy";

    /// <summary>临时 textarea 的只读属性。</summary>
    public const string ReadOnlyAttribute = "readonly";

    /// <summary>临时 textarea 的定位方式。</summary>
    public const string TextareaPosition = "fixed";

    /// <summary>临时 textarea 移出视口的左偏移。</summary>
    public const string TextareaLeft = "-9999px";

    /// <summary>可选链语义：clipboard 对象不存在或 writeText 缺席都算异步 API 不可用。</summary>
    public static bool AsyncWriteAvailable(bool hasClipboardObject, bool hasWriteText) =>
        hasClipboardObject && hasWriteText;

    /// <summary>异步 API 存在就永不走 legacy；只有它缺席时才考虑 execCommand。</summary>
    public static ClipboardHostPath ChoosePath(bool asyncWriteAvailable, bool legacyExecAvailable) =>
        asyncWriteAvailable ? ClipboardHostPath.Async
        : legacyExecAvailable ? ClipboardHostPath.LegacyExec
        : ClipboardHostPath.None;

    /// <summary>异步写入 resolved 才算宿主接受，reject 被吞成 false。</summary>
    public static bool AsyncAccepted(bool writeResolved) => writeResolved;

    /// <summary>legacy 路径下 exec 抛异常时不能采信其返回值。</summary>
    public static bool LegacyAccepted(bool execReturned, bool execThrew) => !execThrew && execReturned;

    /// <summary>异步 API 可用时尝试一次，无论成功失败都不再尝试 legacy。</summary>
    public static bool AsyncAttempted(bool asyncWriteAvailable) => asyncWriteAvailable;

    /// <summary>只有异步 API 缺席且 execCommand 存在才走 legacy。</summary>
    public static bool LegacyAttempted(bool asyncWriteAvailable, bool legacyExecAvailable) =>
        !asyncWriteAvailable && legacyExecAvailable;

    /// <summary>非 legacy 路径没有命令串；不把 copy 泄漏到 async/none 路径。</summary>
    public static string? LegacyCommand(bool legacyAttempted) => legacyAttempted ? CopyCommand : null;

    /// <summary>legacy textarea 的值必须是要复制的原文，包括空串。</summary>
    public static string? TextareaValue(bool legacyAttempted, string text) => legacyAttempted ? text : null;

    /// <summary>只有 legacy 路径才创建临时 textarea。</summary>
    public static bool TextareaCreated(bool legacyAttempted) => legacyAttempted;

    /// <summary>只要创建过就移除，exec 抛异常也不留下 DOM 节点。</summary>
    public static bool TextareaRemoved(bool legacyAttempted, bool legacyExecThrew) => legacyAttempted;

    /// <summary>异步 reject 与 legacy throw 都在 helper 内吞掉，不向调用方抛。</summary>
    public static bool FailureSuppressed(
        bool asyncAttempted,
        bool asyncWriteResolved,
        bool legacyAttempted,
        bool legacyExecThrew) =>
        (asyncAttempted && !asyncWriteResolved) || (legacyAttempted && legacyExecThrew);

    /// <summary>把宿主能力与两个路径的结果折成可判据计划。</summary>
    public static ClipboardWritePlan Plan(
        string text,
        bool hasClipboardObject,
        bool hasWriteText,
        bool legacyExecAvailable,
        bool asyncWriteResolved,
        bool legacyExecReturned,
        bool legacyExecThrew)
    {
        var asyncAvailable = AsyncWriteAvailable(hasClipboardObject, hasWriteText);
        var path = ChoosePath(asyncAvailable, legacyExecAvailable);
        var asyncAttempted = AsyncAttempted(asyncAvailable);
        var legacyAttempted = LegacyAttempted(asyncAvailable, legacyExecAvailable);
        var accepted = path == ClipboardHostPath.Async
            ? AsyncAccepted(asyncWriteResolved)
            : path == ClipboardHostPath.LegacyExec
                ? LegacyAccepted(legacyExecReturned, legacyExecThrew)
                : false;

        return new ClipboardWritePlan(
            path,
            accepted,
            asyncAttempted,
            asyncAttempted ? text : null,
            legacyAttempted,
            LegacyCommand(legacyAttempted),
            TextareaValue(legacyAttempted, text),
            TextareaCreated(legacyAttempted),
            TextareaRemoved(legacyAttempted, legacyExecThrew),
            FailureSuppressed(asyncAttempted, asyncWriteResolved, legacyAttempted, legacyExecThrew),
            ReadOnlyAttribute,
            TextareaPosition,
            TextareaLeft);
    }
}
