using System.Globalization;
using System.Text.RegularExpressions;

namespace Dsh.Tools;

/// <summary>
/// 一个普通交互式 shell 的活动状态机（上游 <c>shell-activity.ts</c> 的 <c>ShellActivity</c> 类）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 本片只落<strong>读与状态推进</strong>，不落落盘准备。</b> 上游 <c>ShellActivity</c> 管三件事：
/// ① <see cref="Invalidate"/> 在投递输入前作废既有证据；② <see cref="Inspect"/> 读 <c>state</c>
/// 文件、按正则解析、并与 <see cref="Invalidate"/> 记下的快照比对；③ <see cref="Dispose"/> 递归删
/// 私有目录。本片把 ①②③ 全落，但文件动作走 <see cref="IPosixFileSystem"/>——真实现是
/// <see cref="WslPosixFileSystem"/>，判据注入假实现。目录<strong>准备</strong>（<c>mkdtempSync</c> ＋
/// 写两份启动脚本）是 <see cref="ShellActivityPreparation"/> 的事。
/// </para>
/// <para>
/// <b>⚠️ 三态而不是两态。</b> <c>idle</c>／<c>busy</c> 是<strong>读到了正面证据</strong>；其余一律
/// <c>unknown</c>——包括：文件读不到（<c>read()</c> 给空串）、内容没变（revision 不涨）、
/// pid 对不上（那个 shell 已经不是这个 shell 了）、被 <see cref="Invalidate"/> 作废、
/// 以及正则不匹配（半条记录）。
/// </para>
/// <para>
/// <b>⚠️ revision 只在<strong>内容变化</strong>时涨。</b> 上游 <c>if (record !== this.observed)</c>
/// 比较的是<strong>字符串</strong>，不是文件时间戳。同一个 <c>123:1:idle</c> 连续被读两次，第二次
/// revision 不涨——调用方靠这个判断「有没有新证据」，而不是靠轮询次数。
/// </para>
/// </remarks>
public sealed class ShellActivityState
{
    /// <summary>状态记录的严格形状（上游 <c>/^(\d+):(\d+):(idle|busy)\n?$/u</c>）。</summary>
    /// <remarks>
    /// <b>⚠️ 整串锚定。</b> 少了 <c>^…$</c> 就接受「<c>123:1:id</c>」这种半条记录（上游判据正是喂
    /// <c>123:3:id</c> 验这一点），而半条记录被读成 <c>idle</c> 会让调用方在没有证据时以为 shell 空闲。
    /// </remarks>
    private static readonly Regex RecordPattern = new(
        @"^(\d+):(\d+):(idle|busy)\n?$",
        RegexOptions.CultureInvariant);

    private readonly string _directory;
    private readonly IPosixFileSystem _fileSystem;

    private int _revision;
    private string _observed = string.Empty;
    private string? _invalidated;
    private TerminalActivityState _state = TerminalActivityState.Unknown;

    /// <summary>造一个状态机。</summary>
    /// <param name="directory">私有目录（<c>state</c> 与 <c>guards</c> 所在）。</param>
    /// <param name="fileSystem">文件动作的实现。</param>
    public ShellActivityState(string directory, IPosixFileSystem fileSystem)
    {
        ArgumentNullException.ThrowIfNull(directory);
        ArgumentNullException.ThrowIfNull(fileSystem);

        _directory = directory;
        _fileSystem = fileSystem;
    }

    /// <summary>私有目录（上游那个 <c>directory</c>）。</summary>
    public string Directory => _directory;

    /// <summary>当前 revision（上游 <c>revision</c>）。</summary>
    public int Revision => _revision;

    /// <summary>
    /// 在投递输入或前台信号之前作废既有证据（上游 <c>invalidate()</c>）。
    /// </summary>
    /// <remarks>
    /// <b>作废 = 记住「这一刻的内容」，并把状态压回 <c>unknown</c>。</b> 之后 <see cref="Inspect"/>
    /// 若读到<strong>逐字相同</strong>的内容，就说明那是输入之前的老证据、不能当数——这也是为什么
    /// 存的是内容而不是 revision 号：revision 会继续涨，内容不会。
    /// </remarks>
    public void Invalidate()
    {
        _invalidated = Read();
        _revision++;
        _state = TerminalActivityState.Unknown;
    }

    /// <summary>
    /// 读最新一次顶层 shell 转折，并与输入之后的证据做围栏（上游 <c>inspect(pid)</c>）。
    /// </summary>
    /// <param name="pid">原始 shell 进程号；调用方另行负责进程归属校验。</param>
    /// <returns>当前状态与 revision。</returns>
    public SubprocessTerminalActivity Inspect(int pid)
    {
        var record = Read();
        if (!string.Equals(record, _observed, StringComparison.Ordinal))
        {
            _observed = record;
            _revision++;
        }

        var match = RecordPattern.Match(record);
        _state = string.Equals(record, _invalidated, StringComparison.Ordinal)
            || !match.Success
            || !string.Equals(match.Groups[1].Value, pid.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
            ? TerminalActivityState.Unknown
            : TerminalActivityStates.Parse(match.Groups[3].Value);

        return new SubprocessTerminalActivity(_state, _revision);
    }

    /// <summary>进程静止后删掉私有启动与状态文件（上游 <c>dispose()</c>）。</summary>
    public void Dispose() => _fileSystem.RemoveTree(_directory);

    /// <summary>读 <c>state</c> 文件；读不到给空串（上游 <c>read()</c> 的 catch）。</summary>
    private string Read() => _fileSystem.ReadText(JoinPosix(_directory, "state"));

    /// <summary>把两段拼成 POSIX 路径（与 <see cref="ShellActivityIntegration.JoinPosix"/> 同形）。</summary>
    private static string JoinPosix(string directory, string name) =>
        directory.EndsWith('/') ? directory + name : directory + "/" + name;
}
