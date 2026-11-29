namespace Dsh.Tools.Fs;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Infra;
using Dsh.Tools;
using Dsh.WorkingDirectory;

/// <summary>
/// <c>working_directory</c> 工具（上游 <c>tool-working-directory/src/index.ts</c>，42 行）。
/// </summary>
/// <remarks>
/// <b>读走接缝，写走强类型服务。</b> 不传 <c>cd</c> 是 <c>ensure</c>，要走工具层声明的
/// <see cref="IWorkingDirectorySeam"/>（于是取消与"确保存在"跟 <c>run_code</c> 同形状）；
/// 传了 <c>cd</c> 才是 <see cref="WorkingDirectoryService.Set"/>。把两者合成一个
/// "带可选参数的读"会丢掉这道形状差——上游本来就是两条分支。
/// <para>
/// <b>通知接缝是可选的。</b> 没有投法接缝的部署仍能切换目录，只是模型收不到那句通知；
/// 桌面宿主挂了真接缝，通知与 SDK writer 走同一个来源。
/// </para>
/// </remarks>
public static class WorkingDirectoryToolDefinition
{
    /// <summary>工具名（上游字面量）。</summary>
    public const string ToolName = "working_directory";

    /// <summary>造一份挂在这个上下文上的定义。</summary>
    public static ToolDefinition Create(Context ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);

        return DefineTool.Create(new DefineToolOptions
        {
            Name = ToolName,
            Description = "Read or change the current working directory of this session.",
            Parameters = FsToolSchemas.Parameters(
                ("cd", "string", false, "Existing directory to enter. Omit to read the current directory.")),
            Output = new ToolOutputSpec(
                OutputSchema(),
                static (_, value) => [new TextBlock(CwdOf(value))],
                static (_, value) => new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["cwd"] = CwdOf(value),
                }),
            IsConcurrencySafe = static _ => false,
            Execute = async (args, runCtx) =>
            {
                var agent = runCtx.Execution.Agent
                    ?? throw new InvalidOperationException("working_directory requires an agent Session");
                var signal = runCtx.Execution.Signal;
                var sessions = ctx.Get<IAgentSessionSeam>(ToolRuntime.AgentSessionServiceName)
                    ?? throw new InvalidOperationException(
                        "working_directory requires the agentSession service");
                var directories = ctx.Get<WorkingDirectoryService>(WorkingDirectoryService.ServiceName)
                    ?? throw new InvalidOperationException(
                        "working_directory requires the workingDirectory service");
                var session = sessions.SessionOf(agent);

                var cd = args is IReadOnlyDictionary<string, object?> map
                    && map.TryGetValue("cd", out var raw)
                    && raw is string text
                        ? text
                        : null;

                if (cd is null)
                {
                    var seam = ctx.Get<IWorkingDirectorySeam>(ToolRuntime.WorkingDirectorySeamName, strict: false)
                        ?? throw new InvalidOperationException(
                            "working_directory requires a workingDirectory seam");
                    var cwd = await seam.EnsureAsync(agent, signal).ConfigureAwait(false);
                    return new Dictionary<string, object?>(StringComparer.Ordinal) { ["cwd"] = cwd };
                }

                var files = ctx.Get<IFileSystem>(WorkingDirectoryService.FileSystemServiceName, strict: false)
                    ?? throw new InvalidOperationException(
                        "working_directory requires a file system");
                var notice = ctx.Get<IWorkingDirectoryNoticeSeam>(
                    ToolRuntime.WorkingDirectorySeamName, strict: false);
                var changed = directories.Set(
                    session,
                    cd,
                    files,
                    notice is null ? null : text => notice.Notify(agent, text),
                    signal);

                return new Dictionary<string, object?>(StringComparer.Ordinal) { ["cwd"] = changed };
            },
        });
    }

    private static string CwdOf(object? value) =>
        value is IReadOnlyDictionary<string, object?> map
        && map.TryGetValue("cwd", out var raw)
        && raw is string text
            ? text
            : throw new InvalidOperationException("working_directory result has no cwd string");

    private static Dictionary<string, object?> OutputSchema() => new(StringComparer.Ordinal)
    {
        ["type"] = "object",
        ["additionalProperties"] = false,
        ["properties"] = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["cwd"] = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["type"] = "string",
                ["required"] = true,
                ["description"] = "The current working directory after the call.",
            },
        },
    };
}
