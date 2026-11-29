namespace Dsh.Cli;

/// <summary>
/// 上游 <c>apps/cli/src/args.ts</c> 的 <c>DshInvocation</c>：一条命令行被解析成的**结论**。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 它是判别式联合，不是"一个带一堆可空字段的对象"。</b> 上游用
/// <c>mode</c> 做判别式，四档各自的字段集合不同：<c>dump-config</c> 有
/// <c>defaultOnly</c>、<c>plugin</c> 有 <c>args</c> 但没有 <c>patches</c>。
/// 本仓用抽象 record ＋ 四个 sealed 派生表达同一件事 —— 于是「取了一个这档没有的字段」
/// 是**编译期**不可能，而不是运行时 `undefined`。
/// </para>
/// <para>
/// <b>⚠️ 一次解析只产出一个结论，不从外部补默认值。</b> 上游 <c>resolveBoot</c> 返回的
/// 对象里，<c>patches</c> 在没给 <c>--patch</c> 时是
/// <c>options.patch ?? []</c> 的**新数组**；本仓同样保证非空集合类型永远是实列
/// （<see cref="IReadOnlyList{T}"/>），调用方不必再判 null。
/// </para>
/// <para>
/// <b>⚠️ <c>fromDefaultProfile</c> 的三态。</b> 上游是
/// <c>fromDefaultProfile?: string | undefined</c>：缺省是 <see langword="undefined"/>，
/// 显式 `<c>--from-default-profile </c>`（空串）是**用法错误**而不是"没给"。
/// 本仓用 <see langword="null"/> 表示缺省，空串在解析期就被拒 —— 两者不会混成一种。
/// </para>
/// </remarks>
public abstract record DshInvocation
{
    /// <summary>启动一个 profile，并把内层参数原样交给它的应用。</summary>
    /// <param name="Profile">要启动的 profile 名（上游 <c>profile</c>）。</param>
    /// <param name="FromDefaultProfile">用这个出厂模板整份替换该 profile；<see langword="null"/> 表示不动它。</param>
    /// <param name="Patches"><c>--patch</c> 覆盖层路径，按 argv 顺序。</param>
    /// <param name="Args">launcher 自己的旗标之后的一切，逐字交给被启动的应用。</param>
    public sealed record ProfileInvocation(
        string Profile,
        string? FromDefaultProfile,
        IReadOnlyList<string> Patches,
        IReadOnlyList<string> Args) : DshInvocation;

    /// <summary>
    /// 在 profile 目录里把剩余参数逐字转给 pnpm（`N032`）。
    /// </summary>
    /// <param name="Profile">要管理的 profile；<c>desktop</c> 是大小写折叠后的保留名。</param>
    /// <param name="Args">转发给 pnpm 的参数，逐字保留（含 <c>--help</c>／<c>--profile</c> 这类同名旗标）。</param>
    public sealed record PluginInvocation(string Profile, IReadOnlyList<string> Args) : DshInvocation;

    /// <summary>打印组合后的 profile 树并退出，不启动。</summary>
    /// <param name="Profile">要装载的 profile 名。</param>
    /// <param name="FromDefaultProfile">出厂模板替换；<see langword="null"/> 表示不动它。</param>
    /// <param name="DefaultOnly">
    /// 只打 bundle 层：省略 profile 的用户层、home 层与 <c>--patch</c> 覆盖层，
    /// <b>也不读它们的文件</b>（上游 <c>--dump-default-config</c>）。
    /// </param>
    /// <param name="Patches"><c>--patch</c> 覆盖层路径，按 argv 顺序。</param>
    public sealed record DumpConfigInvocation(
        string Profile,
        string? FromDefaultProfile,
        bool DefaultOnly,
        IReadOnlyList<string> Patches) : DshInvocation;

    /// <summary>打印 profile 条目与补丁的 JSON Schema，不挂载树。</summary>
    /// <param name="Profile">要装载的 profile 名。</param>
    /// <param name="FromDefaultProfile">出厂模板替换；<see langword="null"/> 表示不动它。</param>
    /// <param name="Patches"><c>--patch</c> 覆盖层路径，按 argv 顺序。</param>
    public sealed record DumpConfigSchemaInvocation(
        string Profile,
        string? FromDefaultProfile,
        IReadOnlyList<string> Patches) : DshInvocation;
}
