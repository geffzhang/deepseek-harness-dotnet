namespace Dsh.Commands;

using Dsh.Session;

/// <summary>
/// 命令的一次执行（上游 <c>CommandExecution</c>）。
/// </summary>
/// <param name="CommandId">这次执行的配对 id（`command/run` 与 `command/done` 共用）。</param>
/// <param name="Result">处理器的结论。</param>
/// <remarks>
/// <b>⚠️ 它把 id 与结果绑在一起返回。</b> 调用方（UI）需要一个东西把"我发起的这一次"
/// 与日志里的两条记录对上——只给结果的话，它没法区分"这是刚那次的结果"还是"另一次的"。
/// </remarks>
public sealed record CommandExecution(CommandId CommandId, CommandResult Result);

/// <summary>
/// 一条命令的结论（上游 <c>CommandResult</c>）。
/// </summary>
/// <param name="IsSuccess">成功还是错误。</param>
/// <param name="Text">给人看的文本。</param>
/// <param name="SourceEventSeq">成功时可能指向一条更早的源事件（例如压缩产出的 checkpoint）。</param>
/// <remarks>
/// <b>⚠️ <see cref="SourceEventSeq"/> 只在成功时有意义。</b> 一次失败的执行没有"产出了哪条事件"
/// ——给一个错误的源事件序号会让 UI 跳到一个毫不相关的位置。
/// </remarks>
public readonly record struct CommandResult(bool IsSuccess, string Text, long? SourceEventSeq = null);

/// <summary>
/// 一条命令的定义（上游 <c>CommandDefinition</c>）。
/// </summary>
/// <param name="Name">小写命令名，**不含**前导斜杠。</param>
/// <param name="Description">发现 UI 里的一句话说明。</param>
/// <param name="Handler">执行体。</param>
/// <param name="RecordInput">是否在 <c>command/run</c> 里记下原始输入。</param>
/// <param name="AcceptsAttachments">是否接受附件；本仓**恒为** <see langword="false"/>。</param>
/// <remarks>
/// <para>
/// <b>⚠️ <see cref="RecordInput"/> 默认 <see langword="true"/>，但有自己的取值理由。</b>
/// 上游注释：*"A command whose domain event owns the payload sets this false to avoid duplicating
/// that payload in the session log."* —— <c>/compact</c> 就是这种情况：它的参数只有"有没有"这一件事，
/// 而结论已经写在 <c>compaction/start</c> 里了。
/// </para>
/// <para>
/// <b>⚠️ <see cref="AcceptsAttachments"/> 在本仓恒为 <see langword="false"/>，这不是偷懒。</b>
/// 上游的附件准入要一个 <c>attachments</c> 存储（内容寻址的图片库 ＋ 文件回执解析器），
/// 本仓没有那一层。**把开关留着却永远只能用 false**，比"假装支持然后在运行期抛"
/// 要诚实——至少读代码的人一眼就知道这条路没通。
/// </para>
/// </remarks>
public sealed record CommandDefinition(
    string Name,
    string Description,
    Func<CommandInvocation, Task<CommandResult>> Handler,
    bool RecordInput = true,
    bool AcceptsAttachments = false);

/// <summary>
/// 一次命令调用的输入（上游 <c>CommandInvocation</c>）。
/// </summary>
/// <param name="CommandId">这次执行的配对 id。</param>
/// <param name="Session">发起这条命令的会话。</param>
/// <param name="RawInput">命令名之后的**原文**（含分隔空白）。</param>
/// <param name="Cancellation">UI 请求持有的取消信号。</param>
/// <remarks>
/// <b>⚠️ <see cref="RawInput"/> 保留分隔空白</b>——与 <see cref="ParsedCommand.RawInput"/> 同一个值，
/// 由调用方决定要不要 <c>Trim()</c>。<c>/compact</c> 的零参判定正是靠这一点（§583）。
/// </remarks>
public sealed record CommandInvocation(
    CommandId CommandId,
    Session Session,
    string RawInput,
    CancellationToken Cancellation);
