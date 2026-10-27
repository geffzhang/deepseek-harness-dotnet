namespace Dsh.Loader;

/// <summary>启动审计要读的那一面：一棵已经稳定的树。</summary>
/// <remarks>
/// <para>
/// 上游的审计函数是鸭子类型地读 <c>ctx.loader.entries()</c> 的（它的 spec 干脆造了一个假
/// context 传进去），所以这里也做成接口而不是直接要 <see cref="EntryTree"/>：
/// 审计的判据要能造出"fiber 状态 0 / 3 / 4 ＋ 具体一个失败"的输入，而真树里那三种状态
/// 每一种都要一个会失败/会等服务的插件才造得出来。
/// </para>
/// <para>
/// <b>但实现方只有真对象一个</b>（<see cref="Entry"/> 与 <see cref="EntryTree"/>）：
/// 曾经考虑过再套一层"投影"，那样投影本身就成了被测层——投影错了，判据照样绿。
/// </para>
/// </remarks>
public interface IActivationAuditSource
{
    /// <summary>按树的声明顺序枚举每一行。</summary>
    IEnumerable<IActivationAuditEntry> AuditEntries();
}

/// <summary>审计眼里的一个条目：只有它会读的七个成员。</summary>
/// <remarks>
/// <c>FiberState</c> 是**数值**而不是 <c>Dsh.Cordis.FiberState</c>：上游把状态值直接嵌进
/// 用户可见的那句话（<c>fiber state 1</c>），而 Cordis 的 const enum 在运行时没有对象可 import，
/// 上游自己也是抄的数值（<c>index.ts:939-942</c>）。数值与 <c>FiberState</c> 逐位一致。
/// </remarks>
public interface IActivationAuditEntry
{
    /// <summary>条目 id（已解析过的那个）。</summary>
    string Id { get; }

    /// <summary>模块名（<c>EntryOptions.Name</c>）。</summary>
    string Module { get; }

    /// <summary>是否被禁用。**取值本身可能抛**（禁用表达式求值失败）。</summary>
    bool Disabled { get; }

    /// <summary>是否已经挂上 fiber。</summary>
    bool HasFiber { get; }

    /// <summary>fiber 状态的原值；没有 fiber 时行为未定义（先看 <see cref="HasFiber"/>）。</summary>
    int FiberState { get; }

    /// <summary>fiber 声明的依赖（键是服务名）。没有 fiber 时为空。</summary>
    IReadOnlyDictionary<string, object?> Inject { get; }

    /// <summary>取一个已声明的服务；没有则 <see langword="null"/>。</summary>
    object? GetService(string name);

    /// <summary>等这个 fiber 稳定下来；启动失败时抛出那次失败。</summary>
    Task AwaitAsync();

    /// <summary>重新解析这个模块；解析不到时抛。</summary>
    Task ImportAsync();
}

/// <summary>把真树与真条目接成审计输入。</summary>
public static class ActivationAudit
{
    /// <summary>把一棵树当成审计源。</summary>
    /// <returns>
    /// 一个**有身份**的投影器：同一个 <see cref="Entry"/> 在它里面永远对应同一个审计条目
    /// （见 <see cref="TreeAuditSource.For"/>）。
    /// </returns>
    public static TreeAuditSource AsAuditSource(this EntryTree tree) => new(tree);
}

/// <summary>树 → 审计源。</summary>
/// <remarks>
/// <para>
/// <b>投影必须按条目缓存，不能每次现造。</b> 审计里有一处判"这一行是不是承载根配置的那个
/// Include"，用的是**引用相等**（id 不能拿来判：组内子行与顶层行可以撞 id）。
/// 如果每次枚举都 <c>new EntryAudit(entry)</c>，那么调用方手里的那个投影与枚举出来的那个
/// 必然不是同一个对象，于是那条判据**恒为假**——被 <c>bootstrapInclude</c> 标成必需的行
/// 会静静地退化成"可选"。
/// </para>
/// <para>
/// 这个坑在假源上测不出来：夹具是把同一个假条目既放进源又当参数传的，引用自然相同。
/// 只有真树能暴露它，所以守它的是 <c>Dsh.Loader.Tests</c> 里那条真树判据。
/// </para>
/// </remarks>
public sealed class TreeAuditSource(EntryTree tree) : IActivationAuditSource
{
    private readonly Dictionary<Entry, EntryAudit> _projections = [];

    /// <inheritdoc />
    public IEnumerable<IActivationAuditEntry> AuditEntries() => tree.Entries().Select(For);

    /// <summary>取某个条目的审计投影。</summary>
    /// <param name="entry">树里的一个条目。</param>
    /// <returns>它的投影；<b>同一个条目永远返回同一个实例</b>。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="entry"/> 为 <see langword="null"/>。</exception>
    public IActivationAuditEntry For(Entry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        if (!_projections.TryGetValue(entry, out var projection))
        {
            _projections[entry] = projection = new EntryAudit(entry);
        }

        return projection;
    }
}

/// <summary>真条目 → 审计条目。每一行都是一句转发，没有判断。</summary>
internal sealed class EntryAudit(Entry entry) : IActivationAuditEntry
{
    /// <inheritdoc />
    public string Id => entry.Id;

    /// <inheritdoc />
    public string Module => entry.Options.Name;

    /// <inheritdoc />
    public bool Disabled => entry.Disabled;

    /// <inheritdoc />
    public bool HasFiber => entry.Fiber is not null;

    /// <inheritdoc />
    public int FiberState => (int)(entry.Fiber?.State ?? Dsh.Cordis.FiberState.Disposed);

    /// <inheritdoc />
    public IReadOnlyDictionary<string, object?> Inject =>
        entry.Fiber?.Inject ?? EmptyInject;

    private static readonly Dictionary<string, object?> EmptyInject = [];

    /// <inheritdoc />
    public object? GetService(string name) => entry.Fiber?.Ctx.GetService(name, strict: false);

    /// <inheritdoc />
    public Task AwaitAsync() => entry.Fiber is { } fiber ? fiber.AwaitAsync() : Task.CompletedTask;

    /// <inheritdoc />
    /// <remarks>
    /// 上游这里调 <c>entry.parent.tree.import(name)</c>，目的是拿"现在再导入一次会报的那个错"：
    /// Node 对失败过的模块会把缓存里那次拒绝**原样再抛**。本仓换成重新解析一次声明，
    /// 语义是"这个模块名现在还解析得到吗"——**没有"同一个错误实例"的保证**（见 <c>C196</c> 的补记）。
    /// </remarks>
    public async Task ImportAsync() => await entry.Tree.Plugins.ResolveAsync(entry.Options.Name).ConfigureAwait(false);
}
