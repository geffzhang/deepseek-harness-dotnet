namespace Dsh.Infra;

using System.Text.RegularExpressions;

/// <summary>正在运行的 /plan 命令。</summary>
public sealed record PlanRunningCommand(string CommandId, bool Wanted);

/// <summary>plan 投影的完整状态。</summary>
public sealed record PlanModeState(
    bool Active,
    bool? Wanted,
    PlanRunningCommand? Running,
    bool? ActiveAtLastHeader);

/// <summary>客户端看到的 plan 投影。</summary>
public sealed record PlanModeView(bool Active, bool Pending);

/// <summary>plan-mode 的配置、计划标题与投影纯规则。</summary>
public static class PlanModeRules
{
    private static readonly Regex Heading = new(@"^#{1,6}\s+(.+?)\s*$", RegexOptions.CultureInvariant);
    private static readonly Regex RequiredHeading = new(@"^#\s+\S", RegexOptions.CultureInvariant);

    /// <summary>校验部署-owned 的指导文案；未知字段直接拒绝。</summary>
    public static string ResolveSection(string? section, IEnumerable<string>? unknownKeys = null)
    {
        if (section is null) throw new ArgumentException("PlanModeConfig needs a string `section`");
        if (section.Trim().Length == 0) throw new ArgumentException("PlanModeConfig needs a non-empty `section`");
        var unknown = unknownKeys?.Where(key => key != "section").ToArray() ?? [];
        if (unknown.Length > 0)
        {
            throw new ArgumentException(
                $"PlanModeConfig has unknown key(s) {string.Join(", ", unknown)} — config is {{ section }}");
        }
        return section;
    }

    /// <summary>返回计划的第一级到第六级 markdown 标题。</summary>
    public static string? FirstHeading(string plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        foreach (var line in plan.Split('\n'))
        {
            var match = Heading.Match(line.TrimEnd('\r'));
            if (match.Success) return match.Groups[1].Value;
        }
        return null;
    }

    /// <summary>退出工具要求计划以一级标题开头。</summary>
    public static void ValidateReviewPlan(string plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (!RequiredHeading.IsMatch(plan.Trim()))
        {
            throw new ArgumentException(
                "exit_plan_mode requires a non-empty markdown plan starting with a # heading");
        }
    }

    /// <summary>空日志默认未激活。</summary>
    public static PlanModeState Initial => new(false, null, null, null);

    /// <summary>/plan 命令开始运行；没有参数时保持状态不变。</summary>
    public static PlanModeState CommandRun(PlanModeState state, string name, string? args, string commandId)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (name != "plan" || args is null) return state;
        var wanted = args.Trim() != "off";
        return state with { Running = new PlanRunningCommand(commandId, wanted) };
    }

    /// <summary>命令结束：成功且意图不同于当前状态时成为待决意图。</summary>
    public static PlanModeState CommandDone(PlanModeState state, string commandId, string kind)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (state.Running is not { } running || running.CommandId != commandId) return state;
        var wanted = kind == "success" && running.Wanted != state.Active ? running.Wanted : (bool?)null;
        return state with { Wanted = wanted, Running = null };
    }

    /// <summary>已提交的 plan/mode 事件清空待决意图。</summary>
    public static PlanModeState Mode(PlanModeState state, bool active) =>
        (state ?? throw new ArgumentNullException(nameof(state))) with { Active = active, Wanted = null };

    /// <summary>请求头记录当时的已提交状态。</summary>
    public static PlanModeState Header(PlanModeState state) =>
        (state ?? throw new ArgumentNullException(nameof(state))) with { ActiveAtLastHeader = state.Active };

    /// <summary>客户端视图：运行中的命令意图优先于待决意图。</summary>
    public static PlanModeView View(PlanModeState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        var wanted = state.Running?.Wanted ?? state.Wanted;
        return new PlanModeView(state.Active, wanted is not null && wanted != state.Active);
    }
}
