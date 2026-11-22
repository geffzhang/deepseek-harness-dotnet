namespace Dsh.Tools;

/// <summary>
/// 一条终端输入命令（上游 <c>TerminalInput</c> 的判别联合投影）。
/// </summary>
/// <remarks>
/// <b>⚠️ 序号在每个附着内从 1 连续递增，ack 从不授权重放。</b> 这条约束是防"网络重发导致
/// 同一条命令被执行两次"的唯一屏障——所以序号断档必须**抛**，不能容忍。
/// </remarks>
public sealed record TerminalInput
{
    private TerminalInput()
    {
    }

    /// <summary>命令类型：<c>write</c> 或 <c>resize</c>。</summary>
    public required TerminalInputKind Kind { get; init; }

    /// <summary>本附着内的命令序号（从 1 开始连续）。</summary>
    public required long Sequence { get; init; }

    /// <summary>写入的文本（仅 <see cref="TerminalInputKind.Write"/>）。</summary>
    public string? Data { get; init; }

    /// <summary>列数（仅 <see cref="TerminalInputKind.Resize"/>）。</summary>
    public int Cols { get; init; }

    /// <summary>行数（仅 <see cref="TerminalInputKind.Resize"/>）。</summary>
    public int Rows { get; init; }

    /// <summary>构造一条 write。</summary>
    /// <param name="sequence">序号。</param>
    /// <param name="data">文本。</param>
    public static TerminalInput Write(long sequence, string data) =>
        new() { Kind = TerminalInputKind.Write, Sequence = sequence, Data = data };

    /// <summary>构造一条 resize。</summary>
    /// <param name="sequence">序号。</param>
    /// <param name="cols">列数。</param>
    /// <param name="rows">行数。</param>
    public static TerminalInput Resize(long sequence, int cols, int rows) =>
        new() { Kind = TerminalInputKind.Resize, Sequence = sequence, Cols = cols, Rows = rows };
}

/// <summary>输入命令的种类。</summary>
public enum TerminalInputKind
{
    /// <summary>把文本写进终端。</summary>
    Write,

    /// <summary>改变终端尺寸。</summary>
    Resize,
}

/// <summary>输入被拒绝的原因（上游 <c>ack.refusal</c>）。</summary>
public static class TerminalRefusals
{
    /// <summary>另一个附着持有输入控制。</summary>
    public const string ReadOnly = "read-only";

    /// <summary>进程已不在运行。</summary>
    public const string NotRunning = "not-running";
}

/// <summary>输入被拒绝时携带原因的异常（上游 <c>RemoteError('terminal/control-unavailable')</c>）。</summary>
public sealed class TerminalControlUnavailableException : Exception
{
    /// <summary>创建异常。</summary>
    /// <param name="message">诊断文本。</param>
    /// <param name="reason">拒绝原因（<see cref="TerminalRefusals"/> 里的常量）。</param>
    public TerminalControlUnavailableException(string message, string reason) : base(message) => Reason = reason;

    /// <summary>拒绝原因。</summary>
    public string Reason { get; }
}
