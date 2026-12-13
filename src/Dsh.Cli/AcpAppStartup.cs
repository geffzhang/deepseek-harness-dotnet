namespace Dsh.Cli;

using System.Linq;
using Dsh.Boot.Cmdline;
using Dsh.Cordis;

/// <summary><c>@deepseek-ai/dsh-acp-app</c> 的启动准入与 stdin 寿命绑定。</summary>
/// <remarks>
/// <para>
/// 上游 <c>packages/bundle/acp-app/src/index.ts</c> 只有两件事：零选项命令被接受后发布
/// <c>acpAppStartup</c>，并让 stdin EOF 在启动就绪之后请求退出；帮助与用法错误既不发布
/// 服务，也不碰 stdin。本文件把这三件事拆成「纯判定 + 插件副作用」两半：CLI 早分派只用
/// 纯判定把帮助/错误挡在 profile 启动之前，真正的 profile 树插件才做副作用。
/// </para>
/// <para>
/// <b>⚠️ 这还不是 ACP 传输入口。</b> 本片只决定「这次调用是否被 acp-app 接受」，
/// 不构造 <c>AcpProcessHost</c>、不占用真 stdio；接受之后的桥接仍由后续切片负责。
/// </para>
/// </remarks>
public static class AcpAppStartup
{
    /// <summary>插件名（上游 <c>name</c>）。</summary>
    public const string PluginName = "acp-app-startup";

    /// <summary>ACP 桥等待的就绪服务名（上游 <c>ACP_APP_STARTUP_SERVICE</c>）。</summary>
    public const string ServiceName = "acpAppStartup";

    /// <summary>stdin 寿命绑定的 effect 标签（上游 <c>'acp-app.stdin'</c>）。</summary>
    public const string StdinEffectLabel = "acp-app.stdin";

    /// <summary>应用命令名（上游 <c>.name('dsh --profile acp')</c>）。</summary>
    public const string CommandName = "dsh --profile acp";

    /// <summary>帮助文本；末尾单行换行照上游 commander 的写法。</summary>
    public const string HelpText =
        "Usage: dsh --profile acp [options]\n\n"
        + "Serve automation clients over Agent Client Protocol stdio.\n\n"
        + "Options:\n"
        + "  -h, --help  show this help\n\n"
        + "Example:\n"
        + "  dsh --profile acp     serve ACP until the client disconnects\n";

    /// <summary>插件声明；依赖只写 <c>cmdlineArgs</c>，与上游 <c>inject</c> 一致。</summary>
    public static Plugin Plugin { get; } = new(
        Apply,
        PluginName,
        new Dictionary<string, object?>(StringComparer.Ordinal) { ["cmdlineArgs"] = null });

    /// <summary>上游 <c>apply(ctx)</c>：解析内层参数，接受时发布就绪并绑定 stdin EOF。</summary>
    public static Effect Apply(Context ctx, object? config)
    {
        ArgumentNullException.ThrowIfNull(ctx);

        Cmdline.Parse(ctx, new AcpAppProgram(ctx));
        return Effect.None.Instance;
    }

    /// <summary>解析结果的纯描述；终端路径带好文本与退出码，调用方自己决定写到哪。</summary>
    /// <param name="Accepted">是否为零选项调用（只有这一档允许发布就绪）。</param>
    /// <param name="ExitCode">终端路径的退出码；接受档恒为 0。</param>
    /// <param name="Text">帮助或错误文本；接受档为空。</param>
    /// <param name="IsError">文本该写 stderr 而不是 stdout。</param>
    public sealed record Decision(
        bool Accepted,
        int ExitCode,
        string Text,
        bool IsError);

    /// <summary>零选项命令的纯判定：帮助优先，空参数接受，其余按未知选项拒绝。</summary>
    /// <remarks>
    /// <b>帮助优先于其它 token。</b> 上游 commander 的 <c>-h/--help</c> 是终端选项；
    /// 把「只有一个参数」当成帮助条件会让 <c>--help --bogus</c> 掉到错误分支，
    /// 于是用户明明只是问帮助却拿到退出码 1。
    /// </remarks>
    public static Decision Decide(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);

        if (args.Any(static arg => arg is "-h" or "--help"))
        {
            return new Decision(false, 0, HelpText, false);
        }

        if (args.Count == 0)
        {
            return new Decision(true, 0, string.Empty, false);
        }

        return new Decision(
            false,
            1,
            $"error: unknown option '{args[0]}'\n",
            true);
    }

    /// <summary>终端后写出的那一格 writer；CLI 与插件共用，避免两处文案分叉。</summary>
    public static TextWriter WriterOf(Decision decision) =>
        decision.IsError ? CmdlineInternals.Error : CmdlineInternals.Out;

    private sealed class AcpAppProgram(Context ctx) : IAppProgram
    {
        public string Name => CommandName;

        public bool HasAction => true;

        public void Parse(IReadOnlyList<string> args)
        {
            var decision = Decide(args);
            if (!decision.Accepted)
            {
                WriterOf(decision).Write(decision.Text);
                throw new AppExitRequestedException(decision.ExitCode);
            }

            // ⚠️ 顺序照抄上游：先绑寿命，再发布就绪。反过来的话，一个已经结束的 stdin
            //    会在服务发布之前就被别的行看见，桥可能先收到「可以开始」再收到 EOF。
            Cmdline.ExitOnStdinEnd(ctx, StdinEffectLabel);
            _ = ctx.Provide(ServiceName, new AcpAppStartupAccepted(true));
        }
    }
}

/// <summary>就绪服务的载荷（上游对象字面量 <c>{ accepted: true }</c>）。</summary>
public sealed record AcpAppStartupAccepted(bool Accepted);
