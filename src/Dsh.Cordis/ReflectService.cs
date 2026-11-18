using System.Collections.Concurrent;

namespace Dsh.Cordis;

/// <summary>一个服务实现记录。</summary>
public sealed class ServiceImpl
{
    internal ServiceImpl(string name, Fiber fiber, object? value, Func<Context, bool>? check)
    {
        Name = name;
        Fiber = fiber;
        Value = value;
        Check = check;
    }

    /// <summary>服务名。</summary>
    public string Name { get; }

    /// <summary>提供它的 fiber（决定生命周期）。</summary>
    public Fiber Fiber { get; }

    /// <summary>当前值。</summary>
    public object? Value { get; internal set; }

    /// <summary>可用性判定；为空表示恒可用。</summary>
    /// <remarks>
    /// <b>参数是问话的那个依赖者的上下文。</b> 上游用 traceable proxy 把服务值绑到依赖者的上下文上，
    /// 于是 check 里的 <c>this.ctx</c> 指的就是它；本仓没有 proxy，所以显式传进来。
    /// 少了这个参数，「<c>inject: { loader: { await: true } }</c>」这类"依赖者的要求决定服务可不可用"
    /// 就无从表达——那正是 loader 的 await 语义的全部依据。
    /// </remarks>
    public Func<Context, bool>? Check { get; }
}

/// <summary>上下文属性的种类（决定"能不能被 provide 覆盖"）。</summary>
internal enum PropertyKind
{
    Service,
    Accessor,
}

/// <summary>
/// 服务解析层。
/// </summary>
/// <remarks>
/// <para>
/// <b>每个方法都要求显式传调用方上下文。</b> 这不是啰嗦，是上游一个隐蔽机制的等价物：
/// cordis 的服务实例是<b>共享</b>的（根上一份），但读到它的时候会被包成 traceable proxy，
/// 代理把 <c>.ctx</c> 重绑成<b>读取方</b>的上下文。于是 <c>this.ctx</c> 在服务内部指的是调用方，
/// 而不是服务被创建时的那个上下文。
/// </para>
/// <para>
/// 这个机制决定了隔离作用域能不能工作：<c>child.provide("x")</c> 必须落到 <b>child</b> 的
/// 隔离标签上，而不是根的。C# 没有 proxy，所以把"调用方"写成显式参数——谁调用，谁的作用域生效。
/// </para>
/// <para>
/// <b>存储以隔离标签为键，不以名字为键。</b> 同一个名字在不同作用域里是两份实现；
/// 用标签做键，父子各自独立，撤下时也不必扫全表。
/// </para>
/// </remarks>
public sealed class ReflectService
{
    /// <summary>服务表。</summary>
    /// <remarks>
    /// <b>它必须是并发字典（`C145`）。</b> `Fiber.UpdateState` 会在状态切换时遍历
    /// <see cref="SnapshotStore"/>（`:624` 那段），而另一条状态的 `UpdateState` 可能同时在
    /// `Provide` / `WithdrawAsync` 里增删同一张表——普通 `Dictionary` 在"复制 + 改动"并发时会抛
    /// 或留下损坏的内部结构。测试夹具里 `GetAwaiter().GetResult()` 的阻塞等待让这两条路径
    /// 真的落在不同线程上，所以这不是理论风险。
    /// <para>
    /// <c>ConcurrentDictionary</c> 的 <c>Values</c> 是**某一刻的快照**，遍历它不会看到撕裂的桶数组；
    /// 增删各自原子。**语义不变**：这里从来不需要"读-改-写"序列的原子性（每个操作只碰一个键）。
    /// </para>
    /// </remarks>
    private readonly ConcurrentDictionary<object, ServiceImpl> _store =
        new(ReferenceEqualityComparer.Instance);
    private readonly ConcurrentDictionary<string, PropertyKind> _props = new(StringComparer.Ordinal);

    /// <summary>
    /// 串行化「注册／撤下一个服务」的整条同步路径。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 为什么必须有这把锁。</b> 注册要写四处共享状态：
    /// <c>_props</c>（服务名→种类）、<c>IsolateScope._own</c>（名字→隔离标签）、
    /// <c>_store</c>（标签→实现）、以及 <see cref="Fiber"/> 自己的 <c>StoreMutable</c>
    /// （名字→实现）。前三处已换成并发容器，**但 <c>Fiber.StoreMutable</c> 是普通
    /// <c>Dictionary</c>**；并发注册到同一个 fiber 时它会在 <c>TryInsert</c> 里崩
    /// （实测 300 轮 × 16 并发出现数十次 <c>IndexOutOfRangeException</c>／
    /// <c>Collection was modified</c>）。
    /// </para>
    /// <para>
    /// <b>为什么锁在这里而不是改 <c>Fiber</c> 的容器。</b> <c>StoreOrThrow()</c> 把
    /// <c>Dictionary</c> 暴露在方法签名上、有七个使用点；只为一处并发写去改公开形状，
    /// 代价大于在唯一的写入口加一把锁。锁只覆盖**同步部分**——<c>WithdrawAsync</c>
    /// 要 await 依赖者结算，那把 await 放在锁外。
    /// </para>
    /// </remarks>
    private readonly Lock _registrationLock = new();

    /// <summary>创建服务解析层。全应用一份，按调用方上下文解析作用域。</summary>
    internal ReflectService()
    {
    }

    /// <summary>读一个服务；不需要声明依赖。</summary>
    /// <param name="caller">调用方上下文（决定作用于哪个隔离标签）。</param>
    /// <param name="name">服务名。</param>
    /// <param name="strict">是否只接受已就绪的实现。</param>
    /// <returns>服务值；未提供时为 <see langword="null"/>。</returns>
    public object? Get(Context caller, string name, bool strict = true)
    {
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentException.ThrowIfNullOrEmpty(name);
        return GetImpl(caller, name, strict)?.Value;
    }

    /// <summary>读一个服务并转成指定类型。</summary>
    /// <typeparam name="T">目标类型。</typeparam>
    /// <param name="caller">调用方上下文。</param>
    /// <param name="name">服务名。</param>
    /// <param name="strict">是否只接受已就绪的实现。</param>
    /// <returns>服务值；未提供或类型不符时为 <see langword="null"/>。</returns>
    public T? Get<T>(Context caller, string name, bool strict = true)
        where T : class =>
        Get(caller, name, strict) as T;

    /// <summary>提供一个服务，随提供方 fiber 卸载而撤下。</summary>
    /// <param name="caller">调用方上下文（决定注册到哪个隔离标签）。</param>
    /// <param name="name">服务名。</param>
    /// <param name="value">服务值。</param>
    /// <param name="check">可用性判定；为空表示恒可用。</param>
    /// <returns>撤下服务的句柄。</returns>
    /// <exception cref="InvalidOperationException">名字已被声明为别的种类，或本作用域已有实现。</exception>
    public IEffectHandle Provide(Context caller, string name, object? value, Func<Context, bool>? check = null)
    {
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentException.ThrowIfNullOrEmpty(name);

        return caller.Fiber.Effect(
            () => Register(caller, name, value, check),
            $"ctx.provide({JsonText.Quote(name)})");
    }

    /// <summary>覆盖一个已提供服务的值。</summary>
    /// <param name="caller">调用方上下文。</param>
    /// <param name="name">服务名。</param>
    /// <param name="value">新值。</param>
    /// <exception cref="InvalidOperationException">未提供，或提供者是别的 fiber。</exception>
    public void Set(Context caller, string name, object? value)
    {
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentException.ThrowIfNullOrEmpty(name);

        var key = caller.IsolateMap[name];
        if (key is null || !_store.TryGetValue(key, out var impl))
        {
            throw new InvalidOperationException($"cannot set property \"{name}\" without provide");
        }

        if (!ReferenceEquals(impl.Fiber, caller.Fiber))
        {
            throw new InvalidOperationException($"cannot set property \"{name}\" in multiple fibers");
        }

        impl.Value = value;
    }

    /// <summary>
    /// 重新评估所有依赖了这些服务的 fiber。
    /// </summary>
    /// <param name="caller">发起方上下文（决定过滤的基准作用域）。</param>
    /// <param name="names">发生变化的服务名。</param>
    /// <param name="filter">作用域过滤；默认只通知与 <paramref name="caller"/> 同一隔离标签的 fiber。</param>
    /// <returns>被重新评估的 fiber。</returns>
    /// <remarks>
    /// <b>过滤是隔离作用域唯一真正起作用的地方。</b> 少了它，在子作用域里提供/撤下一个服务
    /// 会唤醒父作用域里同名服务的依赖者，而那两拨人用的根本不是同一个实现。
    /// </remarks>
    public IReadOnlyList<Fiber> Notify(
        Context caller,
        IReadOnlyList<string> names,
        Func<Context, string, bool>? filter = null)
    {
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(names);

        filter ??= (ctx, name) => ReferenceEquals(ctx.IsolateMap[name], caller.IsolateMap[name]);

        var fibers = new List<Fiber>();
        foreach (var runtime in caller.Registry.Values())
        {
            foreach (var fiber in runtime.Fibers)
            {
                var updated = false;
                foreach (var name in names)
                {
                    if (!fiber.Inject.ContainsKey(name))
                    {
                        continue;
                    }

                    if (!filter(fiber.Ctx, name))
                    {
                        continue;
                    }

                    updated = true;
                    fiber.CheckImpl(name);
                }

                if (!updated)
                {
                    continue;
                }

                fiber.Refresh();
                fibers.Add(fiber);
            }
        }

        foreach (var name in names)
        {
            var self = caller.CreateChild(
                caller.Fiber,
                caller.IsolateMap,
                caller.InterceptMap,
                target => filter(target, name));
            caller.Events.Emit(self, "internal/service", name, GetImpl(caller, name, strict: false)?.Value);
        }

        return fibers;
    }

    /// <summary>取实现记录。</summary>
    /// <param name="caller">调用方上下文。</param>
    /// <param name="name">服务名。</param>
    /// <param name="strict">是否只接受已就绪的实现。</param>
    /// <returns>实现记录；不存在时为 <see langword="null"/>。</returns>
    internal ServiceImpl? GetImpl(Context caller, string name, bool strict = true)
    {
        var key = caller.IsolateMap[name];
        if (key is null || !_store.TryGetValue(key, out var impl))
        {
            return null;
        }

        if (strict && impl.Fiber.State != FiberState.Active)
        {
            return null;
        }

        return impl;
    }

    /// <summary>按隔离标签直接取实现记录（不看任何上下文的作用域链）。</summary>
    /// <param name="label">隔离标签。</param>
    /// <returns>实现记录；该标签下没有实现时为 <see langword="null"/>。</returns>
    /// <remarks>
    /// <b>这是上游 <c>reflect.store[symbol]</c> 的直接读取。</b> 它与 <see cref="GetImpl"/> 的区别在于
    /// 前者要一个上下文、沿作用域链算标签，后者手里已经有标签了——loader 改隔离声明时手里拿的正是标签。
    /// </remarks>
    internal ServiceImpl? Find(object label) =>
        label is not null && _store.TryGetValue(label, out var impl) ? impl : null;

    /// <summary>当前所有实现记录的副本（供状态变化时驱动依赖者刷新）。</summary>
    internal IReadOnlyList<ServiceImpl> SnapshotStore() => [.. _store.Values];

    /// <summary>
    /// 把一个实现从旧隔离标签搬到新标签下——<b>仅当它是在 <paramref name="owner"/> 这棵子树里提供的</b>。
    /// </summary>
    /// <param name="from">旧标签。</param>
    /// <param name="to">新标签。</param>
    /// <param name="owner">判断归属的子树根上下文。</param>
    /// <returns>搬动了则为 <see langword="true"/>。</returns>
    /// <remarks>
    /// <para>
    /// <b>这是"改隔离声明不该杀掉服务"的实现。</b> loader 把一个节点的 <c>isolate</c> 从
    /// <c>true</c> 改成某个共享标签（或节点换了 id，本地标签跟着换）时，标签对象变了，
    /// 但实现本身——那个由节点内部插件 <c>provide</c> 出来的对象——完全没必要重建。
    /// 搬过去，订阅者手里的引用继续有效。
    /// </para>
    /// <para>
    /// <b>归属判定必须用"是不是我提供的"。</b> 若实现来自外层作用域（父组提供的），
    /// 那它属于父，不属于我；把它搬到我的新标签下等于<b>从父那里偷走一个服务</b>，
    /// 父的其它订阅者会突然读不到。上游靠一个挂在上下文原型链上的 Symbol 标记做这件事，
    /// 本仓没有原型链，直接用祖先判定——两者回答的是同一个问题。
    /// </para>
    /// <para>
    /// 目标标签已有实现时不搬：那是"两个来源争同一个标签"，让新提供者自己注册并让旧的自然淘汰，
    /// 比静默覆盖更容易观察。
    /// </para>
    /// </remarks>
    internal bool TryMoveIsolated(object from, object to, Context owner)
    {
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(to);
        ArgumentNullException.ThrowIfNull(owner);

        if (ReferenceEquals(from, to))
        {
            return false;
        }

        if (!_store.TryGetValue(from, out var impl) || _store.ContainsKey(to))
        {
            return false;
        }

        if (!IsWithin(impl.Fiber.Ctx, owner))
        {
            return false;
        }

        _ = _store.TryRemove(from, out _);
        _store[to] = impl;
        return true;
    }

    /// <summary>判断 <paramref name="ctx"/> 是不是 <paramref name="ancestor"/> 这棵子树里的（含自己）。</summary>
    /// <param name="ctx">待判定的上下文。</param>
    /// <param name="ancestor">子树根。</param>
    /// <returns>在子树内则为 <see langword="true"/>。</returns>
    internal static bool IsWithin(Context ctx, Context ancestor)
    {
        for (var current = ctx; current is not null; current = current.Parent)
        {
            if (ReferenceEquals(current, ancestor))
            {
                return true;
            }
        }

        return false;
    }

    private Effect Register(Context caller, string name, object? value, Func<Context, bool>? check)
    {
        // ⚠️ 先查后写必须是原子的：并发注册同一个名字时，`TryGetValue` 与 `[name] =`
        // 之间被别的线程插入会让「已声明为别的种类」这条检查失效。
        // `AddOrUpdate` 返回**最终落地的值**，用它判别比「查一次再写」可靠。
        var declared = _props.AddOrUpdate(name, PropertyKind.Service, (_, existing) => existing);
        if (declared != PropertyKind.Service)
        {
            throw new InvalidOperationException($"property \"{name}\" is already declared as {declared}");
        }

        object key;
        lock (_registrationLock)
        {
            caller.Root.IsolateMap.EnsureRootLabel(name);
            key = caller.IsolateMap[name]
                ?? throw new InvalidOperationException($"service \"{name}\" has no isolation label");

            if (_store.TryGetValue(key, out var existing))
            {
                throw new InvalidOperationException(
                    $"service \"{name}\" has been registered at <{existing.Fiber.Name}>");
            }

            var registered = new ServiceImpl(name, caller.Fiber, value, check);
            _store[key] = registered;
            caller.Fiber.StoreOrThrow()[name] = registered;
        }

        if (caller.Fiber.State == FiberState.Active)
        {
            Notify(caller, [name]);
        }

        return new Effect.Disposer(() => new ValueTask(WithdrawAsync(caller, name, key)));
    }

    private async Task WithdrawAsync(Context caller, string name, object key)
    {
        _ = _store.TryRemove(key, out _);
        var fibers = Notify(caller, [name]);

        // 用上游 allSettled 的语义：某个依赖者加载失败不该阻断这里撤下服务，
        // 否则一个坏插件就能让另一个插件永远卸不掉。
        foreach (var fiber in fibers)
        {
            try
            {
                await fiber.AwaitAsync().ConfigureAwait(false);
            }
            catch (Exception error)
            {
                fiber.Ctx.Logger.Error(error);
            }
        }

        // 先确保自己能读到自己，再摘掉快照——否则撤下过程中读自己会拿到 null。
        // ⚠️ `StoreMutable` 是普通 Dictionary，必须与注册共用同一把锁。
        lock (_registrationLock)
        {
            caller.Fiber.StoreMutable?.Remove(name);
        }
    }
}
