using EffectType = Dsh.Cordis.Effect;

namespace Dsh.Cordis;

using System.Runtime.ExceptionServices;

/// <summary>可被 fiber 统一销毁的一个条目。</summary>
internal interface IDisposalSlot : IAsyncDisposable;

/// <summary>只有一个清理动作的槽位（插件体直接返回一个清理函数时用它）。</summary>
internal sealed class DisposerSlot(DisposableFn dispose) : IDisposalSlot
{
    public ValueTask DisposeAsync() => dispose();
}

/// <summary>
/// 一个插件运行时实例。
/// </summary>
/// <remarks>
/// <para>
/// 它承担三件事：<b>依赖就绪判定</b>（inject 全部就绪才加载）、<b>生命周期状态机</b>、
/// <b>清理责任的归属</b>（所有 effect 都挂在它身上，卸载时统一回收）。
/// </para>
/// <para>
/// <b>非线程安全。</b> 状态迁移由 <see cref="Inertia"/> 串起来，但没有锁。
/// 这与上游一致（Node 单线程）；C# 里要真并发，调用方必须自己串行化。
/// 加锁会改变 <c>emit</c> 的同步语义（监听器里重入会死锁），代价比约束调用方更大。
/// </para>
/// </remarks>
public sealed class Fiber
{
    /// <summary>epoch 的"未激活"哨兵值。与上游同名同义。</summary>
    private const string EpochInactive = "__INACTIVE__";

    private readonly DisposableList<IDisposalSlot> _disposables = new();
    private readonly Dictionary<string, ServiceImpl> _store = new(StringComparer.Ordinal);
    private Runner _runner;
    private IEffectHandle? _disposeHandle;
    private Exception? _error;

    /// <summary>创建 fiber。插件作者一般通过 <see cref="RegistryService.Plugin"/> 间接得到它。</summary>
    /// <param name="parent">加载它的上下文。</param>
    /// <param name="config">原始配置（每次激活前重新解析）。</param>
    /// <param name="inject">依赖声明：服务名 → 拦截配置（可为 <see langword="null"/>）。</param>
    /// <param name="runtime">共享的插件运行时记录；根 fiber 传 <see langword="null"/>。</param>
    internal Fiber(
        Context parent,
        object? config,
        IReadOnlyDictionary<string, object?> inject,
        PluginRuntime? runtime)
    {
        Parent = parent;
        RawConfig = config;
        _injectMutable = new Dictionary<string, object?>(inject, StringComparer.Ordinal);
        Runtime = runtime;

        if (runtime is null)
        {
            // 根 fiber：它就是应用本身。没有插件体、没有依赖、不能卸载。
            Uid = 0;
            Ctx = parent;
            State = FiberState.Active;
            StoreMutable = new Dictionary<string, ServiceImpl>(StringComparer.Ordinal);
            _runner = new Runner(string.Empty, () => EffectType.None.Instance);
            return;
        }

        Uid = parent.Registry.Counter;

        var intercept = inject.Count == 0
            ? parent.InterceptMap
            : parent.InterceptMap.Merged(inject.Where(entry => entry.Value is not null));
        Ctx = parent.CreateChild(this, parent.IsolateMap, intercept, filter: null);

        _runner = new Runner(EpochInactive, () => runtime.Callback(Ctx, Config));

        _disposeHandle = parent.Fiber.Effect(
            () =>
            {
                var removeSelf = runtime.Fibers.Push(this);
                return new EffectType.Disposer(() => new ValueTask(TeardownAsync(removeSelf)));
            },
            "ctx.plugin()");

        try
        {
            // 先把"自己出现了"这件事说出去：观察者可能同步地销毁自己或父级，
            // 所以这条通知必须在 disposer 已完全就位之后才发。
            Ctx.Events.Emit(null, "internal/plugin", this);
        }
        catch (Exception)
        {
            // 发布失败：disposer 负责把本 fiber 从父级与 runtime 里摘掉，然后原样抛出。
            _ = DisposeQuietlyAsync();
            throw;
        }

        // 保留首帧通知里的 PENDING 视图；依赖解析放在发布之后，
        // 因为观察者可能在这条通知里往 inject 上追加声明。
        if (Uid is not null && parent.Fiber.State != FiberState.Unloading)
        {
            foreach (var name in inject.Keys)
            {
                CheckImpl(name);
            }

            Refresh();
        }
    }

    /// <summary>registry 内唯一编号；根 fiber 为 0，销毁后为 <see langword="null"/>。</summary>
    public int? Uid { get; private set; }

    /// <summary>本 fiber 的插件运行所在的上下文。</summary>
    public Context Ctx { get; }

    /// <summary>加载本 fiber 的上下文。</summary>
    public Context Parent { get; }

    /// <summary>解析后的配置。</summary>
    public object? Config { get; private set; }

    /// <summary>原始配置；每次激活前重新解析。</summary>
    public object? RawConfig { get; private set; }

    /// <summary>当前生命周期的状态。</summary>
    public FiberState State { get; private set; } = FiberState.Pending;

    /// <summary>依赖声明：服务名 → 拦截配置。</summary>
    /// <remarks>
    /// <b>底层是可变的。</b> 配置行上的 <c>inject</c> 要合并进插件自己声明的那一份
    /// （上游 <c>Inject.resolve</c> 的第二参数），而合并动作发生在 <c>internal/plugin</c> 通知里——
    /// 此时 fiber 已经建好、还没解析依赖。对外只暴露只读视图。
    /// </remarks>
    public IReadOnlyDictionary<string, object?> Inject => _injectMutable;

    private readonly Dictionary<string, object?> _injectMutable;

    /// <summary>把配置行上的依赖声明合并进本 fiber 的依赖表（行上的覆盖插件声明的）。</summary>
    /// <param name="inject">要合并的声明。</param>
    /// <remarks>
    /// <b>行覆盖插件，而不是反过来。</b> 配置行上的 <c>inject</c> 是使用者对这个节点的要求，
    /// 插件里的那份是默认值。合并方向搞反，使用者就永远改不掉插件自带的依赖声明。
    /// </remarks>
    internal void MergeInject(IReadOnlyDictionary<string, object?> inject)
    {
        foreach (var (name, value) in inject)
        {
            _injectMutable[name] = value;
        }
    }

    /// <summary>共享的插件运行时记录；根 fiber 为 <see langword="null"/>。</summary>
    public PluginRuntime? Runtime { get; }

    /// <summary>已加载时必需依赖的实现快照；未加载时为 <see langword="null"/>。</summary>
    public IReadOnlyDictionary<string, ServiceImpl>? Store => StoreMutable;

    /// <summary>可变的那一份（服务注册要往这里写）。</summary>
    internal Dictionary<string, ServiceImpl>? StoreMutable { get; private set; }

    /// <summary>正在进行的加载/卸载迁移；没有则为 <see langword="null"/>。</summary>
    /// <remarks>
    /// <b>读到的可能是陈旧指针</b>（判据会伪造这种状态：`Inertia = Task.CompletedTask`）。
    /// §228 之后**运行期不再生成**它了——<see cref="BeginMigration"/> 先把迁移体停在闸门上，
    /// 再写这条指针，所以赋值永远早于迁移体的任何一次写；但读取方仍要按"可能陈旧"处理
    /// （`Dsh.Scope` 之类的宿主、以及判据的伪造状态）。判断"有没有迁移在飞"请用
    /// <see cref="PendingMigration"/>；只有需要看<b>原始</b>指针（例如判据要确认它被清干净了）才读这一个。
    /// </remarks>
    public Task? Inertia { get; internal set; }

    /// <summary>真的还有迁移在跑；<b>已完成的任务不算</b>。</summary>
    /// <remarks>
    /// <para>
    /// 这是 <see cref="Inertia"/> 的"语义版"。上游 JS 里不存在这个区分（async 函数体至少推迟一个
    /// 微任务，指针不可能指向刚跑完的那一次），C# 里必须有，否则：
    /// </para>
    /// <list type="bullet">
    /// <item>等待循环（<see cref="AwaitAsync"/>、<see cref="TeardownAsync"/>）每轮 <c>await</c> 立即
    /// 返回 ⇒ 同步空转（`C320`）；</item>
    /// <item><see cref="SetEpoch"/> 与 <see cref="TeardownAsync"/> 里"已有迁移在跑就让它接管"的
    /// 早退会被陈旧指针骗过去 ⇒ <b>该发生的迁移一次都不发生</b>（重启变成空操作、
    /// 已持有的 effect 没人卸），而且不报错。</item>
    /// </list>
    /// <para>
    /// `IsCompleted` 在这里是<b>合法</b>的：调用点都在 <c>await</c> <b>之前</b>，那一刻"完成了没有"
    /// 是真的信息；放进等待循环的"等完之后"那一侧就恒真了（§227 的 M3 实测过）。
    /// </para>
    /// </remarks>
    public Task? PendingMigration => Inertia is { IsCompleted: true } ? null : Inertia;

    /// <summary>插件显示名：取最近的具名祖先，否则 <c>root</c>。</summary>
    public string Name
    {
        get
        {
            var fiber = this;
            while (true)
            {
                if (!string.IsNullOrEmpty(fiber.Runtime?.Name))
                {
                    return fiber.Runtime!.Name!;
                }

                var parent = fiber.Parent.Fiber;
                if (ReferenceEquals(parent, fiber))
                {
                    return "root";
                }

                fiber = parent;
            }
        }
    }

    /// <summary>
    /// 本 fiber 私有的 <c>internal/update</c> 钩子链（上游 <c>fiber._hooks['internal/update']</c>）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>为什么需要一份"每 fiber"的钩子。</b> <c>internal/update</c> 是"某个 fiber 的配置要变了"这件事，
    /// 只有那个 fiber 自己才该处理——loader 的 <c>Group</c> 就是这样把"组的配置换了一批行"
    /// 接到 <c>EntryGroup.UpdateAsync</c> 上的。全局监听器做不到这一点：它拿不到"是哪个 fiber 在更新"。
    /// </para>
    /// <para>
    /// 上游把它实现成"<c>internal/listener</c> 钩子把非 global 的更新监听器收进注册方 fiber"，
    /// 而注册方上下文是靠 traceable proxy 重绑 <c>this.ctx</c> 拿到的。本仓没有 proxy，
    /// 所以由 <see cref="EventService.On"/> 直接用调用方上下文完成同一件事（见那里的注释）。
    /// </para>
    /// </remarks>
    private Dictionary<string, List<EventCallback>>? _hooks;

    /// <summary>取某个事件的每 fiber 钩子列表（没有就建）。</summary>
    /// <param name="name">事件名。</param>
    /// <returns>钩子列表。</returns>
    internal List<EventCallback> HookList(string name)
    {
        _hooks ??= new Dictionary<string, List<EventCallback>>(StringComparer.Ordinal);
        if (!_hooks.TryGetValue(name, out var list))
        {
            _hooks[name] = list = [];
        }

        return list;
    }

    /// <summary>取某个事件的每 fiber 钩子快照（分发时用，避免回调里注册导致枚举失效）。</summary>
    /// <param name="name">事件名。</param>
    /// <returns>钩子快照；没有时为 <see langword="null"/>。</returns>
    internal IReadOnlyList<EventCallback>? SnapshotHooks(string name) =>
        _hooks is not null && _hooks.TryGetValue(name, out var list) ? [.. list] : null;

    internal Dictionary<string, ServiceImpl> StoreOrThrow() =>
        StoreMutable ?? throw new InvalidOperationException(
            $"fiber '{Name}' has no active store; ctx.provide() must run while the fiber is loading");

    /// <summary>若已销毁则抛出。</summary>
    /// <exception cref="CordisException">fiber 已销毁。</exception>
    public void AssertActive()
    {
        if (Uid is null)
        {
            throw new CordisException(CordisErrorCode.InactiveEffect);
        }
    }

    /// <summary>
    /// 在 fiber 上注册一个带清理的 effect。
    /// </summary>
    /// <param name="execute">effect 体；立即执行，产出的清理条目被收集。</param>
    /// <param name="label">诊断标签。</param>
    /// <returns>可单独销毁的句柄（也会随 fiber 卸载被销毁）。</returns>
    /// <exception cref="CordisException">fiber 已销毁或正在卸载。</exception>
    public IEffectHandle Effect(Func<Effect> execute, string label = "anonymous")
    {
        ArgumentNullException.ThrowIfNull(execute);

        AssertActive();
        if (State == FiberState.Unloading)
        {
            throw new CordisException(CordisErrorCode.InactiveEffect);
        }

        var handle = new EffectHandle(this, execute, label);
        _disposables.Push(handle);

        try
        {
            handle.Start();
        }
        catch (Exception)
        {
            // 上游在同一处回滚已收集的清理，且**不等**清理完成就重抛原始异常（原始错误更重要）。
            _ = RollbackAsync(handle);
            throw;
        }

        return handle;
    }

    /// <summary>
    /// 返回当前活着的效果树（上游 <c>Fiber.getEffects()</c>）。
    /// </summary>
    /// <returns>每个顶层 effect 一个活节点，按注册顺序。</returns>
    /// <remarks>
    /// <b>顶层数组是快照，节点本身是活的。</b>
    /// 上游写的是 <c>[...this._disposables].map(dispose =&gt; dispose[symbols.effect])</c>：
    /// 遍历期间新增的句柄不出现在这一次里，但已经拿到的 <c>meta</c> 与它的
    /// <c>children</c> 会随后续 collect 原地变化。<see cref="DisposableList{T}"/> 的
    /// 枚举器本来就是快照（§156），这里不额外复制节点。
    /// <para>
    /// ⚠️ <b>只返回活着的 effect。</b> 上游靠 <c>removeWrapper()</c> 把已销毁句柄从
    /// <c>_disposables</c> 删掉；本仓保留条目供销毁状态诊断（<see cref="IEffectHandle.IsDisposed"/>），
    /// 在这一层过滤。<c>resume.spec.ts:705</c> 的「<c>handle.dispose()</c> 之后
    /// <c>getEffects()</c> 里那条消失」是这个过滤的后果，不是删条目的后果。
    /// </para>
    /// </remarks>
    public IReadOnlyList<EffectMeta> GetEffects()
    {
        var result = new List<EffectMeta>();
        foreach (var slot in _disposables)
        {
            if (slot is IEffectHandle handle && !handle.IsDisposed)
            {
                result.Add(handle.Meta);
            }
        }

        return result;
    }

    /// <summary>把一个 effect 句柄从 fiber 顶层摘掉（改归某个 owner effect 所有）。</summary>
    /// <param name="handle">要摘掉的句柄。</param>
    internal void DetachEffect(IEffectHandle handle)
    {
        if (handle is IDisposalSlot slot)
        {
            _ = _disposables.Delete(slot);
        }
    }

    /// <summary>本 fiber 在父 fiber 上的 <c>ctx.plugin()</c> 句柄；根 fiber 为 <see langword="null"/>。</summary>
    /// <remarks>
    /// 上游 <c>this.dispose = parent.fiber.effect(...)</c> 把返回的 wrapper 交给
    /// owner effect 的 <c>collect</c>；本仓用 <see cref="Effect.Child"/> 显式交回同一个句柄。
    /// </remarks>
    public IEffectHandle? OwnerEffect => _disposeHandle;

    /// <summary>等待当前生命周期迁移完成；有启动错误则抛出。</summary>
    /// <returns>本 fiber。</returns>
    public async Task<Fiber> AwaitAsync()
    {
        // **这里必须读裸指针，不能读 PendingMigration。** 判据还要看它被清干净（销毁完成后必须是
        // null），而清掉陈旧指针这件事只能在这个循环里做：读 PendingMigration 会让循环直接不进，
        // 那个"已完成但还挂在指针上"的任务就永远留在那里（§227 实测：PENDING 那条判据红）。
        while (Inertia is { } waiting)
        {
            await waiting.ConfigureAwait(false);
            ClearSettledInertia(waiting);
        }

        if (_error is not null)
        {
            ExceptionDispatchInfo.Capture(_error).Throw();
        }

        return this;
    }

    /// <summary>销毁并立即用当前配置重新加载。</summary>
    /// <returns>重新加载完成。</returns>
    public async Task RestartAsync()
    {
        AssertActive();
        SetEpoch(EpochInactive);
        Refresh();
        await AwaitAsync().ConfigureAwait(false);
    }

    /// <summary>校验并应用新配置，然后重启。</summary>
    /// <param name="config">新的原始配置。</param>
    /// <param name="noSave">给持久化钩子的提示：不要回写这次变更。</param>
    public void Update(object? config, bool noSave = false)
    {
        AssertActive();
        RawConfig = config;

        if (State != FiberState.Active)
        {
            // 配置解析可能要读注入的服务，所以推迟到能激活的时候再做。
            _error = null;
            SetEpoch(EpochInactive);
            Refresh();
            return;
        }

        var resolved = ResolveConfig(config);

        // 分发上下文传自己（上游传的是 fiber 本身）。本仓的分发上下文是 <see cref="Context"/>，
        // 传 <see cref="Ctx"/> 才能让每 fiber 的更新钩子拿到"是哪个 fiber 在更新"。
        Ctx.Events.Waterfall(
            Ctx,
            "internal/update",
            [resolved, noSave],
            () =>
            {
                Config = resolved;
                _error = null;
                return RestartAsync();
            });
    }

    /// <summary>销毁本 fiber 并等待清理完成。</summary>
    /// <returns>清理完成。</returns>
    public async Task DisposeAsync()
    {
        if (Runtime is null)
        {
            await RestartAsync().ConfigureAwait(false);
            return;
        }

        if (_disposeHandle is { } handle)
        {
            await handle.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>重新评估一个依赖的实现，并更新本 fiber 的依赖快照。</summary>
    /// <param name="name">服务名。</param>
    internal void CheckImpl(string name)
    {
        var impl = Ctx.Reflect.GetImpl(Ctx, name, strict: true);
        if (impl is null)
        {
            _store.Remove(name);
            return;
        }

        try
        {
            if (impl.Check is not null && !impl.Check(Ctx))
            {
                _store.Remove(name);
                return;
            }
        }
        catch (Exception error)
        {
            impl.Fiber.Ctx.Logger.Error(error);
            _store.Remove(name);
            return;
        }

        _store[name] = impl;
    }

    /// <summary>按当前依赖快照重算 epoch，并驱动加载/卸载。</summary>
    internal void Refresh()
    {
        var epoch = string.Empty;
        foreach (var name in Inject.Keys)
        {
            if (!_store.TryGetValue(name, out var impl))
            {
                epoch = EpochInactive;
                break;
            }

            epoch += ":" + impl.Fiber.Uid;
        }

        SetEpoch(epoch);
    }

    /// <summary>切换 epoch；变化时驱动一次加载或卸载。</summary>
    private void SetEpoch(string epoch)
    {
        var oldEpoch = _runner.Epoch;
        if (string.Equals(epoch, oldEpoch, StringComparison.Ordinal))
        {
            return;
        }

        _runner.Epoch = epoch;

        // 已有一个迁移在跑：改 epoch 就够了，由它结束时统一判定下一步。
        // **必须看 PendingMigration**：指针可能指着一个早已跑完的迁移（`C320`），那种情况下
        // 这里早退就等于"本次 epoch 变化没有任何人去执行"——重启会静默变成空操作。
        if (PendingMigration is not null)
        {
            return;
        }

        if (!string.Equals(epoch, EpochInactive, StringComparison.Ordinal)
            && string.Equals(oldEpoch, EpochInactive, StringComparison.Ordinal))
        {
            BeginMigration(FiberState.Loading, ReloadAsync);
            return;
        }

        BeginMigration(FiberState.Unloading, UnloadAsync);
    }

    /// <summary>把原始配置换成新的，但**不重启**。</summary>
    /// <param name="config">新的原始配置。</param>
    /// <remarks>
    /// <b>只给 loader 的 volatile-only 更新用。</b> 那条路径的前提是"有效值没变、只有稳定引用的内容变了"，
    /// 所以不能走 <see cref="Update"/>——那会校验并重启，而重启正是要避免的事。
    /// 新旧两份 raw config 在 schema 意义上等价（由 <c>ConfigDiff.EqualExceptVolatile</c> 判过），
    /// 把新的记下来只是为了让下一次读取看到用户真正写的那份。
    /// </remarks>
    internal void SetRawConfig(object? config) => RawConfig = config;

    /// <summary>校验并规范化一份原始配置（含 <c>internal/config</c> 求值链）。</summary>
    /// <param name="config">原始配置。</param>
    /// <returns>规范化后的值。</returns>
    /// <exception cref="ValidationException">校验不通过。</exception>
    /// <remarks>
    /// 原本是 private。loader 提交 volatile 值时需要"只算一遍候选值"，而不重启 fiber，
    /// 所以放开到 internal：两条路径必须用同一套求值 + 校验，各写一份必然会走偏。
    /// </remarks>
    internal object? ResolveConfig(object? config)
    {
        var resolved = Ctx.Events.Waterfall(null, "internal/config", [config], () => config);

        if (Runtime?.Config is not { } schema)
        {
            return resolved;
        }

        var result = schema.Validate(resolved);
        if (result.Issues is { Count: > 0 } issues)
        {
            throw new ValidationException(issues);
        }

        return result.Value;
    }

    private async Task ReloadAsync(Task gate)
    {
        // 快照必须在第一个挂起点之前拍，否则期间的 provide 会被漏掉。
        StoreMutable = new Dictionary<string, ServiceImpl>(_store, StringComparer.Ordinal);
        var oldEpoch = _runner.Epoch;

        try
        {
            // 这一行**不能省**，但它的作用已经从"让出一次调度"变成"**等外层把指针和中途态写下去**"。
            // C# 的 async 方法在第一个未完成的 await 之前会同步跑完，而 JS 的 async 函数至少推迟
            // 一个微任务；`BeginMigration` 把 Inertia 与 State 都写完才放行这道闸，于是本方法
            // 绝不可能抢在那两次写之前动手（§228）。
            await gate;

            // 在本检查点之前排队的清理可能已经让这次加载失效。epoch 过期就不再跑插件代码，
            // 收尾的状态更新会把 PENDING 期间收集到的 effect 一并清掉。
            if (string.Equals(_runner.Epoch, oldEpoch, StringComparison.Ordinal))
            {
                Config = ResolveConfig(RawConfig);
                await CollectBodyAsync(_runner.Execute()).ConfigureAwait(false);
                _error = null;
            }
        }
        catch (Exception error)
        {
            Ctx.Logger.Error(error);
            _error = error;
            _runner.Epoch = EpochInactive;
        }

        if (string.Equals(_runner.Epoch, oldEpoch, StringComparison.Ordinal))
        {
            Inertia = null;
            SetState(ComputeState());
            return;
        }

        BeginMigration(FiberState.Unloading, UnloadAsync);
    }

    private async Task UnloadAsync(Task gate)
    {
        // 同 ReloadAsync：等外层把指针与中途态写下去才动手（`BeginUnload` 的闸门）。
        await gate;

        // **跨 effect 并发、且失败不中断**：一个插件卸载时炸掉，不能让同 fiber 上其它插件的清理
        // 也跟着不跑——那会把"一个组件有 bug"升级成"整个应用卸不干净"。
        var snapshot = _disposables.Clear();
        await Task.WhenAll(snapshot.Select(async slot =>
        {
            try
            {
                await slot.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception error)
            {
                Ctx.Logger.Error(error);
            }
        })).ConfigureAwait(false);

        StoreMutable = null;

        if (string.Equals(_runner.Epoch, EpochInactive, StringComparison.Ordinal))
        {
            Inertia = null;
            SetState(ComputeState());
            return;
        }

        BeginMigration(FiberState.Loading, ReloadAsync);
    }

    /// <summary>执行插件体并把它产出的清理条目平铺到 fiber 上。</summary>
    /// <remarks>
    /// <b>平铺而不是分组</b>：上游把插件体返回的每个清理条目直接推进 fiber 的清理表，
    /// 卸载时它们彼此<b>并发</b>；只有 <see cref="Effect"/> 这种显式分组（<c>ctx.on</c> 之类）
    /// 才在组内逆序串行。这里照做，否则卸载顺序与并发度都会变。
    /// </remarks>
    private async Task CollectBodyAsync(Effect effect)
    {
        switch (effect)
        {
            case EffectType.None:
                return;

            case EffectType.Disposer single:
                _disposables.Push(new DisposerSlot(single.Fn));
                return;

            case EffectType.Disposers many:
                foreach (var fn in many.Items)
                {
                    _disposables.Push(new DisposerSlot(fn));
                }

                return;

            case EffectType.Deferred deferred:
                _disposables.Push(new DisposerSlot(await deferred.Task.ConfigureAwait(false)));
                return;

            case EffectType.DeferredMany streamed:
                await foreach (var fn in streamed.Items.ConfigureAwait(false))
                {
                    _disposables.Push(new DisposerSlot(fn));
                }

                return;

            default:
                throw new InvalidOperationException($"unknown effect shape: {effect.GetType().Name}");
        }
    }

    private async Task TeardownAsync(Action removeSelf)
    {
        Uid = null;
        EmitPluginDisposed();

        var runtime = Runtime!;
        if (Ctx.Registry.Has(runtime.Callback))
        {
            removeSelf();
            if (runtime.Fibers.Count == 0)
            {
                Ctx.Registry.Delete(runtime.Callback);
            }
        }

        SetEpoch(EpochInactive);

        // PENDING 的 fiber 可能已经持有 effect（观察者在 internal/plugin 里注册的）。
        // 它的 epoch 仍是 INACTIVE，_setEpoch 没有迁移可驱动，所以这里显式卸一次。
        // 同 `SetEpoch`：陈旧指针不算"有迁移"，否则这一格会被静默跳过，effect 永远没人卸。
        if (PendingMigration is null)
        {
            BeginMigration(FiberState.Unloading, UnloadAsync);
        }

        // **这里必须读裸指针，不能读 PendingMigration。** 判据还要看它被清干净（销毁完成后必须是
        // null），而清掉陈旧指针这件事只能在这个循环里做：读 PendingMigration 会让循环直接不进，
        // 那个"已完成但还挂在指针上"的任务就永远留在那里（§227 实测：PENDING 那条判据红）。
        while (Inertia is { } waiting)
        {
            await waiting.ConfigureAwait(false);
            ClearSettledInertia(waiting);
        }
    }

    /// <summary>若 <see cref="Inertia"/> 还指着**刚刚等完的那一次**迁移，就把它清掉。</summary>
    /// <param name="awaited">调用方刚刚 <c>await</c> 完的那个任务。</param>
    /// <remarks>
    /// <para>
    /// <b>等待循环必须容忍"指针是陈旧的"。</b> `C320` 的现场就是这个形状：`XxxAsync()` 的第一次
    /// `await Task.Yield()` 只把<b>方法体</b>推迟到线程池，当时并不保证方法体晚于
    /// `Inertia = XxxAsync()` 这条<b>赋值</b>落地，于是那个**已完成**的任务被写回指针，
    /// `while (Inertia is { } w) await w` 每轮 `await` 都立即返回 ⇒ 原地空转（CPU 打满、无汇总行）。
    /// §228 用闸门把这条竞态从源头封住（<see cref="BeginMigration"/>），这里**保留**为纯防御：
    /// 判据伪造的陈旧指针、以及未来任何绕过 `BeginMigration` 的新入口都还指望它。
    /// </para>
    /// <para>
    /// 判据只有"**指针还指着它**"这一条：调用点都在 `await` <b>之后</b>，那时任务必然是已完成状态，
    /// 再问一次 <c>IsCompleted</c> 是**恒真**的——写了它既不增加防御、也弄不红（§227 的 M3 实测）。
    /// 反过来也不能少：迁移体收尾可能已经排了下一段，指针那时指向的是新任务，`ReferenceEquals`
    /// 为假、不会误伤，循环自然接着等那一段。
    /// </para>
    /// <para>
    /// 这不改任何赋值顺序——改顺序会把 55 条既有判据的概率结构一起搅动（§227 量过三种重排，
    /// 抖动率都比原样差），而"等待方永远不 await 一个陈旧的已完成任务"是纯防御，与顺序无关。
    /// </para>
    /// </remarks>
    private void ClearSettledInertia(Task awaited)
    {
        if (ReferenceEquals(Inertia, awaited))
        {
            Inertia = null;
        }
    }

    private void EmitPluginDisposed()
    {
        // 通知观察者"我要没了"，但不允许任何一个观察者把清理流程带崩。
        Ctx.Events.EmitSwallowingErrors("internal/plugin", this);
    }

    /// <summary>
    /// 起一次生命周期迁移：**指针与中途态都写完之后才放行迁移体**（§228，`C337`）。
    /// </summary>
    /// <param name="midState">这次迁移的中途态（<see cref="FiberState.Loading"/> 或 <see cref="FiberState.Unloading"/>）。</param>
    /// <param name="body">迁移体；它的第一句必须是 <c>await gate</c>。</param>
    /// <remarks>
    /// <para>
    /// <b>为什么不能直接 <c>Inertia = ReloadAsync(); State = Loading;</c>。</b> 迁移体的第一次
    /// <c>await Task.Yield()</c> 只把方法体推到线程池，**不保证它晚于这两次写**：池子里有闲置线程时，
    /// 迁移体会整段跑完（收尾算出 `Active`／`Failed` 并写下去），外层的 `State = Loading` 随后才落地
    /// ⇒ <b>终态被盖回中途态</b>，而且不报错（`C337`，实测整份 20 次里红 1 次）。
    /// </para>
    /// <para>
    /// 闸门的顺序是死的：**先起体**（它停在 <c>await gate</c> 上，一行都还没跑）⇒ **写指针** ⇒
    /// **写中途态** ⇒ **放行**。于是"迁移体的任何一次写"都在"外层的两次写"之后，
    /// 而且指针不可能指向一个已经跑完的任务（`C320` 的陈旧指针从源头上不再生成，
    /// 等待循环里的 <see cref="ClearSettledInertia"/> 退化成纯防御）。
    /// </para>
    /// <para>
    /// <c>RunContinuationsAsynchronously</c> 是必须的：没有它，<c>SetResult</c> 会在
    /// <b>本方法的栈上</b>把迁移体接着跑下去——那等于没放闸，还多了一层重入。
    /// </para>
    /// </remarks>
    private void BeginMigration(FiberState midState, Func<Task, Task> body)
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        Inertia = body(gate.Task);
        try
        {
            SetState(midState);
        }
        finally
        {
            // **闸门必须无条件放行**：`SetState` 会跑 `internal/status` 的观察者与依赖者通知，
            // 任何一处抛异常都不能把迁移体永远关在门外（那样 fiber 会卡在 Loading 且没人能动它）。
            gate.SetResult();
        }
    }

    /// <summary>写状态并在变化时广播；<b>状态只有这一个写入点</b>。</summary>
    private void SetState(FiberState next)
    {
        var oldState = State;
        State = next;
        if (oldState == State)
        {
            return;
        }

        Ctx.Events.Emit(null, "internal/status", this, oldState);

        // 只在 ACTIVE 与 非 ACTIVE 之间切换时才唤醒依赖者：
        // PENDING→LOADING 这类中间态对依赖者没有意义，通知了也只会引发空转。
        if (oldState != FiberState.Active && State != FiberState.Active)
        {
            return;
        }

        foreach (var impl in Ctx.Reflect.SnapshotStore())
        {
            if (!ReferenceEquals(impl.Fiber, this))
            {
                continue;
            }

            Ctx.Reflect.Notify(Ctx, [impl.Name]);
        }
    }

    private FiberState ComputeState()
    {
        if (Uid is null)
        {
            return FiberState.Disposed;
        }

        if (_error is not null)
        {
            return FiberState.Failed;
        }

        return string.Equals(_runner.Epoch, EpochInactive, StringComparison.Ordinal)
            ? FiberState.Pending
            : FiberState.Active;
    }

    private async Task RollbackAsync(EffectHandle handle)
    {
        try
        {
            await handle.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception error)
        {
            Ctx.Logger.Error(error);
        }
    }

    private Task DisposeQuietlyAsync() =>
        DisposeAsync().ContinueWith(
            task => Ctx.Logger.Error(task.Exception!),
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted,
            TaskScheduler.Default);

    /// <summary>epoch 与插件体的组合（可变的 epoch 是关键：它决定"是否该重新加载"）。</summary>
    private sealed class Runner(string epoch, Func<Effect> execute)
    {
        public string Epoch { get; set; } = epoch;

        public Func<Effect> Execute { get; } = execute;
    }
}
