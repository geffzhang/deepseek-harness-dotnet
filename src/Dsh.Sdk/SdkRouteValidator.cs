namespace Dsh.Sdk;

/// <summary>
/// 上游 `packages/sdk/server/src/server.ts:170-181` 的
/// `hasAdapterFor(provider)` → `ctx.plugin(LlmDeepSeek)` →
/// `llm.resolveCallConfig({provider, model, reasoningEffort, maxTokens})`
/// 的**依赖倒置接缝**。
/// </summary>
/// <remarks>
/// <para>
/// ⚠️ **【§395】§391 的旧判断被证伪**：当时写「本仓虽有 `LlmRuntime`，但
/// 『按 SDK 参数解析并验证一条可用路由』这条入口尚未落地」。实测
/// `src/Dsh.Llm/LlmRuntime.cs:664` 的 `ResolveCallConfigAsync(LlmCallConfig)` 已经完整落地：
/// `Registration(provider)` 缺适配器抛 `no adapter registered for provider "X"`，
/// `ResolveModelInfoAsync` 把适配器的 `model unavailable` 原样透传，
/// `ResolveCallWithInfo` 抛 `does not support reasoning effort "X"` —— 正好对上
/// 上游 `server.spec.ts:1083` / `:1152` / `:1172` 三条判据。
/// </para>
/// <para>
/// **本片只落 SDK 侧的线边界契约，不真接 `LlmRuntime`**：真接线要在宿主侧注入
/// `Context` + `LlmRuntime` + 已注册的适配器，并给 `Dsh.Sdk` 加
/// `Dsh.Llm`／`Dsh.Cordis`／`Dsh.Ai` 三个引用；按 §356「输入缺口不硬接」留给下一片。
/// 判据用 recording 委托走帧层真入口，钉的是「校验收到了什么、什么时候校验、
/// 失败后状态与后续请求怎样」，**不是**重判 `Dsh.Llm.Tests` 已有的 16 条单元判据
/// （§198「单元判据 ≠ 入口判据」）。
/// </para>
/// <para>
/// ⚠️ **过渡落点**：校验器在 `SdkInitializeHandler` 上是**可选**的，省略时跳过校验
/// （既有 12 条判据都走无校验器档，断言逐字不改）。这不等于「校验可以永远缺席」：
/// 真接线片要把它改成必需，并按上游 `:364` 的 fail-loud 模式处理缺席。
/// 形状差与迁移条件见 `N018`。
/// </para>
/// </remarks>
public interface ISdkRouteValidator
{
    /// <summary>
    /// 在写配置快照与置 `Initialized` **之前**校验一条精确路由；
    /// 失败时抛出的异常由帧层原样写成 `-32603`，不包装、不吞。
    /// </summary>
    /// <param name="route">归一后的 cwd 与线边界参数组成的路由快照。</param>
    Task ValidateAsync(SdkInitializeRoute route);
}
