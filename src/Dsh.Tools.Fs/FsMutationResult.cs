namespace Dsh.Tools.Fs;

using Dsh.Tools;

using Dsh.Cordis;
using Dsh.Fs;

/// <summary>
/// 文件变更成功之后的两件事：记一次权威观测，并把规范路径交回去
/// （上游 <c>tool-fs/src/mutation-result.ts</c>，21 行）。
/// </summary>
/// <remarks>
/// <para>
/// <b>这是工具层第一次真的发出 <c>fs/observed</c>。</b> §662 的观测策略一直在等这一格：
/// 它按 <c>(owner, targetKey)</c> 记下"谁在什么时候看到过哪个版本"，而 <c>fs/write-intent</c>／
/// <c>fs/edit-intent</c> 的两个决定全靠这份记录。**没有发出方，那套策略永远不会被触发**——
/// 它的 24 条判据全在直接驱动事件，没有一条经过工具层。
/// </para>
/// <para>
/// <b>观测里带的是"写完之后"的版本，不是写之前的。</b> 上游注释：*"Record the new file version"*。
/// 带旧版本的后果很具体：一次"创建之后紧跟一次编辑"会在编辑那一步被判过期，
/// 而用户看到的是"我刚写的文件不让改"。
/// </para>
/// <para>
/// <b>⚠️ 形状差（`C392`）：上游返回 <c>Omit&lt;T, 'version'&gt; &amp; { path }</c>，本仓只返回路径。</b>
/// C# 的静态类型没有"从记录里去掉一个字段"这种构造；而在这里造一个匿名包裹又会逼每个调用方
/// 再拆一次。于是本方法只做"记账 ＋ 给路径"，把结果字段的合并留给调用方自己的结果记录——
/// 那本来就该由它决定（工具的返回形状不属于这条接缝）。
/// </para>
/// </remarks>
public static class FsMutationResult
{
    /// <summary>记一次"目标在场"的权威观测，并返回它的规范路径。</summary>
    /// <param name="ctx">文件系统与观测事件的主人。</param>
    /// <param name="target">刚刚被改的那个目标。</param>
    /// <param name="version">**写完之后**的版本。</param>
    /// <param name="exec">发起这次调用的工具执行（事件里的 actor）。</param>
    /// <param name="actor">
    /// 覆盖 actor；<see langword="null"/> 表示就用 <paramref name="exec"/> 本身。
    /// **本仓需要它**：上游靠结构化类型让 <c>exec</c> 直接当 actor（策略插件读
    /// <c>exec.agent.session</c>），而 C# 要显式实现接口——见 `C393`。
    /// </param>
    /// <returns>目标的规范路径（上游 <c>ctx.fs.processPath(target)</c>）。</returns>
    /// <exception cref="ArgumentNullException">任一必需参数为 <see langword="null"/>。</exception>
    /// <exception cref="InvalidOperationException"><c>fs</c> 服务不在场。</exception>
    /// <remarks>
    /// <b>actor 原样传 <paramref name="exec"/>。</b> 观测策略只把它当不透明身份
    /// （`C389`：本仓用 `IFsObservationActor` 窄化），
    /// 工具层因此不需要知道"策略怎么从它身上取会话"。
    /// </remarks>
    public static string ObserveAndPath(
        Context ctx,
        FsTarget target,
        FsVersion version,
        ToolExecution exec,
        object? actor = null)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(exec);

        var fileSystem = ctx.Get<FileSystem>(FileSystem.ServiceName)
            ?? throw new InvalidOperationException("the fs service is not mounted");

        ctx.Emit(FsEvents.Observed, target, new FsObservation.Present(version), actor ?? exec);
        return fileSystem.ProcessPath(target);
    }
}
