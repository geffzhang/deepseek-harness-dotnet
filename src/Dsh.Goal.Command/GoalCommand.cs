namespace Dsh.Goal.Command;

using Dsh.AgentLoop;
using Dsh.Commands;
using Dsh.Cordis;
using Dsh.Goal.Domain;
using Dsh.Goal.Service;

using GoalPhase = Dsh.Goal.Domain.GoalPhase;
using GoalServiceType = Dsh.Goal.Service.GoalService;

/// <summary>一条被解析出来的 <c>/goal</c> 子命令（上游闭联合 <c>GoalCommand</c>）。</summary>
/// <remarks>
/// <b>它是一个明确枚举的封闭集合，不是"字符串 ＋ 到处 if"。</b> 上游用 TS 联合并在末尾放
/// <c>assertNever</c> 兜底；本仓用一个抽象记录 ＋ 五个子类表达同一件事，`switch` 到子类就有载荷，
/// 漏掉一支编译期就报（比运行期 <c>assertNever</c> 更早）。
/// </remarks>
public abstract record GoalVerb
{
    /// <summary>不带参数：显示当前目标或"未设置"。</summary>
    public sealed record Show : GoalVerb;

    /// <summary>带目标文案创建。</summary>
    /// <param name="Objective">已 trim 的文案。</param>
    public sealed record Create(string Objective) : GoalVerb;

    /// <summary>改目标文案。</summary>
    /// <param name="Objective">已 trim 的文案。</param>
    public sealed record Edit(string Objective) : GoalVerb;

    /// <summary>`edit` 后面没给文案。</summary>
    public sealed record InvalidEdit : GoalVerb;

    /// <summary>暂停。</summary>
    public sealed record Pause : GoalVerb;

    /// <summary>恢复。</summary>
    public sealed record Resume : GoalVerb;

    /// <summary>清除。</summary>
    public sealed record Clear : GoalVerb;
}

/// <summary>
/// <c>/goal</c> 的纯语法层（上游 <c>parseGoalCommand</c>）：把一段原文变成 <see cref="GoalVerb"/>。
/// </summary>
public static class GoalCommandLine
{
    /// <summary>用法提示（每条错误消息都缀上它）。</summary>
    public const string Usage = "Usage: /goal [<objective>|clear|edit <objective>|pause|resume]";

    /// <summary>解析命令名之后的原文。</summary>
    /// <param name="rawInput">命令名之后的原文（含分隔空白）。</param>
    /// <returns>解析出的子命令。</returns>
    /// <remarks>
    /// <para>
    /// <b>只认三个"整词"控制字与一个 <c>edit</c> 前缀。</b> 上游照抄的语义：
    /// 整段 trim 之后，若与 <c>clear</c>/<c>pause</c>/<c>resume</c> 之一**完全相等**（忽略大小写）就是那条控制；
    /// 恰好是 <c>edit</c> 则是"缺文案的编辑"；以 <c>edit</c> ＋ 空白开头则是编辑；
    /// 其余一切——**包括 <c>pause everything only after verification</c>**——都当作目标文案。
    /// 把"以 pause 开头"当暂停会让用户写不了以这些词开头的目标。
    /// </para>
    /// <para>
    /// <b><c>edit</c> 后面必须跟空白才算编辑。</b> <c>editfoo</c> 是一个目标而不是"编辑 foo"——
    /// 前瞻 <c>(?=\s)</c>（外加行尾）保证这一点。
    /// </para>
    /// </remarks>
    public static GoalVerb Parse(string? rawInput)
    {
        var input = (rawInput ?? string.Empty).Trim();
        if (input.Length == 0)
        {
            return new GoalVerb.Show();
        }

        if (string.Equals(input, "clear", StringComparison.OrdinalIgnoreCase))
        {
            return new GoalVerb.Clear();
        }

        if (string.Equals(input, "pause", StringComparison.OrdinalIgnoreCase))
        {
            return new GoalVerb.Pause();
        }

        if (string.Equals(input, "resume", StringComparison.OrdinalIgnoreCase))
        {
            return new GoalVerb.Resume();
        }

        if (string.Equals(input, "edit", StringComparison.OrdinalIgnoreCase))
        {
            return new GoalVerb.InvalidEdit();
        }

        // "edit" + 至少一个空白 ⇒ 其后（trim 过）是替换文案。
        if (input.Length > 4
            && input.AsSpan(0, 4).Equals("edit", StringComparison.OrdinalIgnoreCase)
            && char.IsWhiteSpace(input[4]))
        {
            return new GoalVerb.Edit(input[4..].Trim());
        }

        return new GoalVerb.Create(input);
    }
}

/// <summary>
/// <c>/goal</c> 的呈现层（上游 <c>phaseLabel</c>／<c>commandHint</c>／<c>renderGoal</c>）。
/// </summary>
/// <remarks>
/// <b>呈现只读 durable 字段，不暴露 compare-and-set 内部。</b> 用户看不到 revision——
/// 那是并发控制的机制，不是他要关心的东西。
/// </remarks>
public static class GoalCommandRender
{
    /// <summary>阶段的展示标签（与持久词汇一致）。</summary>
    public static string PhaseLabel(GoalPhase phase) => phase switch
    {
        GoalPhase.Active => "active",
        GoalPhase.Paused => "paused",
        GoalPhase.Blocked => "blocked",
        GoalPhase.Complete => "complete",
        _ => throw new ArgumentOutOfRangeException(nameof(phase), phase, "unknown goal phase"),
    };

    /// <summary>当前状态下有意义的后续命令。</summary>
    /// <param name="goal">当前视图。</param>
    /// <returns>一句逗号分隔的提示。</returns>
    /// <remarks>
    /// <b>active 且已武装时提示 <c>pause</c>，已撤资格时提示 <c>resume</c>。</b>
    /// 这一格是"同一阶段两种资格"的唯一可见差别——不给提示的话用户会去按 resume 然后被拒。
    /// </remarks>
    public static string CommandHint(GoalView goal) => goal.Phase switch
    {
        GoalPhase.Active => goal.Activation == GoalActivation.Armed
            ? "/goal edit <objective>, /goal pause, /goal clear"
            : "/goal edit <objective>, /goal resume, /goal clear",
        GoalPhase.Paused or GoalPhase.Blocked => "/goal edit <objective>, /goal resume, /goal clear",
        GoalPhase.Complete => "/goal <objective>, /goal clear",
        _ => throw new ArgumentOutOfRangeException(nameof(goal), goal.Phase, "unknown goal phase"),
    };

    /// <summary>渲染一份目标状态成命令结果。</summary>
    /// <param name="title">首行标题（"Goal"／"Goal created"／…）。</param>
    /// <param name="goal">当前视图。</param>
    /// <returns>成功的命令结果。</returns>
    /// <exception cref="InvalidOperationException">blocked 却缺理由（持久回放本应保证不会）。</exception>
    public static CommandResult RenderGoal(string title, GoalView goal)
    {
        ArgumentNullException.ThrowIfNull(goal);

        var lines = new List<string>
        {
            title,
            $"Status: {PhaseLabel(goal.Phase)}",
        };

        if (goal.Phase == GoalPhase.Blocked)
        {
            var reason = goal.BlockedReason
                ?? throw new InvalidOperationException("blocked goal is missing its reason");
            lines.Add($"Blocker: {reason.Code}: {reason.Message}");
        }

        lines.Add($"Objective: {goal.Objective}");
        lines.Add($"Rounds: {goal.RoundsStarted}/{goal.MaxGoalRounds}");
        lines.Add($"Activation: {(goal.Activation == GoalActivation.Armed ? "armed" : "disarmed")}");
        lines.Add(string.Empty);
        lines.Add($"Commands: {CommandHint(goal)}");

        return new CommandResult(true, string.Join('\n', lines));
    }
}

/// <summary>
/// <c>/goal</c> 的执行体（上游 <c>executeGoalCommand</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>每个分支都直接读一次当前目标，然后交给领域方法。</b> 上游没有缓存——命令是无状态的，
/// 状态在会话日志里。这也让"读完到写之间被改了"由 CAS 自然拒绝（领域方法拿 revision 比）。
/// </para>
/// <para>
/// <b>只有 <see cref="GoalError"/> 被翻成"命令在当前状态下不合法"。</b> 其它异常原样抛——
/// 上游同一条：把实现错误伪装成可预期的命令结果，会让真正的 bug 永远看不见。
/// </para>
/// </remarks>
public static class GoalCommandExecutor
{
    /// <summary>执行一次已解析的 <c>/goal</c>。</summary>
    /// <param name="goals">goal 领域服务。</param>
    /// <param name="agent">发起命令的活代理。</param>
    /// <param name="rawInput">命令名之后的原文。</param>
    /// <returns>命令结果；被领域拒绝时是 <see cref="CommandResult.IsSuccess"/> 为 false 的结果。</returns>
    /// <exception cref="ArgumentNullException">参数为 <see langword="null"/>。</exception>
    /// <remarks>
    /// <para>
    /// <b>⚠️ <c>goals.Get</c> 也在 <c>try</c> 里面。</b> 上游的 try 包住的是
    /// <c>const current = ctx.goals.get(...)</c> 起的**整段**，不只是那几个变更调用。
    /// 把读放在外面，`Get` 自己的 <see cref="GoalError"/>（代理不活、投影留住回放失败）
    /// 就会一路冒到宿主——那本该是"这条命令此刻不合法"的一句话。
    /// </para>
    /// <para>
    /// <b>⚠️ 只吞 <see cref="GoalError"/>。</b> 别的异常原样抛。上游同一分支的注释说明：
    /// 把实现错误翻成可预期的命令结果，等于让真正的 bug 永远看不见——
    /// 宿主会把抛出的异常当故障处理（日志、上报），而命令结果只会被当成一句提示。
    /// </para>
    /// <para>
    /// <b>⚠️ 拒绝在前、领域调用在后，顺序不能换。</b> "已经有一个 active 目标"这种拒绝，
    /// 上游是在**调 <c>create</c> 之前**判定并返回的——不是靠 <c>create</c> 抛出再翻。
    /// 差别在措辞：领域抛的是 <c>goal "goal-…" already exists with phase "active"</c>，
    /// 那是给排查的人看的；这里给的是一句带后续动作的指引。
    /// </para>
    /// </remarks>
    public static CommandResult Execute(GoalServiceType goals, IAgent agent, string rawInput)
    {
        ArgumentNullException.ThrowIfNull(goals);
        ArgumentNullException.ThrowIfNull(agent);

        try
        {
            var verb = GoalCommandLine.Parse(rawInput);
            var current = goals.Get(agent);

            return verb switch
            {
                GoalVerb.Show => current is null
                    ? new CommandResult(true, $"No goal is currently set.\n{GoalCommandLine.Usage}")
                    : GoalCommandRender.RenderGoal("Goal", current),
                GoalVerb.InvalidEdit => new CommandResult(
                    false,
                    $"Goal editing requires a replacement objective.\n{GoalCommandLine.Usage}"),
                GoalVerb.Create create => Create(goals, agent, current, create.Objective),
                GoalVerb.Edit edit => Edit(goals, agent, current, edit.Objective),
                GoalVerb.Pause => current is null
                    ? MissingGoal("pause")
                    : GoalCommandRender.RenderGoal(
                        "Goal paused", goals.Pause(agent, new GoalRef(current.Id, current.Revision))),
                GoalVerb.Resume => current is null
                    ? MissingGoal("resume")
                    : GoalCommandRender.RenderGoal(
                        "Goal resumed", goals.Resume(agent, new GoalRef(current.Id, current.Revision))),
                GoalVerb.Clear => current is null
                    ? new CommandResult(true, "No goal to clear.")
                    : Clear(goals, agent, current),
                _ => throw new ArgumentOutOfRangeException(nameof(verb), verb, "unknown goal verb"),
            };
        }
        catch (GoalError)
        {
            // ⚠️ 措辞里**不提**具体原因。领域错误带 id 与阶段，对用户没意义；
            //    对排查有意义的那条已经在会话日志里（goal/change 之前的那次 appends 失败/拒绝）。
            return new CommandResult(
                false,
                "The goal command is not valid for the current state. "
                + "Run /goal to view available commands.");
        }
    }

    private static CommandResult Create(GoalServiceType goals, IAgent agent, GoalView? current, string objective)
    {
        if (current is not null && current.Phase != GoalPhase.Complete)
        {
            return new CommandResult(
                false,
                $"A goal is already {GoalCommandRender.PhaseLabel(current.Phase)}. "
                + "Use /goal edit <objective> to change it or /goal clear before replacing it.");
        }

        return GoalCommandRender.RenderGoal("Goal created", goals.Create(agent, new CreateGoalRequest(objective)));
    }

    private static CommandResult Edit(GoalServiceType goals, IAgent agent, GoalView? current, string objective)
    {
        if (current is null)
        {
            return MissingGoal("edit");
        }

        // 已完成的目标不能"编辑"——直接开一个新的（上游同一分支）。
        if (current.Phase == GoalPhase.Complete)
        {
            return GoalCommandRender.RenderGoal("Goal created", goals.Create(agent, new CreateGoalRequest(objective)));
        }

        return GoalCommandRender.RenderGoal(
            "Goal updated",
            goals.Edit(agent, new GoalRef(current.Id, current.Revision), new EditGoalRequest(Objective: objective)));
    }

    private static CommandResult Clear(GoalServiceType goals, IAgent agent, GoalView current)
    {
        goals.Clear(agent, new GoalRef(current.Id, current.Revision));
        return new CommandResult(true, "Goal cleared.");
    }

    private static CommandResult MissingGoal(string action) =>
        new(false, $"No goal is currently set; /goal {action} requires one. {GoalCommandLine.Usage}");
}

/// <summary>
/// <c>/goal</c> 命令的注册（上游 <c>apply</c>）。
/// </summary>
public static class GoalCommandRegistration
{
    /// <summary>命令名（不含前导斜杠）。</summary>
    public const string Name = "goal";

    /// <summary>发现 UI 里的一句话说明。</summary>
    public const string Description = "Set or view the goal for a long-running task";

    /// <summary>参数提示。</summary>
    public const string InputHint = "[<objective>|clear|edit <objective>|pause|resume]";

    /// <summary>把 <c>/goal</c> 注册进命令注册表。</summary>
    /// <param name="registry">命令注册表。</param>
    /// <param name="context">决定落在哪层、清理挂在谁身上的上下文。</param>
    /// <param name="goals">goal 领域服务。</param>
    /// <param name="agents">活代理注册表（命令调用带的是会话，要解析回活代理）。</param>
    /// <returns>撤销注册的句柄。</returns>
    /// <exception cref="ArgumentNullException">任一参数为 <see langword="null"/>。</exception>
    /// <remarks>
    /// <para>
    /// <b><c>AcceptAttachments</c> 保持 <see langword="false"/>。</b> 上游声明 <c>attachments: true</c>，
    /// 那是给"目标带参考图/文件"用的；本仓命令层没有附件存储（见 `CommandDefinition` 的说明），
    /// 声明 true 会在执行前被直接拒。**保留 false 是诚实的缩小**，记进差异账。
    /// </para>
    /// <para>
    /// <b>会话 → 活代理的解析在这里做。</b> 上游 <c>CommandInvocation</c> 直接带 <c>agent</c>；
    /// 本仓的 <see cref="CommandInvocation"/> 只带 <see cref="CommandInvocation.Session"/>，
    /// 于是用 <see cref="AgentRegistry.Get"/> 按会话 id 查——查不到说明这个会话没有活代理，
    /// 那是"调用方用错了入口"，抛而不是编一个替身。
    /// </para>
    /// <para>
    /// <b>⚠️ 上游模块头部的 <c>name</c>／<c>inject</c>／<c>definitionId</c> 三件事在这里没有对应物。</b>
    /// <c>name</c>（<c>'command-goal'</c>）与 <c>inject</c>（<c>['commands','goals']</c>）是 Cordis 装载器的
    /// 事实：本仓的 <see cref="CommandRegistry"/> **不是** ctx 服务（它由宿主自己 new 出来再传进来），
    /// 所以既没有 <c>commands</c> 可声明依赖，也没有"这个模块叫什么"要登记。
    /// <c>definitionId</c> 是上游 RPC 投影的稳定标识，本仓的 <see cref="CommandDefinition"/> 不带这一格。
    /// 三者都记进差异账，而不是编个空壳把它们"补上"。
    /// </para>
    /// </remarks>
    public static IEffectHandle Register(
        CommandRegistry registry,
        Context context,
        GoalServiceType goals,
        AgentRegistry agents)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(goals);
        ArgumentNullException.ThrowIfNull(agents);

        return registry.Register(context, new CommandDefinition(
            Name,
            Description,
            invocation =>
            {
                var agent = agents.Get(invocation.Session.Id)
                    ?? throw new InvalidOperationException(
                        $"no live agent for session \"{invocation.Session.Id.Value}\"; "
                        + "the /goal command must be invoked for a live agent's session");

                // ⚠️ 领域拒绝已经在 `Execute` 里翻成命令结果了；这里**不再包一层 try**。
                //    包两层的后果是"谁能翻"说不清，而且第二层会把第一层没拦的异常也吞掉。
                return Task.FromResult(GoalCommandExecutor.Execute(goals, agent, invocation.RawInput));
            },
            RecordInput: true));
    }
}
