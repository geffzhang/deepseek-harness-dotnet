namespace Dsh.Infra;

/// <summary>一次子进程调用的请求。</summary>
/// <param name="FileName">可执行文件路径或名字（由 <see cref="IProcessRunner"/> 实现解析 PATH）。</param>
/// <param name="Arguments">参数列表。<b>逐项传递，不拼字符串</b>。</param>
/// <param name="WorkingDirectory">工作目录；为空表示继承当前目录。</param>
/// <param name="Environment">追加/覆盖的环境变量；为空表示继承。<b>值为 <see langword="null"/> 表示把这个名字从继承来的环境里删掉</b>（与空串不是一回事）。</param>
/// <param name="StandardInput">写入 stdin 的内容；<see langword="null"/> 表示不写。</param>
/// <remarks>
/// <para>
/// <paramref name="Arguments"/> 是列表而不是字符串，这一点是刻意的：
/// 拼字符串就必须处理引号转义，而引号转义规则在 Windows 与 POSIX 上不同。
/// 逐项传递把这件事交给平台，本仓不重新发明一遍。
/// </para>
/// <para>
/// <b><paramref name="Environment"/> 的值可空，是为了"删除"这件事有处可放。</b>
/// 上游的 <c>clearedProxyEnv()</c> 要的是"让子进程看不见这个变量"，而"设成空串"与"没有它"
/// 在 curl / git 眼里并不一样。`ProcessStartInfo.Environment` 本身就用 <see langword="null"/>
/// 表达删除，所以这里放宽到可空就够，不需要另一张"要删哪些名字"的表（<c>C212</c>）。
/// </para>
/// </remarks>
public sealed record ProcessRequest(
    string FileName,
    IReadOnlyList<string> Arguments,
    string? WorkingDirectory = null,
    IReadOnlyDictionary<string, string?>? Environment = null,
    string? StandardInput = null)
{
    /// <summary>只有可执行文件、没有参数的便捷构造。</summary>
    /// <param name="fileName">可执行文件。</param>
    /// <returns>请求。</returns>
    public static ProcessRequest Of(string fileName) => new(fileName, []);
}

/// <summary>一次子进程调用的结果。</summary>
/// <param name="ExitCode">退出码。</param>
/// <param name="StandardOutput">stdout 全文。</param>
/// <param name="StandardError">stderr 全文。</param>
/// <remarks>
/// <b>非零退出码不是异常。</b> 上游把"进程跑了但失败"与"根本没能启动"分得很开：
/// 前者的 stdout/stderr 是可读的证据，调用方要靠它判断失败原因；
/// 抛异常会把这份证据丢掉，只剩一句"exit code 1"。
/// 只有启动本身失败（文件不存在、无权限）才抛异常。
/// </remarks>
public sealed record ProcessResult(int ExitCode, string StandardOutput, string StandardError);

/// <summary>子进程执行器。</summary>
/// <remarks>
/// B0 只需要"能跑一个命令并拿到输出"。B3 的工具执行层会需要流式输出与提前终止，
/// 届时在本接口上扩展而不是另起一套。
/// </remarks>
public interface IProcessRunner
{
    /// <summary>执行一次子进程调用。</summary>
    /// <param name="request">请求。</param>
    /// <param name="cancellationToken">取消令牌；取消应终止子进程。</param>
    /// <returns>结果（含非零退出码）。</returns>
    /// <exception cref="ProcessStartException">进程未能启动。</exception>
    Task<ProcessResult> RunAsync(ProcessRequest request, CancellationToken cancellationToken = default);
}

/// <summary>进程未能启动。</summary>
/// <remarks>
/// 与"启动了但退出码非零"是两件事：这里没有任何输出可读，只有原因。
/// 单独一个异常类型是为了让调用方不必靠消息文本区分这两种情况。
/// </remarks>
public sealed class ProcessStartException : Exception
{
    /// <summary>创建异常。</summary>
    /// <param name="fileName">尝试启动的可执行文件。</param>
    /// <param name="inner">底层原因。</param>
    public ProcessStartException(string fileName, Exception? inner = null)
        : base($"failed to start process '{fileName}'", inner) => FileName = fileName;

    /// <summary>尝试启动的可执行文件。</summary>
    public string FileName { get; }
}
