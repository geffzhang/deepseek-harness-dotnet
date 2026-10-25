namespace Dsh.Loader;

/// <summary>
/// 一组隔离标签（上游 <c>Realm</c>）：服务名 → 标签对象。
/// </summary>
/// <remarks>
/// <para>
/// <b>它不是服务表，是"标签表"。</b> 真正的实现存在 reflect 的 store 里，键就是这里的标签对象。
/// 分开的理由：同一个服务名在不同作用域下要有不同实现，而"哪个作用域"这件事必须有个身份，
/// 标签就是那个身份。<see cref="Access"/> 每次给同一个名字返回<b>同一个</b>标签，
/// 于是两处 <c>entry.Ctx.Provide("x", ...)</c> 才有可能落到同一个槽上。
/// </para>
/// <para>
/// <b><c>create: false</c> 时也返回一个标签，只是不记住它。</b> 这一点照抄上游，因为它有一个
/// 正确的后果：查不到时返回的是一次性标签，用它去 store 里查永远查不到任何实现——
/// 于是"这个作用域没有这个名字"与"这个名字的实现是空"不会混为一谈。
/// </para>
/// </remarks>
public abstract class Realm
{
    private readonly Dictionary<string, object> _store = new(StringComparer.Ordinal);

    /// <summary>标签名后缀（只用于诊断：<c>#entryId</c> 或 <c>@label</c>）。</summary>
    public abstract string Suffix { get; }

    /// <summary>本 realm 里已分配的标签数。</summary>
    public int Size => _store.Count;

    /// <summary>取（或分配）一个服务名的标签。</summary>
    /// <param name="key">服务名。</param>
    /// <param name="create">是否把新标签记下来。</param>
    /// <returns>标签。</returns>
    public object Access(string key, bool create)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);

        if (_store.TryGetValue(key, out var tag))
        {
            return tag;
        }

        tag = new object();
        if (create)
        {
            _store[key] = tag;
        }

        return tag;
    }

    /// <summary>回收一个服务名的标签（之后 <see cref="Access"/> 会给新的）。</summary>
    /// <param name="key">服务名。</param>
    public void Delete(string key) => _store.Remove(key);

    /// <inheritdoc />
    public override string ToString() => GetType().Name + Suffix;
}

/// <summary>
/// 某个节点独有的隔离域（上游 <c>LocalRealm</c>）。
/// </summary>
/// <remarks>
/// 对应配置里的 <c>isolate: { compaction: true }</c>：这一组内部的 <c>compaction</c>
/// 与组外的完全不是一份。作用域随节点走——节点没了，标签自然没人引用。
/// </remarks>
public sealed class LocalRealm : Realm
{
    private readonly Entry _entry;

    /// <summary>为某个节点建一个本地隔离域。</summary>
    /// <param name="entry">节点。</param>
    public LocalRealm(Entry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        _entry = entry;
    }

    /// <inheritdoc />
    public override string Suffix => "#" + _entry.Options.Id;
}

/// <summary>
/// 按名字共享的隔离域（上游 <c>GlobalRealm</c>）。
/// </summary>
/// <remarks>
/// 对应配置里的 <c>isolate: { llm: 'shared' }</c>：所有写了同一个标签的节点看到同一份实现。
/// 它的生命周期比节点长，所以需要显式的回收（见 <see cref="IsolationService"/> 里
/// <c>partial-dispose</c> 那一段）——没有回收的话，反复增删配置会让 realm 表无限增长。
/// </remarks>
public sealed class GlobalRealm : Realm
{
    /// <summary>建一个命名隔离域。</summary>
    /// <param name="label">标签名。</param>
    public GlobalRealm(string label)
    {
        ArgumentException.ThrowIfNullOrEmpty(label);
        Label = label;
    }

    /// <summary>标签名。</summary>
    public string Label { get; }

    /// <inheritdoc />
    public override string Suffix => "@" + Label;
}
