namespace Dsh.Tools.Fs;

using Dsh.Cordis;
using Dsh.Tools;

/// <summary>
/// <c>working_directory</c> 工具自己的装配（上游 <c>tool-working-directory</c> 包）。
/// </summary>
/// <remarks>
/// <b>独立于 <see cref="FsTools"/>。</b> 上游也是两个包：文件工具族与目录工具各有自己的
/// plugin。把它们塞进同一个插件会让"只装文件工具"的部署多出一个能改 cwd 的入口，
/// 而那个入口的能力边界与文件工具完全不同。
/// </remarks>
public static class WorkingDirectoryTools
{
    /// <summary>插件名（上游包名）。</summary>
    public const string PluginName = "tool-working-directory";

    /// <summary>插件装载声明。</summary>
    public static readonly Plugin Plugin = new(Apply, PluginName);

    /// <summary>把目录工具注册进 <c>tools</c> 服务。</summary>
    public static Effect Apply(Context ctx, object? config)
    {
        ArgumentNullException.ThrowIfNull(ctx);

        var runtime = ctx.Get<ToolRuntime>(ToolRuntime.ServiceName)
            ?? throw new InvalidOperationException(
                "tool-working-directory requires the tools service; load ToolRuntime before this plugin");

        var dispose = runtime.Register(WorkingDirectoryToolDefinition.Create(ctx), ctx);
        _ = ctx.Effect(
            () => new Effect.Disposer(() =>
            {
                dispose();
                return ValueTask.CompletedTask;
            }),
            "tool-working-directory registration");

        return Effect.None.Instance;
    }
}
