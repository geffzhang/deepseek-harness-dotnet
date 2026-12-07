namespace Dsh.WorkingDirectory;

/// <summary>browse 原语失败时给消费者映射的封闭业务码。</summary>
public enum DirectoryPickerErrorCode
{
    /// <summary>目标路径不是完全限定路径，或无法列出。</summary>
    DirectoryUnreadable,

    /// <summary>要创建的子目录已经存在。</summary>
    DirectoryExists,

    /// <summary>父目录不合格或创建失败。</summary>
    DirectoryCreateFailed,
}

/// <summary>browse 原语抛出的带业务码错误。</summary>
public sealed class DirectoryPickerError(
    DirectoryPickerErrorCode code,
    string path,
    string message) : Exception(message)
{
    /// <summary>稳定的错误名，便于跨线诊断。</summary>
    public const string ErrorName = "DirectoryPickerError";

    /// <summary>业务码。</summary>
    public DirectoryPickerErrorCode Code { get; } = code;

    /// <summary>失败涉及的绝对路径。</summary>
    public string Path { get; } = path ?? throw new ArgumentNullException(nameof(path));
}
