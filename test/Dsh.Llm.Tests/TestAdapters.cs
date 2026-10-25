namespace Dsh.Llm.Tests;

using Dsh.Ai;
using Dsh.Cordis;

/// <summary>可编排的适配器测试替身：每个决策点都能挂一个钩子，并记录被调用的事实。</summary>
/// <remarks>
/// <b>为什么不用 NSubstitute。</b> 这里要断言的多数事实是"调用发生了没有、以什么顺序、
/// 拿到的是不是同一个对象引用"——这些不是接口返回值，而是**副作用**。
/// 替身自己记下来比 <c>Received()</c> 更直白，也不会因为虚方法默认实现而被静默跳过。
/// </remarks>
internal sealed class ScriptedAdapter : LlmAdapter
{
    /// <summary>覆盖 <see cref="ProviderInfo"/>；缺省返回 id/name 都等于路由键。</summary>
    public Func<string, LlmProviderInfo>? ProviderInfoHook { get; set; }

    /// <summary>覆盖 <see cref="ProviderRetryPolicy"/>；缺省返回 <see langword="null"/>（走常规默认值）。</summary>
    public Func<string, ResolvedRetryPolicy?>? RetryPolicyHook { get; set; }

    /// <summary>覆盖 <see cref="ResolveModelAsync"/>；缺省返回最小合法元数据。</summary>
    public Func<string, string, LlmResolvedModelInfo>? ModelHook { get; set; }

    /// <summary>覆盖 <see cref="ListModelsAsync"/>。</summary>
    public Func<string, IReadOnlyList<LlmModelInfo>>? CatalogHook { get; set; }

    /// <summary>覆盖 <see cref="ImageRequestPricing"/>。</summary>
    public ILlmImageRequestPricing? Pricing { get; set; }

    /// <summary>真正的流；缺省是一条空流（只有 <c>finish(stop)</c> 都没有，纯空）。</summary>
    public Func<GenerateOptions, IAsyncEnumerable<StreamChunk>>? StreamHook { get; set; }

    /// <summary>被 dispatch 过的请求，按顺序。</summary>
    public List<GenerateOptions> Calls { get; } = [];

    /// <summary><see cref="PrepareCallAsync"/> 被调用的次数。</summary>
    public int PrepareCalls { get; private set; }

    /// <summary>覆盖 <see cref="PrepareCallAsync"/>：用来模拟"准备阶段换了代"。</summary>
    public Func<string, string, Task<PreparedAdapterCall>>? PrepareHook { get; set; }

    /// <inheritdoc />
    public override LlmProviderInfo ProviderInfo(string provider) =>
        ProviderInfoHook?.Invoke(provider) ?? new LlmProviderInfo(provider, provider);

    /// <inheritdoc />
    public override ResolvedRetryPolicy? ProviderRetryPolicy(string provider) =>
        RetryPolicyHook?.Invoke(provider);

    /// <inheritdoc />
    public override ILlmImageRequestPricing? ImageRequestPricing(string provider, string model) => Pricing;

    /// <inheritdoc />
    public override Task<IReadOnlyList<LlmModelInfo>> ListModelsAsync(string provider) =>
        Task.FromResult(CatalogHook?.Invoke(provider) ?? (IReadOnlyList<LlmModelInfo>)[]);

    /// <inheritdoc />
    public override Task<LlmResolvedModelInfo> ResolveModelAsync(
        string provider,
        string model,
        CancellationToken signal = default) =>
        Task.FromResult(ModelHook?.Invoke(provider, model) ?? MinimalModel(provider, model));

    /// <inheritdoc />
    public override Task<PreparedAdapterCall> PrepareCallAsync(
        string provider,
        string model,
        CancellationToken signal = default)
    {
        PrepareCalls++;
        return PrepareHook is null ? base.PrepareCallAsync(provider, model, signal) : PrepareHook(provider, model);
    }

    /// <inheritdoc />
    public override IAsyncEnumerable<StreamChunk> StreamAsync(GenerateOptions options)
    {
        Calls.Add(options);
        return StreamHook is null ? StreamSources.Empty() : StreamHook(options);
    }

    /// <summary>一条最小合法元数据：id/name 对得上、没有别的声明。</summary>
    /// <param name="provider">provider 路由。</param>
    /// <param name="model">模型 id。</param>
    /// <returns>精确模型元数据。</returns>
    internal static LlmResolvedModelInfo MinimalModel(string provider, string model) => new()
    {
        Provider = provider,
        Id = model,
        Name = model,
    };
}

/// <summary>几种可复用的流来源。</summary>
internal static class StreamSources
{
    /// <summary>一条空流。</summary>
    /// <returns>什么都没产出。</returns>
    public static async IAsyncEnumerable<StreamChunk> Empty()
    {
        await Task.Yield();
        yield break;
    }

    /// <summary>按顺序产出给定的 chunk。</summary>
    /// <param name="chunks">要产出的 chunk。</param>
    /// <returns>chunk 流。</returns>
    public static async IAsyncEnumerable<StreamChunk> Yield(params StreamChunk[] chunks)
    {
        foreach (var chunk in chunks)
        {
            await Task.Yield();
            yield return chunk;
        }
    }

    /// <summary>先产出一个 chunk，再抛。</summary>
    /// <param name="first">先交出的 chunk。</param>
    /// <param name="error">之后抛出的异常。</param>
    /// <returns>chunk 流（会在中途失败）。</returns>
    public static async IAsyncEnumerable<StreamChunk> ThrowAfter(StreamChunk first, Exception error)
    {
        await Task.Yield();
        yield return first;
        throw error;
    }

    /// <summary>一条会在被释放时置位的流：用来证明"消费方提前退出时内层被收掉了"。</summary>
    /// <param name="disposed">释放时置 true。</param>
    /// <param name="chunks">在释放之前一直重复产出的 chunk。</param>
    /// <returns>chunk 流。</returns>
    public static async IAsyncEnumerable<StreamChunk> ObservingDispose(Action disposed, params StreamChunk[] chunks)
    {
        try
        {
            while (true)
            {
                foreach (var chunk in chunks)
                {
                    await Task.Yield();
                    yield return chunk;
                }
            }
        }
        finally
        {
            disposed();
        }
    }
}

/// <summary>测试用的流消费工具。</summary>
internal static class Streams
{
    /// <summary>把一个 chunk 流收成列表。</summary>
    /// <param name="stream">流。</param>
    /// <returns>全部 chunk。</returns>
    public static async Task<List<StreamChunk>> CollectAsync(IAsyncEnumerable<StreamChunk> stream)
    {
        var chunks = new List<StreamChunk>();
        await foreach (var chunk in stream)
        {
            chunks.Add(chunk);
        }

        return chunks;
    }

    /// <summary>只取前若干个 chunk 然后停下（模拟消费方提前 break）。</summary>
    /// <param name="stream">流。</param>
    /// <param name="count">要取几个。</param>
    /// <returns>取到的 chunk。</returns>
    public static async Task<List<StreamChunk>> TakeAsync(IAsyncEnumerable<StreamChunk> stream, int count)
    {
        var chunks = new List<StreamChunk>();
        await foreach (var chunk in stream)
        {
            chunks.Add(chunk);
            if (chunks.Count == count)
            {
                break;
            }
        }

        return chunks;
    }
}

/// <summary>测试夹具：一个根上下文加一个挂在上面的运行时。</summary>
internal sealed class LlmFixture : IDisposable
{
    /// <summary>建一个全新的根上下文与运行时。</summary>
    public LlmFixture()
    {
        Context = new Context();
        Runtime = new LlmRuntime(Context);
    }

    /// <summary>根上下文。</summary>
    public Context Context { get; }

    /// <summary>被测试的运行时。</summary>
    public LlmRuntime Runtime { get; }

    /// <summary>建一条最小请求。</summary>
    /// <param name="provider">provider 路由。</param>
    /// <param name="model">模型 id。</param>
    /// <param name="messages">消息；缺省是一条空文本的用户消息。</param>
    /// <returns>请求。</returns>
    public static GenerateOptions Request(
        string provider = "p",
        string model = "m",
        IReadOnlyList<IRequestMessage>? messages = null) => new()
        {
            Provider = provider,
            Model = model,
            Messages = messages ?? [new RequestUserInput([new TextBlock("hi")])],
        };

    /// <inheritdoc />
    /// <remarks>
    /// <see cref="Fiber.DisposeAsync"/> 是异步的，而 <c>using</c> 是同步的。
    /// 这里阻塞等它：卸载路径上没有任何"等调用方放锁"的环节（清理全是同步的
    /// <see cref="Dsh.Cordis.Effect.Disposer"/>），所以不会死锁。
    /// </remarks>
    public void Dispose() => Context.Fiber.DisposeAsync().GetAwaiter().GetResult();
}
