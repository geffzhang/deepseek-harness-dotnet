namespace Dsh.Acp.Tests;

using Dsh.AgentLoop;
using Dsh.Ai;
using Dsh.Session;

/// <summary>
/// 恢复 ACP 会话时的路由还原（上游 <c>packages/acp/acp/src/session.ts:78-92</c> 的
/// <c>selectionFor</c>；对应 <c>bridge.spec.ts</c> 第 302／317 条 <c>it</c>；
/// <c>Dsh.Acp</c> 第十二格）。
/// </summary>
/// <remarks>
/// <para>
/// <b>选片与判重：</b> §440 尾主推荐量的 <c>session.ts</c>（566 行）主体是
/// <c>AcpSession</c> 类（prompt 准入／回合结算／取消／teardown），需 cordis／
/// agent／mcp-client／token-meter 四包叠加；但其中 <c>selectionFor</c> 这一个
/// 纯函数**零新增依赖**——它的输入只有 <c>Session.RequestHeader()</c> 返回的
/// <see cref="EpochHeader"/>（本仓已在场）与 <c>EpochHeader.AdapterDefaults</c>。
/// ⇒ 本片只落它，<c>AcpSession</c> 类<b>不提供方法、不假装成功</b>。
/// </para>
/// <para>
/// <b>⚠️ 判重：</b> 全仓 <c>src/</c>／<c>test/</c> 里 <c>selectionFor</c>／
/// <c>AcpSession</c>／<c>fallbackSelection</c> 零引用；<c>Dsh.Acp</c> 里
/// <c>ReasoningEffort</c> 只出现在 <c>AcpModelControl.cs</c>（那是配置投影与
/// 变更面，§437–§439），<b>不是</b>同一观察点——那条面读的是"当前选择"，
/// 本条读的是"从日志恢复的路由"。
/// </para>
/// <para>
/// <b>⚠️ 否定断言必配成功路径正对照：</b> 每个"应当退回／应当不带推理强度"的
/// 档都配一条"应当保留／应当带推理强度"的对照档。
/// </para>
/// </remarks>
public sealed class AcpSessionSelectionTests
{
    private static EpochHeader Header(
        string provider,
        string model,
        string? effort = null,
        bool materialized = false) => new()
    {
        Config = new LlmCallConfig
        {
            Provider = provider,
            Model = model,
            ReasoningEffort = effort is null ? null : new ReasoningEffortId(effort),
        },
        AdapterDefaults = materialized
            ? new LlmCallConfigAdapterDefaults { ReasoningEffort = true, MaxTokens = true }
            : null,
    };

    private static ModelSelection Selection(string provider, string model, string? effort = null) => new()
    {
        Provider = provider,
        Model = model,
        ReasoningEffort = effort is null ? null : new ReasoningEffortId(effort),
    };

    /// <summary>
    /// 一比一 <c>bridge.spec.ts:302</c>：日志里没有请求头时整条退回部署配置。
    /// </summary>
    [Fact]
    public void FallsBackToTheDeploymentSelectionWhenNoRequestHeaderWasLogged()
    {
        var fallback = Selection("deployment", "default-model");

        var restored = AcpSessionSelection.Restore(null, fallback);

        Assert.NotNull(restored);
        Assert.Equal("deployment", restored!.Provider);
        Assert.Equal("default-model", restored.Model);
        Assert.Null(restored.ReasoningEffort);

        // 正对照：日志里有请求头时，路由取自日志而不是部署配置。
        var fromLog = AcpSessionSelection.Restore(Header("logged", "logged-model"), fallback);
        Assert.NotNull(fromLog);
        Assert.Equal("logged", fromLog!.Provider);
        Assert.Equal("logged-model", fromLog.Model);
    }

    /// <summary>
    /// 日志里没有请求头、部署配置也没有 ⇒ 两边都没有 ⇒ 没有路由。
    /// </summary>
    [Fact]
    public void HasNoSelectionWhenNeitherTheLogNorTheDeploymentHasOne()
    {
        Assert.Null(AcpSessionSelection.Restore(null, null));
    }

    /// <summary>
    /// 一比一 <c>bridge.spec.ts:317</c>：日志里显式选过的推理强度原样恢复。
    /// </summary>
    [Fact]
    public void RestoresAnExplicitlySelectedReasoningEffort()
    {
        var restored = AcpSessionSelection.Restore(
            Header("logged", "logged-model", "low"),
            Selection("deployment", "default-model"));

        Assert.NotNull(restored);
        Assert.Equal("logged", restored!.Provider);
        Assert.Equal("logged-model", restored.Model);
        Assert.NotNull(restored.ReasoningEffort);
        Assert.Equal(new ReasoningEffortId("low"), restored.ReasoningEffort);
    }

    /// <summary>
    /// 日志里的请求头没有推理强度 ⇒ 恢复出的路由也不带（走模型自己的默认）。
    /// </summary>
    [Fact]
    public void RestoresTheRouteWithoutReasoningEffortWhenTheLogHasNone()
    {
        var restored = AcpSessionSelection.Restore(
            Header("logged", "logged-model"),
            Selection("deployment", "default-model", "high"));

        Assert.NotNull(restored);
        Assert.Equal("logged", restored!.Provider);
        Assert.Equal("logged-model", restored.Model);

        // 关键：部署配置的 effort **不能**渗进来。
        Assert.Null(restored.ReasoningEffort);
    }

    /// <summary>
    /// 日志里的推理强度是**适配器物化**的 ⇒ 恢复时不带它。
    /// </summary>
    /// <remarks>
    /// 那档强度属于日志里那次调用的适配器默认值，不是用户选的；恢复成"用户选的低档"
    /// 是编造出一档不存在的选择。
    /// </remarks>
    [Fact]
    public void DropsAnAdapterMaterializedReasoningEffort()
    {
        var restored = AcpSessionSelection.Restore(
            Header("logged", "logged-model", "low", materialized: true),
            Selection("deployment", "default-model"));

        Assert.NotNull(restored);
        Assert.Equal("logged", restored!.Provider);
        Assert.Equal("logged-model", restored.Model);
        Assert.Null(restored.ReasoningEffort);

        // 正对照：同一份 effort，但**没有**适配器物化标记 ⇒ 必须带回来。
        var explicitEffort = AcpSessionSelection.Restore(
            Header("logged", "logged-model", "low"),
            Selection("deployment", "default-model"));
        Assert.NotNull(explicitEffort);
        Assert.NotNull(explicitEffort!.ReasoningEffort);
        Assert.Equal(new ReasoningEffortId("low"), explicitEffort.ReasoningEffort);
    }

    /// <summary>
    /// 适配器只物化了 token 上限、没物化推理强度 ⇒ 推理强度仍要恢复。
    /// </summary>
    [Fact]
    public void KeepsTheReasoningEffortWhenOnlyTokenLimitsWereMaterialized()
    {
        var restored = AcpSessionSelection.Restore(
            Header("logged", "logged-model", "medium"),
            Selection("deployment", "default-model"));

        Assert.NotNull(restored);
        Assert.NotNull(restored!.ReasoningEffort);
        Assert.Equal(new ReasoningEffortId("medium"), restored.ReasoningEffort);
    }

    /// <summary>
    /// 恢复出的路由与日志里的 provider／model 逐字相同，且不改动原对象。
    /// </summary>
    [Fact]
    public void RestoresTheLoggedRouteVerbatimWithoutMutatingTheLoggedHeader()
    {
        var header = Header("logged", "logged-model", "high");

        var restored = AcpSessionSelection.Restore(header, null);

        Assert.NotNull(restored);
        Assert.Equal("logged", restored!.Provider);
        Assert.Equal("logged-model", restored.Model);
        Assert.NotNull(restored.ReasoningEffort);
        Assert.Equal(new ReasoningEffortId("high"), restored.ReasoningEffort);

        // 原请求头不能被恢复过程改动。
        Assert.Equal("logged", header.Config.Provider);
        Assert.NotNull(header.Config.ReasoningEffort);
        Assert.Equal(new ReasoningEffortId("high"), header.Config.ReasoningEffort);
    }
}
