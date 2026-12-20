namespace Dsh.Acp.Tests;

using Dsh.AgentLoop;
using Dsh.Ai;

/// <summary>
/// ACP 配置选项的变更面（上游 <c>model-control.ts::set/serialize</c> 与
/// <c>model-control.spec.ts</c> 第 1／4／5 条 <c>it</c>；<c>Dsh.Acp</c> 第九格）。
/// </summary>
/// <remarks>
/// <para>
/// <b>选片与判重：</b> §437 尾主推荐量 <c>set()</c> 变更面。扫全仓确认
/// <c>AcpModelConfigError</c>／<c>serialize</c>／<c>unknown model option</c> 零引用。
/// ⚠️ 按 §198「旧理由过时 ⇒ 结论要重判」：§437 曾因「不落 <c>set()</c>」把
/// 上游 <c>state()</c> 的 <c>Map&lt;value, ModelSelection&gt;</c> 收成
/// <c>HashSet&lt;string&gt;</c> 键集合；本片落 <c>set()</c> 后它有了消费者，
/// 生产代码已改回字典，<c>OptionsAsync</c> 的语义与 §437 判据全部不变。
/// </para>
/// <para>
/// <b>⚠️ 形状差按 §198 改钉等价后果、不新增号：</b> 上游 <c>set(configId, value)</c>
/// 的 <c>value: unknown</c> 在本仓是 <c>object?</c>（否则造不出 <c>false</c> 档）；
/// 上游 <c>serialize</c> 的 <c>tail.then(...)</c> 链在本仓是
/// <c>ContinueWith</c>＋<c>Unwrap</c> 的 <c>Task</c> 链（临时探针实测按接收顺序、
/// 拒绝后队列仍恢复）；可选 <c>signal</c> 已在 §1095 透传，<c>pinTurn</c>／
/// <c>releaseTurn</c> 已在 §1076、<c>install()</c> 已在 §1075 落地。
/// </para>
/// <para>
/// <b>⚠️ 否定断言必配成功路径正对照：</b> 每个拒绝档都在同一夹具上再发一次
/// 合法变更，确认真能改状态；并发档另配「拒绝后不楔住」的后续成功档。
/// </para>
/// </remarks>
public sealed class AcpModelSetTests
{
    private const string MockValue = "[\"mock\",\"mock\"]";
    private const string OtherValue = "[\"other\",\"alt\"]";

    private static ModelSelection Route(
        string provider = "mock",
        string model = "mock",
        string? effort = null) => new()
        {
            Provider = provider,
            Model = model,
            ReasoningEffort = effort is null ? null : new ReasoningEffortId(effort),
        };

    private sealed class Rig
    {
        public IReadOnlyList<LlmProviderInfo> Providers =
            [new LlmProviderInfo("mock", "Mock"), new LlmProviderInfo("other", "Other")];

        public ReasoningEffortId? DefaultEffort;

        public Func<ModelSelection, ValueTask<LlmCallConfig>>? CallOverride;
        public Func<string, string, ValueTask<LlmResolvedModelInfo>>? InfoOverride;

        public static LlmCallConfig Echo(ModelSelection selection) => new()
        {
            Provider = selection.Provider,
            Model = selection.Model,
            ReasoningEffort = selection.ReasoningEffort,
        };

        public ValueTask<IReadOnlyList<LlmModelInfo>> ListModels(string provider)
        {
            return new ValueTask<IReadOnlyList<LlmModelInfo>>(
                new[]
                {
                    new LlmModelInfo
                    {
                        Provider = provider,
                        Id = provider == "mock" ? "mock" : "alt",
                        Name = provider == "mock" ? "Mock" : "Alternative",
                    },
                });
        }

        public ValueTask<LlmCallConfig> ResolveCallConfig(
            ModelSelection selection, CancellationToken cancellationToken) =>
            CallOverride is not null
                ? CallOverride(selection)
                : new ValueTask<LlmCallConfig>(Echo(selection));

        public ValueTask<LlmResolvedModelInfo> ResolveModelInfo(
            string provider, string model, CancellationToken cancellationToken)
        {
            if (InfoOverride is not null)
            {
                return InfoOverride(provider, model);
            }

            return new ValueTask<LlmResolvedModelInfo>(new LlmResolvedModelInfo
            {
                Provider = provider,
                Id = model,
                Name = model,
                Reasoning = new LlmModelReasoningInfo(
                    [
                        new LlmReasoningEffortInfo(new ReasoningEffortId("low"), "Low"),
                        new LlmReasoningEffortInfo(new ReasoningEffortId("high"), "High"),
                    ],
                    DefaultEffort),
            });
        }

        public AcpModelCatalog Catalog => new(
            () => Providers, ListModels, ResolveCallConfig, ResolveModelInfo);

        public AcpModelControl Control(ModelSelection? initial) => new(Catalog, initial);
    }

    private static AcpReasoningConfigOption ReasoningOf(
        IReadOnlyList<AcpConfigOption> options) =>
        Assert.IsType<AcpReasoningConfigOption>(options[1]);

    /// <summary>
    /// 一比一 <c>model-control.spec.ts:39-43</c>：非字符串值在任何变更之前被拒，
    /// 缺席路由也拒绝；正对照把 <c>selection.current</c> 设上后真能切换。
    /// </summary>
    [Fact]
    public async Task RejectsNonSelectValuesAndAnAbsentRouteBeforeMutation()
    {
        var rig = new Rig();
        var control = rig.Control(null);

        var wrongType = await Assert.ThrowsAsync<AcpModelConfigException>(
            () => control.SetAsync("model", false).AsTask());
        Assert.Contains("model requires a select value", wrongType.Message);

        var absent = await Assert.ThrowsAsync<AcpModelConfigException>(
            () => control.SetAsync("model", MockValue).AsTask());
        Assert.Contains("this session has no model selection", absent.Message);
        Assert.Null(control.Selection.Current);

        // 正对照：设上路由后用已广告的值真能切换。
        control.Selection.Current = Route();
        var options = await control.SetAsync("model", OtherValue).AsTask();
        Assert.Equal("[\"other\",\"alt\"]",
            Assert.IsType<AcpModelConfigOption>(options[0]).CurrentValue);
        Assert.Equal(Route("other", "alt"), control.Selection.Current);
    }

    /// <summary>
    /// 上游 <c>set()</c> 的两条未知分支：未广告的 model value 与未知 config id，
    /// 逐字消息且 <c>selection.current</c> 不变；正对照是合法 advertised value。
    /// </summary>
    [Fact]
    public async Task RejectsUnknownModelAndConfigIdsWithoutMutating()
    {
        var rig = new Rig();
        var control = rig.Control(Route());

        var unknownModel = await Assert.ThrowsAsync<AcpModelConfigException>(
            () => control.SetAsync("model", "bogus").AsTask());
        Assert.Contains("unknown model option: bogus", unknownModel.Message);
        Assert.Equal(Route(), control.Selection.Current);

        var unknownId = await Assert.ThrowsAsync<AcpModelConfigException>(
            () => control.SetAsync("bogus", "x").AsTask());
        Assert.Contains("unknown session config option: bogus", unknownId.Message);
        Assert.Equal(Route(), control.Selection.Current);

        // 正对照：同一个夹具换成广告过的值，真的改了 provider/model。
        var options = await control.SetAsync("model", OtherValue).AsTask();
        Assert.Equal("[\"other\",\"alt\"]",
            Assert.IsType<AcpModelConfigOption>(options[0]).CurrentValue);
        Assert.Equal(Route("other", "alt"), control.Selection.Current);
    }

    /// <summary>
    /// 一比一 <c>model-control.spec.ts:88-95</c>：未广告 effort 被拒，
    /// 之后同一夹具的合法变更仍成功（拒绝不楔住串行队列）；另钉
    /// 「模型不声明 reasoning」与「defaultEffort 在场时空串不算 provider 默认」两档。
    /// </summary>
    [Fact]
    public async Task RejectsUnadvertisedEffortsAndAcceptsLaterValidChanges()
    {
        var rig = new Rig();
        var control = rig.Control(Route());

        var unadvertised = await Assert.ThrowsAsync<AcpModelConfigException>(
            () => control.SetAsync("reasoning_effort", "extreme").AsTask());
        Assert.Contains("unknown reasoning effort for mock/mock: extreme", unadvertised.Message);
        Assert.Equal(Route(), control.Selection.Current);

        var accepted = await control.SetAsync("reasoning_effort", "low").AsTask();
        Assert.Equal("low", ReasoningOf(accepted).CurrentValue);
        Assert.Equal(Route("mock", "mock", "low"), control.Selection.Current);

        // 模型不声明 reasoning 时一律拒绝。
        var noReasoning = new Rig
        {
            InfoOverride = (p, m) => new ValueTask<LlmResolvedModelInfo>(
                new LlmResolvedModelInfo
                {
                    Provider = p,
                    Id = m,
                    Name = m,
                    Reasoning = null,
                }),
        };
        var plain = noReasoning.Control(Route());
        var refused = await Assert.ThrowsAsync<AcpModelConfigException>(
            () => plain.SetAsync("reasoning_effort", "low").AsTask());
        Assert.Contains("unknown reasoning effort for mock/mock: low", refused.Message);

        // defaultEffort 在场时，空串不是「沿用 provider 默认」的合法档。
        var withDefault = new Rig { DefaultEffort = new ReasoningEffortId("high") };
        var owned = withDefault.Control(Route());
        var emptyRefused = await Assert.ThrowsAsync<AcpModelConfigException>(
            () => owned.SetAsync("reasoning_effort", "").AsTask());
        Assert.Contains("unknown reasoning effort for mock/mock:", emptyRefused.Message);

        // 正对照：同一夹具换成广告过的 effort 仍成功。
        Assert.Equal("low", ReasoningOf(
            await owned.SetAsync("reasoning_effort", "low").AsTask()).CurrentValue);
    }

    /// <summary>
    /// 一比一 <c>model-control.spec.ts:97-129</c>：provider 自有默认档可设、
    /// 可恢复，恢复后 <c>selection.current</c> 不再带 reasoningEffort。
    /// </summary>
    [Fact]
    public async Task RestoresTheProviderOwnedReasoningDefault()
    {
        var rig = new Rig();
        var control = rig.Control(Route());

        var initial = await control.OptionsAsync().AsTask();
        Assert.Equal("", ReasoningOf(initial).CurrentValue);
        Assert.Equal("Provider default", ReasoningOf(initial).Values[0].Name);

        var changed = await control.SetAsync("reasoning_effort", "low").AsTask();
        Assert.Equal("low", ReasoningOf(changed).CurrentValue);
        Assert.Equal(Route("mock", "mock", "low"), control.Selection.Current);

        var restored = await control.SetAsync("reasoning_effort", "").AsTask();
        Assert.Equal("", ReasoningOf(restored).CurrentValue);
        Assert.Equal(Route(), control.Selection.Current);

        // 正对照：恢复之后仍能再设一个具体 effort。
        Assert.Equal("high", ReasoningOf(
            await control.SetAsync("reasoning_effort", "high").AsTask()).CurrentValue);
    }

    /// <summary>
    /// 上游 <c>serialize</c>：并发变更按接收顺序生效、拒绝后队列不楔住。
    /// 用一次性闸门让第一个 set 停在中途，第二个排队；顺序颠倒会让
    /// model 切换覆盖掉 effort，逐位断言能当场打红。
    /// </summary>
    [Fact]
    public async Task SerializesInReceiveOrderAndNeverWedgesAfterRejection()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var callCount = 0;
        var rig = new Rig();

        async ValueTask<LlmCallConfig> BlockingEcho(ModelSelection selection)
        {
            callCount++;
            if (callCount == 1)
            {
                await gate.Task;
            }

            return Rig.Echo(selection);
        }

        rig.CallOverride = BlockingEcho;
        var control = rig.Control(Route());

        var first = control.SetAsync("model", OtherValue).AsTask();
        var second = control.SetAsync("reasoning_effort", "low").AsTask();
        gate.SetResult();

        await first;
        await second;
        Assert.Equal(Route("other", "alt", "low"), control.Selection.Current);

        // 拒绝之后队列仍然活着：后续合法变更照常生效。
        var rejected = control.SetAsync("bogus", "x").AsTask();
        var afterRejection = control.SetAsync("reasoning_effort", "high").AsTask();
        await Assert.ThrowsAsync<AcpModelConfigException>(() => rejected);
        var options = await afterRejection;
        Assert.Equal("high", ReasoningOf(options).CurrentValue);
        Assert.Equal(Route("other", "alt", "high"), control.Selection.Current);
    }

    /// <summary>
    /// §1075：<c>set</c> 提交的新选择同步进装进 agent 作用域的
    /// <see cref="AcpModelControl.SelectionRef"/>；回合覆盖期间提交只改 selected，
    /// 释放精确回合后 ref 才切到新 selected（上游 getter 的覆盖优先语义）。
    /// </summary>
    [Fact]
    public async Task ASelectedChangeReachesTheInstalledSelectionRef()
    {
        var control = new Rig().Control(Route());
        Assert.Equal(Route(), control.SelectionRef.Current);

        _ = await control.SetAsync("reasoning_effort", "low").AsTask();
        Assert.Equal(Route("mock", "mock", "low"), control.SelectionRef.Current);

        _ = await control.SetAsync("model", OtherValue).AsTask();
        Assert.Equal(Route("other", "alt"), control.SelectionRef.Current);

        // 钉住回合后提交 model 变更：ref 仍读钉住路由，释放后才换成新 selected。
        control.PinTurn(9, Route("turn", "pinned"));
        Assert.Equal(Route("turn", "pinned"), control.SelectionRef.Current);
        _ = await control.SetAsync("model", MockValue).AsTask();
        Assert.Equal(Route("turn", "pinned"), control.SelectionRef.Current);

        control.ReleaseTurn(9);
        Assert.Equal(Route(), control.SelectionRef.Current);
    }
}
