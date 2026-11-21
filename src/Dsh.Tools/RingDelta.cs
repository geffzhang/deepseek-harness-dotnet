namespace Dsh.Tools;

/// <summary>一个输出块的通道标签（上游 <c>JobChannel</c>）。</summary>
public enum JobChannel
{
    /// <summary>标准输出。</summary>
    Stdout,

    /// <summary>标准错误。</summary>
    Stderr,
}

/// <summary>
/// 消费游标之后的一个环块（上游 <c>JobChunk</c>）。
/// </summary>
/// <param name="At">块首字节的绝对偏移；偏移一经分配不再移动。</param>
/// <param name="Text">按追加原样保留的块文本（可能被保留策略从尾部裁过）。</param>
/// <param name="Channel">流标签；生产者未提供时为 <see langword="null"/>。</param>
/// <param name="GapBefore">本块之前的字节已丢失（在生产者处或因保留策略）。</param>
public sealed record JobChunk(long At, string Text, JobChannel? Channel = null, bool GapBefore = false);

/// <summary>
/// 把一次消费式 registry 读的环块渲染成 shell 工具渲染进程读的样子（上游
/// <c>tool-bash/src/background.ts</c> 的 <c>ringDelta</c>）。
/// </summary>
/// <remarks>
/// <b>⚠️ stdout 按顺序拼、所有 stderr 收进末尾一个 <c>[stderr]</c> 段。</b> 这样"前台调用
/// 停止等待时交出的输出"与之后 <c>job_output</c> 读到的形状**逐字一致**——否则模型会看到
/// 同一批输出有两种排版。
/// <para>
/// <b>⚠️ 分隔换行只在 stdout 非空且不以换行结尾时补。</b> 只有 stderr 时不留前导空行
/// （判据钉 <c>[stderr]\nonly\n</c>）。通道缺省（<see langword="null"/>）按 stdout 处理。
/// </para>
/// </remarks>
public static class RingDelta
{
    /// <summary>渲染读到的增量文本，可能为空串。</summary>
    /// <param name="chunks">自模型游标起的块，按偏移顺序。</param>
    public static string Render(IReadOnlyList<JobChunk> chunks)
    {
        var stdoutBuilder = new System.Text.StringBuilder();
        var stderrBuilder = new System.Text.StringBuilder();
        foreach (var chunk in chunks)
        {
            if (chunk.Channel == JobChannel.Stderr)
            {
                stderrBuilder.Append(chunk.Text);
            }
            else
            {
                stdoutBuilder.Append(chunk.Text);
            }
        }

        var stdout = stdoutBuilder.ToString();
        var stderr = stderrBuilder.ToString();
        var separator = stdout.Length > 0 && !stdout.EndsWith('\n') ? "\n" : string.Empty;
        return stderr.Length > 0 ? stdout + separator + "[stderr]\n" + stderr : stdout;
    }
}
