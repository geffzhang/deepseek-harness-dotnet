namespace Dsh.Cordis;

/// <summary>
/// <see cref="Fiber.Effect"/> 返回的句柄。
/// </summary>
/// <remarks>
/// <para>
/// <b>销毁顺序是契约：组内逆序、串行、首个失败即停。</b>
/// </para>
/// <para>
/// 三点都要说清，因为它们各自对应一种真实的依赖关系：
/// 逆序是因为"后注册的东西可能依赖先注册的东西"（监听器依赖服务、定时器依赖监听器）；
/// 串行是因为清理常常要等前一步真的结束（关文件再删文件）；
/// <b>首个失败即停</b>是因为后续清理可能正依赖失败的那一步——继续跑只会制造
/// 一连串误导性的二次错误，把真正的原因埋掉。
/// </para>
/// <para>
/// 与之相对，<b>fiber 卸载时的多个 effect 之间是并发且互不影响的</b>（见 <see cref="Fiber"/>）。
/// 两层不同不是不一致：一个是"一个组件内部的自洽收尾"，另一个是"多个组件互不拖累"。
/// </para>
/// </remarks>
internal sealed class EffectHandle(Fiber fiber, Func<Effect> execute, string label) : IDisposalSlot, IEffectHandle
{
    private readonly List<DisposableFn> _disposers = [];
    private bool _disposing;
    private Task? _disposal;

    /// <inheritdoc />
    public string Label { get; } = label;

    /// <inheritdoc />
    public EffectMeta Meta { get; } = new(label);

    /// <inheritdoc />
    public bool IsDisposed => _disposing;

    /// <inheritdoc />
    public Task Settled { get; private set; } = Task.CompletedTask;

    /// <summary>执行 effect 体并收集清理条目。只调用一次。</summary>
    /// <exception cref="InvalidOperationException">effect 体返回了无法识别的形态。</exception>
    public void Start()
    {
        switch (execute())
        {
            case Effect.None:
                return;

            case Effect.Disposer single:
                _disposers.Add(single.Fn);
                return;

            case Effect.Disposers many:
                _disposers.AddRange(many.Items);
                return;

            case Effect.Deferred deferred:
                Settled = CollectOneAsync(deferred.Task);
                return;

            case Effect.DeferredMany streamed:
                Settled = CollectManyAsync(streamed.Items);
                return;

            // ⚠️ 上游 runner.collect 的三件事，一件都不能少：
            // ① 从 fiber 顶层摘掉子句柄（否则 getEffects() 会同时看到它出现在两处）；
            // ② 把它的活 meta 挂到本 effect 的 children；
            // ③ 由本 effect 的 disposer 负责拆它（清理顺序因此是组内逆序的一部分）。
            // 少做 ① 会让 config-session-id.spec.ts:383 的「顶层零 ctx.plugin()」永久为假；
            // 少做 ③ 会在 fiber 卸载时丢掉子插件的整套拆除。
            case Effect.Child child:
                fiber.DetachEffect(child.Handle);
                Meta.Children.Add(child.Handle.Meta);
                _disposers.Add(() => child.Handle.DisposeAsync());
                return;

            default:
                throw new InvalidOperationException("unknown effect shape");
        }
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync()
    {
        // 重入保护：清理动作里再调自己的 DisposeAsync 时，返回同一个任务而不是无限递归。
        if (_disposing)
        {
            return new ValueTask(_disposal ?? Task.CompletedTask);
        }

        _disposing = true;
        _disposal = DisposeCoreAsync();
        return new ValueTask(_disposal);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        var pending = DisposeAsync();

        // 同步这条路**不阻塞**：阻塞等待异步清理在真并发下会死锁。
        // 全同步的清理会在这里就已经完成，不产生任何调度。
        if (!pending.IsCompletedSuccessfully)
        {
            _ = pending.AsTask().ContinueWith(
                task => fiber.Ctx.Logger.Error(task.Exception!),
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted,
                TaskScheduler.Default);
        }
    }

    private async Task DisposeCoreAsync()
    {
        // 异步 setup 可能还没把清理条目交出来。不等它就销毁，会出现
        // "先清理一个还不存在的东西，再让注册留下的痕迹永远没人清"。
        if (!Settled.IsCompleted)
        {
            try
            {
                await Settled.ConfigureAwait(false);
            }
            catch (Exception)
            {
                // setup 的失败由启动方处理（它已经把原始错误抛出去了），这里只负责收尸。
            }
        }

        var snapshot = _disposers.ToArray();
        _disposers.Clear();

        for (var index = snapshot.Length - 1; index >= 0; index--)
        {
            await snapshot[index]().ConfigureAwait(false);
        }
    }

    private async Task CollectOneAsync(Task<DisposableFn> task) => _disposers.Add(await task.ConfigureAwait(false));

    private async Task CollectManyAsync(IAsyncEnumerable<DisposableFn> items)
    {
        await foreach (var item in items.ConfigureAwait(false))
        {
            _disposers.Add(item);
        }
    }
}
