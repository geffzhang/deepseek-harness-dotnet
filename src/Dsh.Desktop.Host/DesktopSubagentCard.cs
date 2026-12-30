namespace Dsh.Desktop.Host;

/// <summary>设置 UI 面向的完整卡片契约（preset 操作面＋上游等价 limits／model-selection 卡片）。</summary>
public interface IDesktopSubagentSettingsCard : IDesktopSubagentSettings
{
    /// <summary>分段编辑的 limits 与 model-selection 组合卡片。</summary>
    DesktopSubagentCard Card { get; }
}

/// <summary>组合卡片快照（对齐上游 <c>subagentCardShell</c>）。</summary>
public sealed record DesktopSubagentCardState(
    SettingsFormShell Shell,
    SubagentLimitsCardState Limits,
    SubagentModelSelectionCardState Models);

/// <summary>
/// 把 limits 与 model-selection 两张卡片合成一个设置操作面（对齐上游 `subagentCardFace`）。
/// </summary>
/// <remarks>
/// 一次保存只提交脏分段，绝不重写未改动的模型授权；保存进行中拒绝放弃，
/// 以免丢掉尚未落地的草稿。窗口只依赖这个窄口，不认识 <c>Context</c>。
/// </remarks>
public sealed class DesktopSubagentCard
{
    public DesktopSubagentCard(string configPath)
    {
        Limits = new DesktopSubagentLimitsCard(configPath);
        Models = new DesktopSubagentModelSelectionCard(configPath);
    }

    /// <summary>分段编辑委派上限。</summary>
    public DesktopSubagentLimitsCard Limits { get; }

    /// <summary>分段编辑模型白名单。</summary>
    public DesktopSubagentModelSelectionCard Models { get; }

    /// <summary>当前组合卡片快照。</summary>
    public DesktopSubagentCardState State()
    {
        var limits = Limits.State();
        var models = Models.State();
        var sections = new[] { limits.Shell, models.Shell }.Where(section => section.Available).ToArray();
        var shell = new SettingsFormShell(
            Available: sections.Length > 0,
            Writable: sections.All(section => section.Writable),
            Dirty: sections.Any(section => section.Dirty),
            Invalid: sections.Any(section => section.Invalid)
                || (models.Shell.Available && models.Shell.Dirty && models.Conflicted),
            Saving: sections.Any(section => section.Saving),
            Failed: sections.Any(section => section.Failed));
        return new DesktopSubagentCardState(shell, limits, models);
    }

    /// <summary>保存全部合法草稿，只写入脏分段。</summary>
    public void Save()
    {
        var state = State();
        if (!state.Shell.Available || !state.Shell.Writable || !state.Shell.Dirty
            || state.Shell.Invalid || state.Shell.Saving) return;
        if (state.Models.Shell.Dirty) Models.Save();
        if (state.Limits.Shell.Dirty) Limits.Save();
    }

    /// <summary>放弃两张卡片的草稿；保存进行中不放弃。</summary>
    public void Discard()
    {
        if (State().Shell.Saving) return;
        Limits.Discard();
        Models.Discard();
    }
}
