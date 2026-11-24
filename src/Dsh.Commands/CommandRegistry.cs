namespace Dsh.Commands;

using System.Collections.Frozen;
using Dsh.Cordis;
using Dsh.Scope;
using Dsh.Session;

/// <summary>
/// 命令注册与分发（上游 <c>CommandRuntime</c> 去掉 RPC 投影与附件准入之后的部分）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 这是 §607 之后 `/compact` 一直缺的那个宿主。</b> 那时 <c>CompactCommand.ExecuteAsync</c>
/// 写好了、有判据、能跑——但**没有任何地方调用它**，因为没有人负责"根据一行文本找到处理器"。
/// </para>
/// <para>
/// <b>⚠️ 与上游的四处差异，每一处都是本仓的边界而不是取舍：</b>
/// </para>
/// <list type="number">
/// <item><b>不是 <c>TypertRemoteService</c>。</b> 本仓没有那个基类，所以不提供 RPC 投影
/// ——"命令注册表能被 UI 远程列举"这件事在这里缺失。**本地调用不受影响。**</item>
/// <item><b>没有附件准入</b>（上游 82 行）。它要一个内容寻址的 attachments 存储与文件回执解析器。
/// 本仓没有那一层，所以**显式拒绝**而不是静默忽略。</item>
/// <item><b>作用域键是 <see cref="object"/>，不是 <c>Agent</c>。</b> 上游用它区分"全局命令"与
/// "某个 agent 私有的命令"；本仓没有 agent 容器，于是让调用方传任意键（通常就是会话）。</item>
/// <item><b>没有 <c>commands/change</c> 广播。</b> 上游在注册变动时通知 UI 刷新。
/// 本仓没有事件总线订阅者，所以只在 <see cref="Register"/> 时不做通知——
/// 调用方要刷新就自己调 <see cref="List"/>。</item>
/// </list>
/// </remarks>
public sealed class CommandRegistry
{
    private readonly ScopeLayers<CommandLayer> _layers;

    /// <summary>逐实例递增，与实例令牌一起铸出不会重复的 id。</summary>
    private long _commandSeq;

    /// <summary>
    /// 实例令牌，让 id 在**恢复的同一份日志**上也不重号。
    /// </summary>
    /// <remarks>
    /// <b>⚠️ 没有它，重启之后铸出的第一个 id 会与上一进程的第一个相同。</b>
    /// 而日志是追加的——两条不同的执行共用同一个 id，UI 的配对就全乱了。
    /// 上游用 <c>randomUUID().slice(0, 8)</c>；这里用同样短的一段。
    /// </remarks>
    private readonly string _instanceToken = Guid.NewGuid().ToString("N")[..8];

    /// <summary>造一个空的注册表。</summary>
    public CommandRegistry()
    {
        _layers = new ScopeLayers<CommandLayer>(
            _ => new CommandLayer(),
            () => { });
    }

    /// <summary>
    /// 注册一条命令。
    /// </summary>
    /// <param name="context">决定"落在哪一层"与"清理挂在谁身上"的上下文。</param>
    /// <param name="definition">命令定义。</param>
    /// <returns>撤销这次注册的句柄。</returns>
    /// <exception cref="ArgumentNullException">参数为 <see langword="null"/>。</exception>
    /// <exception cref="InvalidOperationException">同名命令在**同一层**已经注册。</exception>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 重复只按层判，不按全局判。</b> 一个作用域可以遮蔽一个全局命令——
    /// 那是"这个 agent 用另一个实现"的表达方式，不是冲突。冲突只在**同一层里同名**时发生。
    /// </para>
    /// <para>
    /// <b>⚠️ <paramref name="context"/> 同时决定两件事：落在哪层、清理挂在谁身上。</b>
    /// 上游注释：*"用哪个 Context 注册，就决定了（一）它落在哪一层的表里，
    /// （二）它的清理挂在哪个 fiber 上。两者必须同源"*——否则会出现"作用域销毁了但注册还在"
    /// 或者"注册销毁了但表里还留着"，而**这两种症状都不报错**。
    /// </para>
    /// </remarks>
    public IEffectHandle Register(Context context, CommandDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(definition);
        Validate(definition);

        return _layers.Effect(
            context,
            layer => layer.Commands.Insert(definition.Name, definition),
            $"commands.register({definition.Name})");
    }

    /// <summary>
    /// 列出某个作用域可见的全部命令（按名字排序）。
    /// </summary>
    /// <param name="scope">作用域键；<see langword="null"/> 表示只看全局层。</param>
    /// <returns>名称升序的定义列表。</returns>
    /// <remarks>
    /// <b>⚠️ 排序是刻意的。</b> 上游：*"name-sorted descriptors after scoped shadowing"*——
    /// 发现 UI 里命令的顺序必须稳定，否则每次刷新都换个排列。
    /// </remarks>
    public IReadOnlyList<CommandDefinition> List(object? scope = null)
    {
        var view = View(scope);
        var names = new List<string>(view.Keys);
        names.Sort(StringComparer.Ordinal);

        var listed = new List<CommandDefinition>(names.Count);
        foreach (var name in names) listed.Add(view[name]);
        return listed;
    }

    /// <summary>
    /// 解析某个作用域下的一个命令。
    /// </summary>
    /// <param name="scope">作用域键。</param>
    /// <param name="name">命令名（不含斜杠）。</param>
    /// <returns>可见的定义；找不到时为 <see langword="null"/>。</returns>
    /// <remarks>
    /// <b>⚠️ 遮蔽是"最近的作用域说了算"。</b> 一个作用域层里的同名命令会盖住全局层的那一条——
    /// 合并顺序由 <see cref="ScopeLayers{TLayer}.Merge"/> 保证（先全局、后祖先、最后精确层）。
    /// </remarks>
    public CommandDefinition? Find(object? scope, string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return View(scope).TryGetValue(name, out var found) ? found : null;
    }

    /// <summary>
    /// 解析并执行一条命令（**不**把它送给模型）。
    /// </summary>
    /// <param name="scope">作用域键（通常就是会话）。</param>
    /// <param name="session">写入生命周期事件的会话。</param>
    /// <param name="line">完整的斜杠命令行。</param>
    /// <param name="cancellation">UI 请求持有的取消信号。</param>
    /// <returns>这次执行；语法或名字解析不到时为 <see langword="null"/>。</returns>
    /// <exception cref="ArgumentNullException">参数为 <see langword="null"/>。</exception>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 解析不到就返回 <see langword="null"/>，什么都不记。</b> 上游：*"Admission misses
    /// (syntax or unknown name) log nothing — they never entered a handler."*
    /// 一个拼错的命令不该在会话日志里留下痕迹。
    /// </para>
    /// <para>
    /// <b>⚠️ 进处理器之前先写 <c>command/run</c>，结算之后写 <c>command/done</c>。</b>
    /// 顺序不能反：先跑处理器再记 run，一次崩溃会留下"处理器的副作用发生了而日志里没有记录"。
    /// </para>
    /// <para>
    /// <b>⚠️ 处理器抛错时：写一条 <c>kind: error</c> 的 done，然后**把异常原样抛出**。</b>
    /// 上游注释：*"A <c>command/done</c> append failure on the handler-failure path is contained
    /// so the handler's own error stays the reported failure."*——收尾失败不该盖掉原错误。
    /// </para>
    /// <para>
    /// <b>⚠️ 附件在这里被显式拒绝。</b> 见类型上的说明：本仓没有附件存储，
    /// 所以"命令收到附件"只有一种结局——一条说明它不支持的错误。
    /// </para>
    /// </remarks>
    public async Task<CommandExecution?> ExecuteAsync(
        object? scope,
        Session session,
        string line,
        CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(line);

        var parsed = CommandLine.Parse(line);
        if (parsed is null) return null;

        var definition = Find(scope, parsed.Name);
        if (definition is null) return null;

        cancellation.ThrowIfCancellationRequested();
        var commandId = MintCommandId();

        // ⚠️ 先落 run，再跑处理器。
        session.Append(new CommandRun(
            commandId,
            parsed.Name,
            // ⚠️ `recordInput: false` ⇒ 参数不记（避免与会话日志里的领域事件重复）。
            definition.RecordInput ? parsed.RawInput : null).ToSessionEvent());

        var settle = (CommandResult result) =>
        {
            session.Append(new CommandDone(
                commandId,
                result.IsSuccess,
                result.Text.Length == 0 ? null : result.Text,
                result.SourceEventSeq).ToSessionEvent());
            return new CommandExecution(commandId, result);
        };

        var invocation = new CommandInvocation(commandId, session, parsed.RawInput, cancellation);

        try
        {
            var result = await definition.Handler(invocation).ConfigureAwait(false);
            return settle(result);
        }
        catch (OperationCanceledException)
        {
            // 取消：写一条错误的 done（收尾失败也要容忍），然后把异常原样抛。
            SettleThrown(session, commandId, "command was cancelled");
            throw;
        }
        catch (Exception error)
        {
            // ⚠️ 收尾失败不盖掉原错误。
            SettleThrown(session, commandId, error.Message);
            throw;
        }
    }

    /// <summary>当前可见的命令数（诊断用）。</summary>
    /// <param name="scope">作用域键。</param>
    /// <returns>合并之后的条目数。</returns>
    public int Count(object? scope = null) => View(scope).Count;

    /// <summary>合并出某个作用域可见的视图。</summary>
    /// <param name="scope">作用域键。</param>
    /// <returns>名字 → 定义（最近的作用域胜出）。</returns>
    private Dictionary<string, CommandDefinition> View(object? scope)
    {
        var merged = _layers.Merge(scope, layer => layer.Commands);
        var view = new Dictionary<string, CommandDefinition>(merged.Count, StringComparer.Ordinal);
        foreach (var entry in merged) view[entry.Key] = entry.Value;
        return view;
    }

    /// <summary>写一条 <c>kind: error</c> 的 done，收尾失败只丢日志。</summary>
    /// <param name="session">会话。</param>
    /// <param name="commandId">配对 id。</param>
    /// <param name="text">错误文本。</param>
    /// <remarks>
    /// <b>⚠️ 收尾失败要吞掉。</b> 此时已有更重要的失败（处理器的那个）在往外走，
    /// 抛一个"写日志失败"会把它盖掉，而排查的人会去查日志为什么写不进去——
    /// **那与真正的问题无关**。
    /// </remarks>
    private static void SettleThrown(Session session, CommandId commandId, string text)
    {
        try
        {
            session.Append(new CommandDone(commandId, IsSuccess: false, text).ToSessionEvent());
        }
        catch (Exception)
        {
            // 吞掉：处理器自己的错误更重要。
        }
    }

    /// <summary>铸下一个配对 id。</summary>
    /// <returns>`cmd-{实例令牌}-{序号}`。</returns>
    /// <remarks>
    /// <b>⚠️ 带实例令牌，不只是序号。</b> 日志是追加的、会话可恢复；
    /// 只有序号的话，重启后铸出的第一个 id 会与上一进程的撞上。
    /// </remarks>
    private CommandId MintCommandId()
    {
        _commandSeq += 1;
        return new CommandId($"cmd-{_instanceToken}-{_commandSeq}");
    }

    /// <summary>校验一条定义。</summary>
    /// <param name="definition">定义。</param>
    /// <exception cref="InvalidOperationException">名字不合法，或声明了本仓不支持的附件。</exception>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 名字与 <see cref="CommandLine"/> 的语法必须一致。</b> 一个能注册却解析不到的名字
    /// 会让"注册成功但永远调不到"变成一次静默失败。
    /// </para>
    /// <para>
    /// <b>⚠️ 声明 <c>AcceptsAttachments</c> 就直接拒绝。</b> 本仓没有附件存储——
    /// 让一个命令挂上"我支持附件"的牌子，然后每次收到附件都失败，比注册时说清楚要糟得多。
    /// </para>
    /// </remarks>
    private static void Validate(CommandDefinition definition)
    {
        if (CommandLine.Parse("/" + definition.Name) is not { } parsed
            || parsed.Name != definition.Name
            || parsed.RawInput.Length != 0)
        {
            throw new InvalidOperationException(
                $"command name \"{definition.Name}\" is not a valid slash-command name "
                + "(lowercase letter, then lowercase letters/digits/underscore/hyphen)");
        }

        if (definition.AcceptsAttachments)
        {
            throw new InvalidOperationException(
                $"command \"{definition.Name}\" declares attachment input, but this host composes no attachment store");
        }
    }

    /// <summary>一个作用域层：一张按名字索引的命令表。</summary>
    private sealed class CommandLayer : IScopeLayer
    {
        public NamedEntries<CommandDefinition> Commands { get; } =
            new(name => new InvalidOperationException(
                $"command \"{name}\" is already registered in this scope"));

        public bool IsEmpty() => Commands.IsEmpty;
    }
}
