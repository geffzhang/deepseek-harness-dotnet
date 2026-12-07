namespace Dsh.Cmdline;

using System.Collections.ObjectModel;

/// <summary>跨 commander 副本都需要实现的最小控制流错误形状。</summary>
public interface ICommanderErrorLike
{
    /// <summary>commander 的控制流码。</summary>
    string Code { get; }

    /// <summary>终端退出码。</summary>
    int ExitCode { get; }
}

/// <summary>供纯规则检查的 commander 命令树节点。</summary>
public sealed class CommandNode
{
    /// <summary>该节点是否声明了 action。</summary>
    public bool HasActionHandler { get; init; }

    /// <summary>已注册的子命令。</summary>
    public List<CommandNode> Commands { get; } = [];

    /// <summary>该节点是否已接管 exit。</summary>
    public bool ExitOverridden { get; set; }

    /// <summary>该节点是否已接管输出。</summary>
    public bool OutputRouted { get; set; }
}

/// <summary>启动器交给应用的命令行快照与 commander 控制流识别规则。</summary>
public static class AppCmdlineRules
{
    /// <summary>把参数复制成调用方不可变的快照。</summary>
    public static ReadOnlyCollection<string> SnapshotArgs(IEnumerable<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);
        return Array.AsReadOnly(args.ToArray());
    }

    /// <summary>结构性识别 commander 控制流错误，不依赖类身份。</summary>
    public static bool IsCommanderError(object? error) => error is ICommanderErrorLike candidate
        && candidate.Code.StartsWith("commander.", StringComparison.Ordinal);

    /// <summary>根或任意深度子命令声明了 action 就可以解析。</summary>
    public static bool HasAction(CommandNode command)
    {
        ArgumentNullException.ThrowIfNull(command);
        return command.HasActionHandler || command.Commands.Any(HasAction);
    }

    /// <summary>exit 与输出配置必须递归到已注册的子命令。</summary>
    public static void ConfigureExitAndOutput(CommandNode command)
    {
        ArgumentNullException.ThrowIfNull(command);
        command.ExitOverridden = true;
        command.OutputRouted = true;
        foreach (var child in command.Commands) ConfigureExitAndOutput(child);
    }
}
