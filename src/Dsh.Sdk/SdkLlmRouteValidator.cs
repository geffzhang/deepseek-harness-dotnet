using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Llm;

namespace Dsh.Sdk;

/// <summary>
/// 上游 `packages/sdk/server/src/server.ts:170-181` 的 `initialize` B 半边的**真实落点**：
/// 把 <see cref="ISdkRouteValidator"/> 这条依赖倒置接缝接到进程内的 <see cref="LlmRuntime"/>。
/// </summary>
/// <remarks>
/// <para>
/// §395 只落了 SDK 侧的线边界契约（可选校验器、失败回滚、异常原样透传），校验器本身
/// 是判据里的 recording 替身；本片补上真正会读 `llm` 服务、解析精确路由的那个实现。
/// 上游 `server.ts:422` 的 `hasAdapterFor` 也在这里逐字落地：
/// `ctx.get('llm')?.listProviders().some(entry =&gt; entry.id === provider) ?? false`。
/// </para>
/// <para>
/// ⚠️ **仍然没落的那一格**：上游在 `provider === 'deepseek-official'` 且没有适配器时会
/// `await this.ctx.plugin(LlmDeepSeek)` 动态装载 DeepSeek 插件。本仓的插件动态装载与
/// `LlmDeepSeek` 本体仍是 `N016` 的 `gap`，所以这里**不假装装载成功**：一律以
/// `no adapter registered for provider "..."` 显式失败。这是 fail-loud，不是静默降级。
/// </para>
/// <para>
/// ⚠️ **形状差（见 `N019`）**：`SdkInitializeRoute.MaxTokens` 是线边界上的安全整数
/// （`long?`，上界 2^53-1），而 `LlmCallConfig.MaxTokens` 是 `int?`。越界值不能截断、
/// 不能夹逼、不能悄悄丢掉 —— 显式拒绝，且拒绝发生在任何模型解析之前。
/// 上游 JS number 没有这层界限，所以这不是一比一，按 §198 改钉等价后果。
/// </para>
/// <para>
/// 解析结果按上游 `:175` 一样**不落到 handler 状态里**：`await llm.resolveCallConfig(...)`
/// 只是校验，真正的配置快照由 `SdkInitializeHandler` 在校验通过后自己写。
/// </para>
/// </remarks>
public sealed class SdkLlmRouteValidator : ISdkRouteValidator
{
    private const string MaxTokensRangeMessage =
        "initialize maxTokens exceeds the LlmCallConfig.MaxTokens range";

    private readonly Context _ctx;

    /// <summary>绑定一个能读到 `llm` 服务的挂载上下文；服务可以晚于校验器出现。</summary>
    /// <param name="ctx">根上下文或它的子上下文。</param>
    public SdkLlmRouteValidator(Context ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        _ctx = ctx;
    }

    /// <summary>
    /// 上游 `server.ts:422` 的 `hasAdapterFor(provider)`。服务缺席时返回
    /// <see langword="false"/>，不抛异常（`server.spec.ts:1172` 那一格）。
    /// </summary>
    /// <param name="provider">provider 路由键。</param>
    /// <returns>当前注册表里有没有这条路由的适配器。</returns>
    public bool HasAdapterFor(string provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        var llm = _ctx.Get<LlmRuntime>(LlmRuntime.ServiceName);
        return llm is not null
            && llm.ListProviders().Any(info => string.Equals(info.Id, provider, StringComparison.Ordinal));
    }

    /// <inheritdoc />
    public async Task ValidateAsync(SdkInitializeRoute route)
    {
        ArgumentNullException.ThrowIfNull(route);

        // 上游 :170-175：先读注册表。没有适配器就显式失败；DeepSeek 的动态装载
        // 仍是 N016 的 gap，不在这里伪造一条能用的路由。
        // ⚠️ 校验路径本身也读 HasAdapterFor —— 它不是只给判据看的展示方法。
        if (!HasAdapterFor(route.Provider))
        {
            throw new LlmError(
                "no adapter registered for provider \"" + route.Provider + "\"",
                LlmServiceErrorCodes.NoAdapter);
        }

        var llm = _ctx.Get<LlmRuntime>(LlmRuntime.ServiceName)
            ?? throw new InvalidOperationException("SDK initialize requires the llm service");

        int? maxTokens = null;
        if (route.MaxTokens is { } amount)
        {
            if (amount > int.MaxValue)
            {
                throw new ArgumentException(MaxTokensRangeMessage);
            }
            maxTokens = (int)amount;
        }

        ReasoningEffortId? effort = route.ReasoningEffort is null
            ? null
            : new ReasoningEffortId(route.ReasoningEffort);

        var config = new LlmCallConfig
        {
            Provider = route.Provider,
            Model = route.Model,
            ReasoningEffort = effort,
            MaxTokens = maxTokens,
        };

        // Registration / ResolveModelInfoAsync / ResolveCallWithInfo 的失败消息
        // 逐字透传到 wire 的 -32603，不在这里包装、不吞、不改一个字。
        await llm.ResolveCallConfigAsync(config);
    }
}
