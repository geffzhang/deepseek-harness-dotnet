namespace Dsh.Ai;

/// <summary>一次已绑定到"某一代适配器"的模型解析结果，连同它的 dispatch 入口。</summary>
/// <param name="Model">与 <see cref="StreamAsync"/> 同一代适配器给出的精确元数据。</param>
/// <param name="StreamAsync">通过那一代适配器 dispatch，不重读动态连接事实。</param>
/// <remarks>
/// <b>为什么要成对返回：</b>动态适配器（比如会跟着设置变化重建内部的 DeepSeek）如果
/// "先解析能力、再 dispatch"，中间的设置变化会把一代的能力和另一代的端点拼在一起。
/// 这个记录就是那道接缝：两半来自同一次捕获。
/// </remarks>
public sealed record PreparedAdapterCall(
    LlmResolvedModelInfo Model,
    Func<GenerateOptions, IAsyncEnumerable<StreamChunk>> StreamAsync);

/// <summary>provider wire 适配器：把 harness 的消息与流词汇换成某个 provider 的线格式。</summary>
/// <remarks>
/// <para>
/// 用 <c>ctx.llm.RegisterAdapter(providers, adapter)</c> 注册实现。**每个 provider HTTP 请求
/// 都必须带上归属头**（<see cref="AppIdentities.AttributionHeaders"/>）——在真实请求上加，
/// 或者在库的 header 钩子上加，两种做法都算满足契约。
/// </para>
/// <para>
/// <b>唯一必须实现的是 <see cref="StreamAsync"/>。</b> 其余六个方法都有"什么都不声明"的默认实现，
/// 这是刻意的：一个只做纯文本单模型的路由不该被迫回答计价、发现、推理强度这些它真的没有的问题。
/// 反过来说，**默认值不是占位而是承诺**——
/// <see cref="ProviderInfo"/> 默认返回的 id 必须等于路由键，否则注册会被拒。
/// </para>
/// </remarks>
public abstract class LlmAdapter
{
    /// <summary>描述本适配器拥有的一条 provider 路由。</summary>
    /// <param name="provider">注册时给本实例的一条路由。</param>
    /// <returns>脱离的展示元数据；其 id 必须等于 <paramref name="provider"/>。</returns>
    public virtual LlmProviderInfo ProviderInfo(string provider) => new(provider, provider);

    /// <summary>返回这条路由捕获的重试策略。</summary>
    /// <param name="provider">注册时给本实例的一条路由。</param>
    /// <returns>已解析策略；<see langword="null"/> 表示用常规默认值。</returns>
    public virtual ResolvedRetryPolicy? ProviderRetryPolicy(string provider) => null;

    /// <summary>解析一条精确模型路由的 provider 侧请求图片计价。</summary>
    /// <param name="provider">注册时给本实例的一条路由。</param>
    /// <param name="model">精确模型 id。</param>
    /// <returns>路由自有的图片计价；不声明时为 <see langword="null"/>。</returns>
    /// <remarks>
    /// 缺省声明"没有"，于是消费方退回自己的中立估算。
    /// <b>实现必须同步、不做 I/O</b>——token 计量器每次测量都会解析它。
    /// </remarks>
    public virtual ILlmImageRequestPricing? ImageRequestPricing(string provider, string model) => null;

    /// <summary>解析本适配器发给模型的图片尺寸与字节目标。</summary>
    /// <param name="provider">已注册的 provider 路由。</param>
    /// <param name="model">精确模型 id。</param>
    /// <param name="image">正在解析请求投影的归一化图片。</param>
    /// <returns>与请求序列化使用**同一个**目标（provider 内部处理之前）。</returns>
    /// <remarks>
    /// 缺省"原样保留归一化后的图片"。只有会缩放的适配器才覆盖它，
    /// 且必须与序列化侧用的是同一份——两处各算一次会让账单和实际上线内容脱节。
    /// </remarks>
    public virtual ImageRequestTarget ImageRequestTarget(string provider, string model, ImageAttachmentRef image)
    {
        ArgumentNullException.ThrowIfNull(image);
        return new ImageRequestTarget(image.Width, image.Height, image.Bytes);
    }

    /// <summary>列出本适配器当前能为一条路由公布的模型。</summary>
    /// <param name="provider">本适配器拥有的一条 provider 路由。</param>
    /// <returns>按适配器偏好排序的可发现模型。</returns>
    /// <remarks>
    /// 核心路由接受未列出的模型 id；**目录驱动的入口**（图形界面等）才要求成员资格。
    /// 基础的空目录意味着"图形界面里选不到任何模型"，这对于没有静态模型表的路由是正确的。
    /// </remarks>
    public virtual Task<IReadOnlyList<LlmModelInfo>> ListModelsAsync(string provider) =>
        Task.FromResult<IReadOnlyList<LlmModelInfo>>([]);

    /// <summary>解析一条精确模型上所有可得的元数据。</summary>
    /// <param name="provider">本适配器拥有的一条 provider 路由。</param>
    /// <param name="model">精确模型 id。</param>
    /// <param name="signal">这次精确模型查询的取消；异步实现必须及时收尾。</param>
    /// <returns>provider/模型身份，外加可得的上下文、调用默认值与推理元数据。</returns>
    /// <remarks>
    /// 这个查询与建议性的目录**无关**，也不校验请求路由：
    /// 目录是"界面上能选什么"，这里是"这条路由的真相是什么"。
    /// </remarks>
    public virtual Task<LlmResolvedModelInfo> ResolveModelAsync(
        string provider,
        string model,
        CancellationToken signal = default) =>
        Task.FromResult(new LlmResolvedModelInfo { Provider = provider, Id = model, Name = model });

    /// <summary>把精确模型元数据与之后的请求 dispatch 绑定到同一代适配器。</summary>
    /// <param name="provider">已注册的 provider 路由。</param>
    /// <param name="model">精确模型 id。</param>
    /// <param name="signal">模型解析的取消。</param>
    /// <returns>模型元数据与一个"单代"的流入口。</returns>
    /// <remarks>
    /// <b>动态适配器要覆盖它。</b> 缺省实现把两半都委托给本实例，
    /// 对"设置变了也不重建内部"的适配器（比如纯直接 fetch 的那种）已经足够。
    /// </remarks>
    public virtual async Task<PreparedAdapterCall> PrepareCallAsync(
        string provider,
        string model,
        CancellationToken signal = default)
    {
        var resolved = await ResolveModelAsync(provider, model, signal).ConfigureAwait(false);
        return new PreparedAdapterCall(resolved, StreamAsync);
    }

    /// <summary>把一次模型调用流式输出成原始 chunk。**唯一必须实现的方法。**</summary>
    /// <param name="options">已完整装配的请求；实现必须尊重 <see cref="GenerateOptions.Signal"/>。</param>
    /// <returns>遵守 <see cref="StreamChunk"/> 上那份契约的 chunk 流。</returns>
    /// <remarks>
    /// 实现**可以**抛异常：<c>LlmRuntime.StreamAsync()</c> 会把它归一化成终态
    /// <c>error</c> 或 <c>aborted</c> 的 finish chunk 再交给消费方。
    /// 反过来说，适配器不需要自己生产"失败"chunk——它只要抛。
    /// </remarks>
    public abstract IAsyncEnumerable<StreamChunk> StreamAsync(GenerateOptions options);
}
