namespace Dsh.Fs.Sandbox;

using Dsh.Cordis;
using Dsh.Fs.Local;
using Dsh.Infra;
using Dsh.Sandbox;
using Dsh.Session;

using Mode = Dsh.Session.SandboxMode;

/// <summary>
/// 沙箱版文件系统后端（上游 <c>packages/fs/fs-sandbox/src/index.ts</c>，147 行）。
/// </summary>
/// <remarks>
/// <para>
/// <b>它继承 <see cref="LocalFileSystem"/>，只加一层逐次策略围栏。</b> 上游注释：文本存储的全部机制
/// ——resolve、stat、读/流、列目录、原子写、读-匹配-写的临界区——**逐字继承本地实现**；
/// 本类只在两个变更方法上加"这一次调用的策略"检查。<b>读一律放行</b>：三个模式都允许读。
/// </para>
/// <para>
/// <b>装卸方式就是"换一个后端"</b>：加载本类（而不是 <c>fs-local</c>）＋ 一个策略服务，
/// 就是全部替换；面向模型的工具一行不动。
/// </para>
/// <para>
/// <b>围栏是可信代码里对"模型控制的路径"的策略检查，不是内核边界。</b> 剩下的 TOCTOU
/// （祖先符号链接在"重算包含"与真正 syscall 之间被换掉）由"委托前立刻重新解析、并把**那个新目标**
/// 交给写入"收窄——检查过的身份就是被写的身份，不出现"在这里查、在那里写"。
/// </para>
/// </remarks>
public sealed class SandboxedFileSystem : LocalFileSystem
{
    /// <summary>策略服务在服务表里的名字（上游 <c>static inject = ['sandboxPolicy']</c>）。</summary>
    public const string PolicyServiceName = "sandboxPolicy";

    /// <summary>插件的装载声明。</summary>
    public static new readonly Plugin Plugin = new(
        static (ctx, config) =>
        {
            _ = new SandboxedFileSystem(ctx, config as LocalFileSystemConfig);
            return Effect.None.Instance;
        },
        PluginName);

    /// <summary>插件名（上游的包名）。</summary>
    public new const string PluginName = "fs-sandbox";

    private readonly ISandboxPolicyResolver _policy;
    private readonly Mode _defaultMode;

    /// <summary>装载一个沙箱后端。</summary>
    /// <param name="ctx">装载上下文；<b>必须已经装载了策略服务</b>。</param>
    /// <param name="config">本地后端的配置（原样复用）；<see langword="null"/> 表示全用默认。</param>
    /// <exception cref="InvalidOperationException">没有 <c>sandboxPolicy</c> 服务。</exception>
    /// <remarks>
    /// <b>缺策略服务时 fail-loud，不退化成一个不围栏的本地后端。</b> 一个"忘了装策略"的部署
    /// 如果不报错，就会得到一个**看起来是沙箱、实际不设限**的后端——那比根本没有沙箱糟得多。
    /// </remarks>
    public SandboxedFileSystem(Context ctx, LocalFileSystemConfig? config = null)
        : base(ctx, config ?? new LocalFileSystemConfig())
    {
        _policy = ctx.Get<ISandboxPolicyResolver>(PolicyServiceName)
            ?? throw new InvalidOperationException(
                "fs-sandbox requires the sandboxPolicy service; load Dsh.Sandbox.Policy first");
        _defaultMode = _policy.DefaultMode;
    }

    /// <summary>部署默认模式——工具层读它来如实宣告升级字段。</summary>
    /// <remarks>
    /// <b>它必须报"有约束"，不能报 <see langword="null"/>。</b> 基类与裸本地后端报
    /// <see langword="null"/> 表示"我从不设限"；沙箱后端要是也报那个，工具层就不会提供
    /// 升级字段——于是"被拒之后能不能申请放宽"这条路根本不存在。
    /// </remarks>
    public override Mode? SandboxMode => _defaultMode;

    /// <inheritdoc />
    /// <exception cref="FsError">被策略拒绝（<c>FS_SANDBOX_DENIED</c>）。</exception>
    public override async Task<FsWriteOutcome> WriteTextAsync(
        FsTarget target,
        string content,
        FsWriteIntent? expected = null,
        AbortSignal? signal = null,
        SandboxExecutionPolicy? sandboxPolicy = null)
    {
        var checkedTarget = await CheckedTargetAsync(target, sandboxPolicy).ConfigureAwait(false);
        return await base.WriteTextAsync(checkedTarget, content, expected, signal, sandboxPolicy)
            .ConfigureAwait(false);
    }

    /// <inheritdoc />
    /// <exception cref="FsError">被策略拒绝（<c>FS_SANDBOX_DENIED</c>）。</exception>
    public override async Task<FsEditOutcome> EditTextAsync(
        FsTarget target,
        FsEditRequest edit,
        FsVersionGuard? expected = null,
        AbortSignal? signal = null,
        SandboxExecutionPolicy? sandboxPolicy = null)
    {
        var checkedTarget = await CheckedTargetAsync(target, sandboxPolicy).ConfigureAwait(false);
        return await base.EditTextAsync(checkedTarget, edit, expected, signal, sandboxPolicy)
            .ConfigureAwait(false);
    }

    /// <summary>按逐次策略检查目标，并返回**真正要写的那一个**。</summary>
    /// <param name="target">调用方解析出来的目标。</param>
    /// <param name="sandboxPolicy">逐次策略；<see langword="null"/> 表示用部署默认。</param>
    /// <returns>通过检查的目标——<c>workspace-write</c> 下是**刚刚重算过的**那个。</returns>
    /// <exception cref="FsError">拒绝（<c>FS_SANDBOX_DENIED</c>）。</exception>
    /// <remarks>
    /// <para>
    /// <b>三种模式三条路，顺序不可换。</b> <c>danger-full-access</c> 直接返回调用方的目标
    /// （不重解析：放行时多一次解析只会制造失败机会）；<c>read-only</c> 直接拒（不用算根）；
    /// <c>workspace-write</c> 才重解析、算包含、并把**新目标**交出去。
    /// </para>
    /// <para>
    /// <b>为什么 <c>workspace-write</c> 要重新解析而不是用调用方给的目标。</b> 工具层解析出 target
    /// 到这一刻之间，路径上任何一段都可能被换成指向别处的链接。用旧目标做判定、再用旧目标去写，
    /// 就是"在这里查、在那里写"；重解析之后**检查过的身份就是被写的身份**。
    /// </para>
    /// </remarks>
    private async Task<FsTarget> CheckedTargetAsync(FsTarget target, SandboxExecutionPolicy? sandboxPolicy)
    {
        ArgumentNullException.ThrowIfNull(target);

        var policy = sandboxPolicy ?? _policy.Resolve();

        switch (policy.Mode)
        {
            case Mode.DangerFullAccess:
                return target;

            case Mode.ReadOnly:
                throw Denied(target, policy.Mode);

            case Mode.WorkspaceWrite:
                var fresh = await ResolveAsync(target.DisplayPath).ConfigureAwait(false);
                foreach (var root in SandboxWritableRoots.WritableRoots(policy))
                {
                    if (PathContainment.IsPathUnder(fresh.TargetKey.Value, root))
                    {
                        return fresh;
                    }
                }

                throw Denied(target, policy.Mode);

            default:
                throw new InvalidOperationException($"fs-sandbox: unknown sandbox mode {policy.Mode}");
        }
    }

    /// <summary>造一条结构化拒绝（工具层按码映射成模型可见的 <c>[sandbox: …]</c> 标记）。</summary>
    /// <param name="target">被拒的目标。</param>
    /// <param name="mode">拒绝时的模式。</param>
    /// <returns>要抛出的错误。</returns>
    private static FsError Denied(FsTarget target, Mode mode) => new(
        $"cannot write \"{target.DisplayPath}\": file access denied under "
        + (mode == Mode.ReadOnly ? "read-only" : "workspace-write") + " mode",
        "FS_SANDBOX_DENIED");
}
