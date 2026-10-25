namespace Dsh.Infra.Fakes;

/// <summary>
/// 按剧本回放的进程执行器。
/// </summary>
/// <remarks>
/// <para>
/// 与回放式 LLM 客户端同一个思路：<b>把"外部世界的回答"变成数据</b>。
/// 一个测试要验的是"拿到这样的输出，我们怎么处理"，而不是"这台机器上 git 装没装"。
/// </para>
/// <para>
/// 未编排的可执行文件会抛 <see cref="ProcessStartException"/>，而不是返回一个空结果。
/// 这是刻意的：静默返回 <c>exit 0 / 空输出</c> 会让"忘了编排"看起来像"命令成功且没输出"，
/// 那种测试永远是绿的。
/// </para>
/// </remarks>
public sealed class ScriptedProcessRunner : IProcessRunner
{
    private readonly Dictionary<string, Queue<ProcessResult>> _scripts = new(StringComparer.Ordinal);

    /// <summary>收到过的请求，按顺序。</summary>
    public List<ProcessRequest> Requests { get; } = [];

    /// <summary>编排一次成功返回。</summary>
    /// <param name="fileName">可执行文件。</param>
    /// <param name="result">结果。</param>
    /// <returns>自身，便于链式编排。</returns>
    public ScriptedProcessRunner When(string fileName, ProcessResult result)
    {
        if (!_scripts.TryGetValue(fileName, out var queue))
        {
            _scripts[fileName] = queue = new Queue<ProcessResult>();
        }

        queue.Enqueue(result);
        return this;
    }

    /// <summary>编排一次成功返回（stdout + 可指定退出码）。</summary>
    /// <param name="fileName">可执行文件。</param>
    /// <param name="standardOutput">stdout。</param>
    /// <param name="exitCode">退出码。</param>
    /// <param name="standardError">stderr。</param>
    /// <returns>自身，便于链式编排。</returns>
    public ScriptedProcessRunner When(
        string fileName,
        string standardOutput,
        int exitCode = 0,
        string standardError = "") =>
        When(fileName, new ProcessResult(exitCode, standardOutput, standardError));

    /// <summary>编排"这个可执行文件根本起不来"。</summary>
    /// <param name="fileName">可执行文件。</param>
    /// <returns>自身，便于链式编排。</returns>
    /// <remarks>
    /// 没有单独的"不可启动"状态：未编排本身就是不可启动。多一种说法只会让人以为两者有区别。
    /// 这个方法只是把意图写在测试里，行为与"不编排"一致。
    /// </remarks>
    public ScriptedProcessRunner WhenUnstartable(string fileName)
    {
        _scripts.Remove(fileName);
        return this;
    }

    /// <inheritdoc />
    public Task<ProcessResult> RunAsync(
        ProcessRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        Requests.Add(request);

        if (_scripts.TryGetValue(request.FileName, out var queue) && queue.Count > 0)
        {
            return Task.FromResult(queue.Dequeue());
        }

        throw new ProcessStartException(request.FileName);
    }
}
