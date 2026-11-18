namespace Dsh.Tools;

using System.Globalization;
using System.Text.RegularExpressions;

/// <summary>
/// 从渲染后的 shell 工具结果里恢复退出状态的解析器（上游 <c>dsh-shell/render.ts</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>这是渲染器写标记的反函数。</b> bash／pwsh 工具的 presenter 会在结果末尾追加
/// <c>[exit code: N]</c> 或 <c>[killed by signal: X]</c>；这里把它拆回去，
/// 因为**重放只保留渲染后的文本、不保留原始 <c>ShellRunResult</c>**——
/// 终端卡片必须从文本把退出码恢复出来。
/// </para>
/// <para>
/// <b>被消费的标记要从 body 里删掉。</b> 终端呈现把退出状态画成独立的一颗「药丸」，
/// 标记留在输出里会让退出信息出现两次。
/// </para>
/// <para>
/// <b>别的标记（超时、沙箱拒绝）留在 body 里</b>——它们承载的是**没有药丸显示**的事实，
/// 删掉就丢了信息。
/// </para>
/// </remarks>
public static class ShellRender
{
    /// <summary>
    /// 必须「前导换行 ＋ 串尾」才算标记。
    /// </summary>
    /// <remarks>
    /// <b>这是本片最容易做错的地方。</b> 不加这两个约束，普通输出只要**结尾像**标记
    /// 就会被读成失败：命令真的打印了 <c>[exit code: 5]</c> 这一行，
    /// 结果会被误判成退出码 5、而且那行文本从 body 里消失。
    /// 真实标记总是独占最后一行、且前面必有一个换行（渲染器追加时带 <c>\n</c>）。
    /// </remarks>
    private static readonly Regex SignalMarker =
        new(@"\n\[killed by signal: ([^\]\n]+)\]$", RegexOptions.None, TimeSpan.FromSeconds(1));

    private static readonly Regex ExitMarker =
        new(@"\n\[exit code: (\d+)\]$", RegexOptions.None, TimeSpan.FromSeconds(1));

    /// <summary>把渲染后的结果拆成无标记的 body 与恢复出的退出状态。</summary>
    /// <param name="text">渲染后的、给模型看的 shell 工具结果。</param>
    /// <returns>无标记的 body ＋ 恢复出的退出码或信号。</returns>
    /// <remarks>
    /// <b>signal 优先于 exit code。</b> 被信号杀死的进程也可能带着一个非零退出码，
    /// 但「被谁杀死」比「退出码几」信息量大得多——上游把 signal 判定放在前面。
    /// 两者都不匹配 ⇒ 干净的退出 0，且 **body 原样不动**（连末尾空行都不动）。
    /// </remarks>
    public static ParsedExitStatus ParseExitStatus(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        var signal = SignalMarker.Match(text);
        if (signal.Success)
        {
            return new ParsedExitStatus(text[..signal.Index], Signal: signal.Groups[1].Value, ExitCode: null);
        }

        var exit = ExitMarker.Match(text);
        if (exit.Success)
        {
            return new ParsedExitStatus(
                text[..exit.Index],
                Signal: null,
                ExitCode: int.Parse(exit.Groups[1].Value, CultureInfo.InvariantCulture));
        }

        return new ParsedExitStatus(text, Signal: null, ExitCode: 0);
    }
}

/// <summary>
/// 从渲染结果恢复出的退出状态，以及被拆出去的输出 body。
/// </summary>
/// <param name="Body">去掉标记后的输出正文。</param>
/// <param name="Signal">被哪个信号杀死；没有信号标记时为 <see langword="null"/>。</param>
/// <param name="ExitCode">
/// 退出码：有信号时为 <see langword="null"/>（signal 与 exitCode 二选一）；
/// 没有任何标记时为 <c>0</c>（干净退出）。
/// </param>
/// <remarks>
/// <para>
/// <b>为什么是「二选一」而不是两个都给。</b> 上游写成
/// <c>{ body } & ({ exitCode: number } | { signal: string })</c>——一个进程**要么**
/// 正常退出（哪怕非零）**要么**被信号杀死，两者同时成立会让呈现层不知道该画哪颗药丸。
/// </para>
/// <para>
/// C# 没有匿名联合，用「一个可空 + 一个可空、且互斥」表达，
/// 由 <see cref="HasSignal"/> 与语义断言共同保证。这不是把两个字段硬凑一起：
/// <see cref="ExitCode"/> 为 <see langword="null"/> 精确表示「有信号」。
/// </para>
/// </remarks>
public sealed record ParsedExitStatus(string Body, string? Signal, int? ExitCode)
{
    /// <summary>是否由信号终止（此时 <see cref="ExitCode"/> 必为 <see langword="null"/>）。</summary>
    public bool HasSignal => Signal is not null;
}
