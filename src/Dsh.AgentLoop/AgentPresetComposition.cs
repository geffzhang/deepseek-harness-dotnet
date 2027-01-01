namespace Dsh.AgentLoop;

using System.Text.Json.Nodes;

using Dsh.Cordis;
using Dsh.Scope;
using Dsh.Session;
using Dsh.Session.Projection;
using Dsh.Tools;

/// <summary>
/// Host 注册的预设定义与其在代理作用域上的绑定（上游 <c>packages/preset/agent-preset-registry</c> 的
/// <c>AgentPresetRegistry</c>，去掉 TypertRemote 投影、Loader 树审计与 YAML 文档面之后的部分）。
/// 声明面读取（<see cref="List"/>／<see cref="Roster"/>／<see cref="CompositionInventory"/>／
/// <see cref="Resolve"/>）与默认预设三面（<see cref="Default"/>／<see cref="SelectedDefault"/>／
/// <see cref="DefaultId"/>）对齐上游 <c>list</c>／<c>remoteExportList</c>／
/// <c>compositionInventory</c>／<c>resolve</c>／<c>defaultId</c>。
/// </summary>
/// <remarks>
/// <para>
/// <b>一个定义只有一份活组合（generation），被绑定它的所有代理共享。</b>
/// 上游 <c>register</c> 激活一次、<c>retain</c> 借出同一份、<c>unregister</c> 只把这份标记为
/// <c>retired</c>——已绑定的代理继续用它（"撤销定义不撤回活绑定"），直到最后一个消费者离开才
/// <c>collect</c> 处置挂载作用域。本仓对齐这条生命周期：激活惰性推迟到第一次组合（同步 <c>Register</c>
/// 没有 ready promise 可等，形态差记 §1209），失败记入 <c>broken</c> 并在后续组合时拒绝。
/// </para>
/// <para>
/// <b>重新绑定走 <see cref="IScopeParentBinding.Rebind"/>，不是二次 <see cref="ScopeGraph.Bind"/>。</b>
/// 同一代理换预设（<see cref="SelectAsync"/>／重复 <see cref="ComposeAsync"/>）时，旧的父链接由
/// 原始绑定改写；旧 generation 少一个消费者，若已被撤销就地收走。换绑不新装清理 effect——
/// 消费计数看的是绑定表<b>此刻</b>记的那一份。
/// </para>
/// <para>
/// <b><see cref="SelectAsync"/> 是上游 <c>recompose</c>＋<c>select</c> 的合体。</b>
/// 逐代理串行（前驱失败只当栅栏）、<c>turnBoundary</c> 已开始即拒绝（<c>agent-preset/locked</c> 的
/// 本仓对应物）、活组合与耐久选择都已相同时是空操作（不写不广播）、否则换绑＋广播
/// <c>tools/change</c>（观察者失败只记警告，不丢耐久选择）＋追加 <c>agent-preset/selected</c>。
/// </para>
/// </remarks>
public sealed class AgentPresetComposition
{
    public const string ServiceName = "agentPresets";

    /// <summary>Declared preset metadata read before composing it into an agent scope.</summary>
    public sealed record AgentPresetDocument(string Name, string? Description);

    /// <summary>一行声明的预设元数据（上游 <c>AgentPreset</c>；本仓注册名即身份，无独立展示名）。</summary>
    public sealed record AgentPresetRow(string Id, string? Description, int? Order, string? Broken);

    /// <summary>选择清单（roster）的一行：声明的预设并在它是默认项时标记（上游 <c>AgentPresetRoster</c>）。</summary>
    public sealed record AgentPresetRosterRow(string Id, string? Description, int? Order, string? Broken, bool IsDefault);

    /// <summary>组合清单的一行（上游 <c>AgentPresetComposition</c>；本仓无 Loader 行树，组合行留 §682 边界）。</summary>
    public sealed record AgentPresetInventoryRow(string Id, string? Description, bool IsDefault, string? Broken);

    private sealed record AgentPresetEntry(string? Description, int? Order, Action<Context> Configure);

    private readonly NamedEntries<AgentPresetEntry> _definitions = new(name =>
        new InvalidOperationException($"agent preset \"{name}\" is already registered"));
    private readonly Dictionary<string, Generation> _generations = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _broken = new(StringComparer.Ordinal);
    private readonly Dictionary<object, Generation> _mounted = new();
    private readonly Dictionary<object, (IScopeParentBinding Parent, Generation Generation)> _bindings = new();
    private readonly Lock _gate = new();
    private readonly Lock _switchesGate = new();
    private readonly Dictionary<string, Task> _switches = new(StringComparer.Ordinal);
    private readonly Context _host;
    private string? _default;
    private string? _selectedDefault;

    public AgentPresetComposition(Context host)
    {
        _host = host;
        host.Provide(ServiceName, this);
    }

    /// <summary>部署默认预设（上游 <c>config.default</c>）；缺席时不把任何预设当默认。</summary>
    public string? Default
    {
        get { lock (_gate) { return _default; } }
        set { lock (_gate) { _default = value; } }
    }

    /// <summary>保存的默认覆盖（上游 <c>selectedDefault</c> volatile 设置）；置空即撤销覆盖。</summary>
    public string? SelectedDefault
    {
        get { lock (_gate) { return _selectedDefault; } }
        set { lock (_gate) { _selectedDefault = value; } }
    }

    /// <summary>
    /// 后续会话的默认预设（上游 <c>defaultId</c>）＝保存的覆盖，缺省回落部署默认；
    /// 两者都缺席时为 <see langword="null"/>。
    /// </summary>
    public string? DefaultId
    {
        get { lock (_gate) { return _selectedDefault ?? _default; } }
    }

    public Action Register(string name, Action<Context> configure, Context owner) =>
        Register(name, null, configure, owner);

    /// <summary>Registers a preset with its declared human-readable description.</summary>
    /// <returns>撤销注册的委托：删除定义并把活组合标记为 <c>retired</c>——已绑定的代理不受影响，
    /// 最后一个消费者离开时才处置挂载作用域（上游 <c>unregister</c>）。</returns>
    public Action Register(string name, string? description, Action<Context> configure, Context owner) =>
        Register(name, description, null, configure, owner);

    /// <summary>Registers a preset with description and roster ordering weight（上游 <c>order</c>）.</summary>
    /// <returns>撤销注册的委托：删除定义并把活组合标记为 <c>retired</c>——已绑定的代理不受影响，
    /// 最后一个消费者离开时才处置挂载作用域（上游 <c>unregister</c>）。</returns>
    public Action Register(string name, string? description, int? order, Action<Context> configure, Context owner)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(configure);
        ArgumentNullException.ThrowIfNull(owner);
        Action remove = null!;
        var effect = owner.Effect(() =>
        {
            lock (_gate)
            {
                remove = _definitions.Insert(name, new AgentPresetEntry(description, order, configure));
                // 重新登记替代旧记录：broken 诊断随旧记录一起消失（上游新 record 无 broken）。
                _broken.Remove(name);
            }
            return (Effect)new Effect.Disposer(async () =>
            {
                Generation? collectable;
                lock (_gate)
                {
                    remove();
                    collectable = _generations.Remove(name, out var generation)
                        ? generation.RetireAndCollectIfIdle()
                        : null;
                }

                if (collectable is not null)
                {
                    await collectable.DisposeMountAsync().ConfigureAwait(false);
                }
            });
        }, "agentPresets.register()");
        return () => effect.Dispose();
    }

    /// <summary>Reads one declared preset document; throws when no such preset is registered.</summary>
    public AgentPresetDocument ReadDocument(string name) =>
        TryReadDocument(name, out var document)
            ? document!
            : throw new InvalidOperationException($"Unknown agent preset: {name}");

    /// <summary>Looks up one declared preset document without failing.</summary>
    public bool TryReadDocument(string name, out AgentPresetDocument? document)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        lock (_gate)
        {
            if (_definitions.TryGet(name, out var found))
            {
                document = new AgentPresetDocument(name, found.Description);
                return true;
            }
        }
        document = null;
        return false;
    }

    /// <summary>
    /// 读每一份声明的预设（含激活失败的诊断；上游 <c>list</c>）。
    /// </summary>
    /// <remarks>
    /// 行按 <c>order ?? ∞</c> 升序、同序按身份（<c>localeCompare</c> 的 CurrentCulture 对应物）排序；
    /// 未声明 order 的行排最后。<b>激活诊断是惰性的</b>：本仓激活推迟到第一次组合（形态差记 §1209），
    /// 所以 broken 只对<b>已经尝试过组合</b>的定义可见——上游 eager 激活在 roster 里立即可见失败。
    /// </remarks>
    public IReadOnlyList<AgentPresetRow> List()
    {
        lock (_gate)
        {
            return _definitions.Entries()
                .Select(pair => new AgentPresetRow(
                    pair.Key,
                    pair.Value.Description,
                    pair.Value.Order,
                    _broken.TryGetValue(pair.Key, out var broken) ? broken : null))
                .OrderBy(row => row.Order ?? int.MaxValue)
                .ThenBy(row => row.Id, Comparer<string>.Create((a, b) => string.Compare(a, b, StringComparison.CurrentCulture)))
                .ToArray();
        }
    }

    /// <summary>读选择清单（上游 <c>remoteExportList</c> 的 <c>list</c>）：每一行在它是默认项时标记。</summary>
    public IReadOnlyList<AgentPresetRosterRow> Roster()
    {
        var defaultId = DefaultId;
        return List()
            .Select(row => new AgentPresetRosterRow(
                row.Id,
                row.Description,
                row.Order,
                row.Broken,
                string.Equals(row.Id, defaultId, StringComparison.Ordinal)))
            .ToArray();
    }

    /// <summary>
    /// 读组合清单（上游 <c>compositionInventory</c> 的声明面）：身份 beside 发布的元数据与激活诊断，
    /// 保持登记序（上游清单不排序，也不含 order）。本仓没有 Loader 行树，组合行（rows）留 §682 边界。
    /// </summary>
    public IReadOnlyList<AgentPresetInventoryRow> CompositionInventory()
    {
        lock (_gate)
        {
            var defaultId = _selectedDefault ?? _default;
            return _definitions.Entries()
                .Select(pair => new AgentPresetInventoryRow(
                    pair.Key,
                    pair.Value.Description,
                    string.Equals(pair.Key, defaultId, StringComparison.Ordinal),
                    _broken.TryGetValue(pair.Key, out var broken) ? broken : null))
                .ToArray();
        }
    }

    /// <summary>
    /// 不启动代理就解析一个预设身份（上游 <c>resolve</c>）：显式身份或当前默认，
    /// 返回身位与激活诊断（只含 id 与 broken，不含展示元数据）。
    /// </summary>
    /// <exception cref="InvalidOperationException">身份未知；或既无显式身份也没有配置任何默认。</exception>
    public AgentPresetRow Resolve(string? id)
    {
        lock (_gate)
        {
            var wanted = id ?? _selectedDefault ?? _default;
            if (wanted is null)
            {
                throw new InvalidOperationException("no agent preset default is configured");
            }

            if (!_definitions.TryGet(wanted, out _))
            {
                throw new InvalidOperationException($"Unknown agent preset: {wanted}");
            }

            _broken.TryGetValue(wanted, out var broken);
            return new AgentPresetRow(wanted, null, null, broken);
        }
    }

    /// <summary>
    /// 把代理作用域绑到该定义<b>当前</b>的活组合上（上游 <c>mount</c>：retain → bind → 归还借用）。
    /// 定义已撤销或激活失败时拒绝；同一代理重复组合同一组合是空操作。
    /// </summary>
    public async Task ComposeAsync(Context agentScope, string name)
    {
        var generation = await RetainAsync(name).ConfigureAwait(false);
        Generation? superseded;
        try
        {
            superseded = BindGeneration(agentScope, generation);
        }
        finally
        {
            Generation? idle;
            lock (_gate) idle = generation.CollectIfIdle();
            if (idle is not null)
            {
                await idle.DisposeMountAsync().ConfigureAwait(false);
            }
        }

        if (superseded is not null)
        {
            await superseded.DisposeMountAsync().ConfigureAwait(false);
        }
    }

    /// <summary>子代理继承父代理此刻的组合（上游 <c>composeFrom</c>）；父代理没有组合时不作任何事。</summary>
    internal void ComposeFrom(Context agentScope, IAgent parent)
    {
        Generation? generation;
        lock (_gate)
        {
            generation = ScopeGraph.ParentOf(parent) is { } key && _mounted.TryGetValue(key, out var mounted)
                ? mounted
                : null;
        }

        if (generation is null)
        {
            return;
        }

        var agent = ScopeGraph.Of(agentScope)
            ?? throw new InvalidOperationException("agent preset requires an agent scope");
        lock (_gate)
        {
            if (_bindings.ContainsKey(agent))
            {
                throw new InvalidOperationException("Child already joined a preset");
            }
        }

        BindGeneration(agentScope, generation);
    }

    /// <summary>
    /// 读一个活代理当前挂载的组合预设身份（上游 <c>agentPresets.composedPreset(parent.ctx)</c>）；
    /// 没有挂载组合时为 <see langword="null"/>。
    /// </summary>
    /// <remarks>
    /// <b>它读的是活组合，不是会话头。</b> 子代理默认继承父「此刻」的组合，包括父在空白阶段
    /// 切换过的预设；只抄头部记录会把"头部写着旧名字、活组合已换"的情形带错。
    /// </remarks>
    internal string? ComposedPreset(IAgent parent)
    {
        ArgumentNullException.ThrowIfNull(parent);
        lock (_gate)
        {
            return ScopeGraph.ParentOf(parent) is { } key && _mounted.TryGetValue(key, out var generation)
                ? generation.PresetName
                : null;
        }
    }

    /// <summary>
    /// 给空白代理换绑一个预设并记录耐久选择（上游 <c>select</c>：<c>recompose</c>＋追加
    /// <c>agent-preset/selected</c>）。
    /// </summary>
    /// <param name="agent">目标活代理。</param>
    /// <param name="agentPreset">要选的预设身份。</param>
    /// <returns>提交后的预设身份。</returns>
    /// <exception cref="InvalidOperationException">
    /// 会话已开始（<c>turnBoundary</c> 有开着的回合或非零回合号）；或预设未知／激活失败；
    /// 或投影注册表缺席。
    /// </exception>
    /// <remarks>
    /// <para>
    /// <b>同一代理的切换按提交顺序串行。</b> 上游用 <c>switches</c> 表把并发选择链成一条队列，
    /// 前驱失败不阻塞后继（guard 吞掉异常）；没有这一步，两个并发选择会在换绑与
    /// <c>append</c> 之间交错出"后选的先写、先选的覆盖后选的"。
    /// </para>
    /// <para>
    /// <b>空操作必须同时满足三个条件：活组合是该定义当前的组合、耐久选择已是它、定义还在。</b>
    /// 缺"定义还在"会让撤销后的重复选择悄悄成功；缺"耐久选择"会把一次恢复会话的首个选择
    /// 当成空操作吞掉。
    /// </para>
    /// </remarks>
    public Task<string> SelectAsync(IAgent agent, string agentPreset)
    {
        ArgumentNullException.ThrowIfNull(agent);
        ArgumentException.ThrowIfNullOrWhiteSpace(agentPreset);

        Task<string> turn;
        Task guard;
        lock (_switchesGate)
        {
            _switches.TryGetValue(agent.Id.Value, out var pending);
            turn = SelectCoreAsync(agent, agentPreset, pending ?? Task.CompletedTask);
            guard = SwallowAsync(turn);
            _switches[agent.Id.Value] = guard;
        }

        var id = agent.Id.Value;
        _ = turn.ContinueWith((_, state) =>
        {
            var (gate, switches, identity, finished) =
                ((Lock, Dictionary<string, Task>, string, Task))state!;
            lock (gate)
            {
                if (switches.TryGetValue(identity, out var current) && ReferenceEquals(current, finished))
                {
                    switches.Remove(identity);
                }
            }
        }, (_switchesGate, _switches, id, guard), TaskScheduler.Default);
        return turn;
    }

    private async Task<string> SelectCoreAsync(IAgent agent, string agentPreset, Task prefix)
    {
        // 前驱的失败已在 guard 里吞掉；这里只借它当串行栅栏。
        await prefix.ConfigureAwait(false);

        var projections = _host.Get<SessionProjectionRegistry>(SessionProjectionRegistry.ServiceName)
            ?? throw new InvalidOperationException("agent-presets requires the sessionProjections service");

        if (projections.TryGetState(agent.Session, TurnBoundaryProjectionUnit.ProjectionKey, out var boundary)
            && boundary is JsonObject state
            && HasStarted(state))
        {
            throw new InvalidOperationException("This session has already started");
        }

        lock (_gate)
        {
            var bound = ScopeGraph.ParentOf(agent) is { } key && _mounted.TryGetValue(key, out var mounted)
                ? mounted
                : null;
            if (bound is not null
                && _definitions.TryGet(agentPreset, out _)
                && _generations.TryGetValue(agentPreset, out var current)
                && ReferenceEquals(bound, current)
                && PresetOf(projections, agent.Session) == agentPreset)
            {
                return agentPreset;
            }
        }

        await ComposeAsync(agent.Ctx, agentPreset).ConfigureAwait(false);
        EmitToolsChanged();
        agent.Session.Append(new UnknownSessionEvent(
            AgentPresetProjectionUnit.EventType,
            new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                [AgentPresetProjectionUnit.ProjectionKey] = agentPreset,
            }));
        return agentPreset;
    }

    /// <summary>回合已经开过（<c>turn/start</c> 开着或回合号非零）即视为已开始（上游 <c>agent-preset/locked</c>）。</summary>
    private static bool HasStarted(JsonObject state)
    {
        if (state.TryGetPropertyValue(TurnBoundaryProjectionUnit.OpenTurnStartSeq, out var open) && open is not null)
        {
            return true;
        }

        return ReadSeq(state, TurnBoundaryProjectionUnit.LastTurn) is { } lastTurn && lastTurn > 0;
    }

    private static long? ReadSeq(JsonObject state, string key)
    {
        if (!state.TryGetPropertyValue(key, out var node) || node is not JsonValue value)
        {
            return null;
        }

        if (value.TryGetValue<long>(out var seq))
        {
            return seq;
        }

        // 检查点经 JSON 树往返后数字可能以 JsonElement 背书：long 读不到时再试 double。
        return value.TryGetValue<double>(out var fractional) && fractional % 1 == 0 ? (long)fractional : null;
    }

    private static string? PresetOf(SessionProjectionRegistry projections, Session session)
    {
        if (!projections.TryGetState(session, AgentPresetProjectionUnit.ProjectionKey, out var state)
            || state is not JsonValue value
            || !value.TryGetValue<string>(out var preset))
        {
            return null;
        }

        return preset;
    }

    private void EmitToolsChanged()
    {
        try
        {
            _host.Emit(ToolEvents.Change);
        }
        catch (Exception failure)
        {
            // 上游 recompose 的 tools 观察者失败只记警告：耐久选择不能因为一次通知失败而丢。
            _host.Logger.Log(LogLevel.Warning, $"Preset tools observer: {failure.Message}");
        }
    }

    private static async Task SwallowAsync(Task turn)
    {
        try
        {
            await turn.ConfigureAwait(false);
        }
        catch
        {
            // 串行栅栏：前驱的失败已经交还给它的调用方。
        }
    }

    /// <summary>借出定义当前的活组合（上游 <c>retain</c>）；没有就激活一份。失败路径不留下借用计数。</summary>
    private async Task<Generation> RetainAsync(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Action<Context> configure;
        lock (_gate)
        {
            if (!_definitions.TryGet(name, out var entry))
            {
                throw new InvalidOperationException($"Unknown agent preset: {name}");
            }

            if (_broken.TryGetValue(name, out var broken))
            {
                throw new InvalidOperationException($"agent preset \"{name}\": {broken}");
            }

            if (_generations.TryGetValue(name, out var existing))
            {
                existing.Acquire();
                return existing;
            }

            // 激活放锁外：configure 是用户代码，可能在里面反查注册表。
            configure = entry.Configure;
        }

        var mount = Scope.Mint(_host, new object());
        Generation created;
        try
        {
            configure(mount.Ctx);
            created = new Generation(mount, name);
        }
        catch (Exception failure)
        {
            try
            {
                await mount.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception cleanup)
            {
                throw new AggregateException(failure, cleanup);
            }

            lock (_gate)
            {
                if (_definitions.TryGet(name, out _))
                {
                    _broken[name] = failure.Message;
                }
            }

            throw new InvalidOperationException($"agent preset \"{name}\": {failure.Message}", failure);
        }

        lock (_gate)
        {
            if (_definitions.TryGet(name, out _))
            {
                if (_generations.TryGetValue(name, out var winner))
                {
                    // 并发的第一次组合赢了：借它，丢弃我们刚激活的这一份。
                    winner.Acquire();
                    return winner;
                }

                _generations[name] = created;
                _mounted[created.Key] = created;
                created.Acquire();
                return created;
            }
        }

        // 定义在激活期间被撤销：不发布，丢弃挂载并按未知预设拒绝。
        await created.DisposeMountAsync().ConfigureAwait(false);
        throw new InvalidOperationException($"Unknown agent preset: {name}");
    }

    /// <summary>
    /// 把代理作用域绑到组合上；返回因换绑而闲置、需要调用方处置的旧组合（没有为 <see langword="null"/>）。
    /// </summary>
    private Generation? BindGeneration(Context agentScope, Generation generation)
    {
        var agent = ScopeGraph.Of(agentScope)
            ?? throw new InvalidOperationException("agent preset requires an agent scope");
        Generation? collectable;
        lock (_gate)
        {
            if (generation.Disposed)
            {
                throw new InvalidOperationException("agent preset composition has been disposed");
            }

            if (_bindings.TryGetValue(agent, out var existing))
            {
                if (ReferenceEquals(existing.Generation, generation))
                {
                    // 上游 bind：已绑同一份 revision 直接返回，借用计数由 retain 的借还配平。
                    return null;
                }

                // 换绑改写原始父链接（ScopeGraph.Bind 不允许对同一个键二次绑定）。
                existing.Parent.Rebind(generation.Key);
                collectable = existing.Generation.ReleaseAndCollectIfIdle();
                _bindings[agent] = (existing.Parent, generation);
                generation.Acquire();
            }
            else
            {
                var parent = ScopeGraph.Bind(agent, generation.Key);
                _bindings[agent] = (parent, generation);
                generation.Acquire();
                collectable = null;

                // 清理 effect 只在首次绑定时安装一次；换绑后它清理的是绑定表"此刻"的那一份。
                agentScope.Effect(() => (Effect)new Effect.Disposer(() =>
                {
                    Generation? idle;
                    lock (_gate)
                    {
                        if (_bindings.Remove(agent, out var bound))
                        {
                            idle = bound.Generation.ReleaseAndCollectIfIdle();
                        }
                        else
                        {
                            idle = null;
                        }
                    }

                    return idle is null
                        ? ValueTask.CompletedTask
                        : new ValueTask(CollectAsync(idle));
                }), "agentPresets.compose()");
            }
        }

        return collectable;
    }

    private static async Task CollectAsync(Generation generation) =>
        await generation.DisposeMountAsync().ConfigureAwait(false);

    /// <summary>一份被代理们共享的激活产物：挂载作用域、身份与消费计数（上游 <c>Generation</c>）。</summary>
    /// <remarks><b>全部状态变更都在组合锁内进行</b>；挂载作用域的处置必须拿到锁外的返回值再做。</remarks>
    private sealed class Generation(Scope mount, string presetName)
    {
        public string PresetName { get; } = presetName;

        public object Key => mount.Key;

        public int Users { get; private set; }

        public bool Retired { get; private set; }

        public bool Disposed { get; private set; }

        /// <summary>借一个名额（调用方持有组合锁）。</summary>
        public void Acquire() => Users++;

        /// <summary>还一个借用；已撤销且无消费者时摘出待处置的自己。</summary>
        public Generation? ReleaseAndCollectIfIdle()
        {
            Users--;
            return CollectIfIdle();
        }

        /// <summary>撤销（上游 <c>unregister</c> 的 <c>retired = true</c>）并按需摘出待处置的自己。</summary>
        public Generation? RetireAndCollectIfIdle()
        {
            Retired = true;
            return CollectIfIdle();
        }

        internal Generation? CollectIfIdle()
        {
            if (Retired && Users == 0 && !Disposed)
            {
                Disposed = true;
                return this;
            }

            return null;
        }

        public async Task DisposeMountAsync() =>
            await mount.DisposeAsync().ConfigureAwait(false);
    }
}
