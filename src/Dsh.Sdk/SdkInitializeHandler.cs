using System.Text.Json.Nodes;
using Dsh.Sdk.Protocol;

namespace Dsh.Sdk;

/// <summary>
/// 上游 `packages/sdk/server/src/server.ts:155-189` 的 `initialize` 第一格：
/// 线边界参数校验、路径归一、配置快照与线稳定的 serverInfo。
/// </summary>
/// <remarks>
/// <para>
/// **按 §356 只落零依赖的那半边**。上游 `initialize` 后半段还要
/// `hasAdapterFor(provider)` → `ctx.plugin(LlmDeepSeek)` →
/// `llm.resolveCallConfig({provider, model, reasoningEffort, maxTokens})`，
/// 这三步分别依赖适配器注册表、插件装载与调用配置解析；本仓虽有
/// `LlmRuntime`，但「按 SDK 参数解析并验证一条可用路由」这条入口尚未落地，
/// 硬接会同时踩多个缺口 ⇒ 本片跳过，并在 `N016` 里如实记 `gap`。
/// </para>
/// <para>
/// **过渡落点（§391 时点陈述，按 §337 留作历史）**：类型在 `Dsh.Sdk` 命名空间、
/// 文件暂放 `Dsh.Sdk.Protocol` 程序集，目的是复用既有帧层夹具做真入口判据，
/// 不为一个 handler 先造第二个工程与重复的测试脚手架；`Dsh.Sdk` 服务层工程开工时
/// 把文件整体迁过去即可，命名空间不用改。⚠️ 因此「`Dsh.Sdk`／`Dsh.Acp` 服务层
/// 0 个工程」这一事实本片**没有改变**。
/// </para>
/// <para>
/// ⚠️ **【§392 时效标注】上一段已兑现**：文件已整体迁到 `src/Dsh.Sdk/`，
/// 命名空间 `Dsh.Sdk` 一字未改；判据同步迁到 `test/Dsh.Sdk.Tests/`，
/// 帧层夹具按最小面复制一份（跨程序集 `internal` 不可复用）。
/// 从 §392 起「`Dsh.Sdk` 服务层 0 个工程」不再成立（`Dsh.Acp` 仍是 0 个工程）。
/// 本片是**纯迁移**：行为、类型名、七格 fail-loud 与四条判据的断言逐字未改。
/// </para>
/// <para>
/// 七个 <see cref="ISdkRequestHandlers"/> 方法里只有 `InitializeAsync` 有真实实现；
/// 其余六格显式抛 <see cref="NotSupportedException"/> 而不是静默返回成功，
/// 由 `N016` 逐格记账。
/// </para>
/// </remarks>
public sealed class SdkInitializeHandler : ISdkRequestHandlers
{
    /// <summary>线上的 wire-stable 服务名。</summary>
    public const string ServerName = "deepseek-harness-sdk-runtime";

    /// <summary>线上的服务版本。</summary>
    public const string ServerVersion = "0.0.1";

    // JS `Number.isSafeInteger` 的上界 2^53 - 1。
    private const long MaxSafeInteger = 9007199254740991L;

    private string _cwd = string.Empty;
    private string _provider = string.Empty;
    private string _model = string.Empty;
    private string? _reasoningEffort;
    private long? _maxTokens;

    /// <summary>是否完成过一次成功的 initialize。</summary>
    public bool Initialized { get; private set; }

    /// <summary>最近一次成功 initialize 保存下来的路由快照。</summary>
    public SdkInitializeRoute Route =>
        new(_cwd, _provider, _model, _reasoningEffort, _maxTokens);

    /// <inheritdoc />
    public Task<JsonNode?> InitializeAsync(JsonObject parameters)
    {
        // 上游 :156-159：`reasoningEffort` 缺省合法，给了就必须是非空字符串。
        string? reasoningEffort = null;
        if (parameters["reasoningEffort"] is JsonNode effort)
        {
            if (effort is not JsonValue value
                || !value.TryGetValue<string>(out var text)
                || text.Length == 0)
            {
                throw new ArgumentException(
                    "initialize reasoningEffort must be a non-empty string");
            }
            reasoningEffort = text;
        }

        // 上游 :160-163：`maxTokens` 缺省合法，给了就必须是正的安全整数。
        long? maxTokens = null;
        if (parameters["maxTokens"] is JsonNode tokens)
        {
            if (tokens is not JsonValue value
                || !value.TryGetValue<long>(out var amount)
                || amount <= 0
                || amount > MaxSafeInteger)
            {
                throw new ArgumentException(
                    "initialize maxTokens must be a positive safe integer");
            }
            maxTokens = amount;
        }

        // `resolve(params.cwd)` 的等价物；上游对 cwd/provider/model 没有额外校验，
        // 本仓用 fail-loud 的字符串读取挡住畸形帧（形状差见 `N016`）。
        var cwd = Path.GetFullPath(RequiredString(parameters, "cwd"));
        var provider = RequiredString(parameters, "provider");
        var model = RequiredString(parameters, "model");

        _cwd = cwd;
        _provider = provider;
        _model = model;
        _reasoningEffort = reasoningEffort;
        _maxTokens = maxTokens;
        Initialized = true;

        return Task.FromResult<JsonNode?>(new JsonObject
        {
            ["serverInfo"] = new JsonObject
            {
                ["name"] = ServerName,
                ["version"] = ServerVersion,
            },
        });
    }

    private static string RequiredString(JsonObject parameters, string key) =>
        parameters[key] is JsonValue value && value.TryGetValue<string>(out var text)
            ? text
            : throw new ArgumentException("initialize requires a string " + key);

    // ── 以下六格仍是 `N016` 的 gap：显式 fail-loud，绝不静默返回成功 ──

    /// <inheritdoc />
    public Task<JsonNode?> SessionPromptAsync(JsonObject _) =>
        throw new NotSupportedException("session/prompt handler is not implemented (N016)");

    /// <inheritdoc />
    public Task<JsonNode?> SessionResumeAsync(string _) =>
        throw new NotSupportedException("session/resume handler is not implemented (N016)");

    /// <inheritdoc />
    public Task<JsonNode?> SessionWaitAsync(string _) =>
        throw new NotSupportedException("session/wait handler is not implemented (N016)");

    /// <inheritdoc />
    public Task<JsonNode?> GetWorkingDirectoryAsync(string _) =>
        throw new NotSupportedException("working-directory get handler is not implemented (N016)");

    /// <inheritdoc />
    public Task<JsonNode?> SetWorkingDirectoryAsync(string _, string __) =>
        throw new NotSupportedException("working-directory set handler is not implemented (N016)");

    /// <inheritdoc />
    public Task<JsonNode?> ShutdownAsync() =>
        throw new NotSupportedException("shutdown handler is not implemented (N016)");
}

/// <summary>一次成功 initialize 保存下来的 SDK 路由配置快照。</summary>
public sealed record SdkInitializeRoute(
    string Cwd,
    string Provider,
    string Model,
    string? ReasoningEffort,
    long? MaxTokens);
