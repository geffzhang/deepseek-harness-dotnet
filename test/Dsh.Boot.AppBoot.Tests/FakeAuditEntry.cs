namespace Dsh.Boot.AppBoot.Tests;

using Dsh.Loader;

/// <summary>审计用的假条目：只实现审计会读的那七个成员。</summary>
/// <remarks>
/// 上游 spec 里就是一个鸭子类型的假条目（<c>FakeEntry</c> ＋ <c>fiber(state, error, inject, services)</c>）。
/// <b>这不是"假扮机制"</b>：真实现只有一个（<see cref="Dsh.Loader.ActivationAudit.AsAuditSource"/>），
/// 而审计要判的是"状态 0/3/4 各怎么处置"，真树里每种状态都要一个会失败或会等服务才造得出来。
/// 真实现的转发由 <c>Dsh.Loader.Tests</c> 那几条真树判据守着。
/// </remarks>
internal sealed class FakeAuditEntry : IActivationAuditEntry
{
    public string Id { get; set; } = string.Empty;

    public string Module { get; set; } = string.Empty;

    /// <summary>禁用判定的取值；设成抛的委托就是"禁用表达式求值失败"。</summary>
    public Func<bool> DisabledOf { get; set; } = () => false;

    /// <summary>fiber 状态；<see langword="null"/> 表示根本没有 fiber。</summary>
    public int? State { get; set; }

    public Dictionary<string, object?> InjectMap { get; } = [];

    /// <summary>已经提供的服务名。</summary>
    public HashSet<string> Services { get; } = [];

    /// <summary><see cref="AwaitAsync"/> 抛的那个失败。</summary>
    public Exception? Failure { get; set; }

    /// <summary><see cref="ImportAsync"/> 抛的那个失败；<see langword="null"/> 表示解析得到。</summary>
    public Exception? ImportFailure { get; set; }

    public bool Disabled => DisabledOf();

    public bool HasFiber => State is not null;

    public int FiberState => State ?? 4;

    public IReadOnlyDictionary<string, object?> Inject => InjectMap;

    public object? GetService(string name) => Services.Contains(name) ? new object() : null;

    public Task AwaitAsync() => Failure is null ? Task.CompletedTask : Task.FromException(Failure);

    public Task ImportAsync() => ImportFailure is null ? Task.CompletedTask : Task.FromException(ImportFailure);
}

/// <summary>一列假条目组成的审计源。</summary>
internal sealed class FakeAuditSource(params IActivationAuditEntry[] entries) : IActivationAuditSource
{
    public List<IActivationAuditEntry> Rows { get; } = [.. entries];

    public IEnumerable<IActivationAuditEntry> AuditEntries() => Rows;
}
