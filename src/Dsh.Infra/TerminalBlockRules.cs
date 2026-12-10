namespace Dsh.Infra;

/// <summary>终端块状态 pill 的四类 settled 结果。</summary>
public enum TerminalStatusKind
{
    None,
    Signal,
    NoExitCode,
    ExitCode,
}

/// <summary>运行点表达的三种状态。</summary>
public enum TerminalRunState
{
    Ongoing,
    Error,
    Done,
}

/// <summary>
/// TerminalBlock 的纯规则：prompt 标签、状态分类、命令行切分与输出体/复制按钮门。
/// 不含 ANSI 解析、head/tail 截断、复制反馈、React 渲染与 CSS。
/// </summary>
public static class TerminalBlockRules
{
    /// <summary>
    /// home 本身折叠成 ~，否则取最后一个路径段；两种分隔符都认，尾部分隔符忽略，
    /// 没有路径段时回退到原始 cwd。
    /// </summary>
    public static string PromptLabel(string cwd, string? home)
    {
        ArgumentNullException.ThrowIfNull(cwd);

        var trimmed = TrimTrailingSeparators(cwd);
        if (home is not null
            && string.Equals(trimmed, TrimTrailingSeparators(home), StringComparison.Ordinal)) return "~";

        var segment = trimmed.Split('/', '\\').LastOrDefault();
        return string.IsNullOrEmpty(segment) ? cwd : segment;
    }

    /// <summary>signal 优先于 exitCode；null exitCode 表示 settled 但没有退出码。</summary>
    public static TerminalStatusKind ClassifyStatus(int? exitCode, string? signal)
    {
        if (signal is not null) return TerminalStatusKind.Signal;
        if (exitCode is null) return TerminalStatusKind.NoExitCode;
        return exitCode.Value != 0 ? TerminalStatusKind.ExitCode : TerminalStatusKind.None;
    }

    /// <summary>running 优先；settled 后只有状态 pill 非空才是 error。</summary>
    public static TerminalRunState ClassifyRunState(bool running, int? exitCode, string? signal)
    {
        if (running) return TerminalRunState.Ongoing;
        return ClassifyStatus(exitCode, signal) != TerminalStatusKind.None
            ? TerminalRunState.Error
            : TerminalRunState.Done;
    }

    /// <summary>后台调用只在仍在运行时才画运行点。</summary>
    public static bool ShowRunState(bool runStateDot, bool background, bool running) =>
        runStateDot && (!background || running);

    /// <summary>一个尾部换行是终止符不是空命令；其余换行逐行切分。</summary>
    public static string[] CommandLines(string command)
    {
        ArgumentNullException.ThrowIfNull(command);
        var body = command.EndsWith('\n') ? command[..^1] : command;
        return body.Split('\n');
    }

    /// <summary>输出体在后台调用中永不显示；running 且尚无输出时也只有 banner。</summary>
    public static bool ShowBody(bool background, bool running, bool empty) =>
        !background && (!running || !empty);

    /// <summary>有显式 copyText 就一定给复制按钮；否则只在 settled 且有可见输出时给。</summary>
    public static bool ShowCopy(bool hasCopyText, bool background, bool running, bool empty) =>
        hasCopyText || (!background && !running && !empty);

    private static string TrimTrailingSeparators(string value) => value.TrimEnd('/', '\\');
}
