namespace Dsh.AgentLoop;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Infra;
using Dsh.Session;
using Dsh.SystemPrompt;
using Dsh.Tools;
using Dsh.WorkingDirectory;
using System.Runtime.ExceptionServices;
using System.Text.Json.Nodes;
using PromptService = Dsh.SystemPrompt.SystemPrompt;

public sealed partial class SubagentRuntime
{
    /// <summary>
    /// 每个进程内子代理共享的委派作用域声明（对齐上游 <c>SUBAGENT_DELEGATION_CONTEXT</c>）。
    /// 运行时上下文贡献而非系统提示词分区，部署的系统提示词在父与子之间保持统一。
    /// </summary>
    internal const string SubagentDelegationContext =
        "You are a delegated subagent: your permission scope was fixed when you were started and cannot be "
        + "widened from inside this session — operations that require approval are rejected automatically. "
        + "When the task needs access beyond that scope, do not retry the denied operation; state the "
        + "limitation in your reply so the delegating agent can handle it.";

    /// <summary>
    /// 启动一个进程内 provider 的本地子代理（上游 <c>manager.startLocal</c> 的等价入口）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>分流规则照抄上游 <c>startActivation</c>：</b> provider 的 <see cref="ISubagentProvider.IsInProcess"/>
    /// 为真走本地创建；否则由外部分支处理。调用前会校验精确活父、能力、深度上限与预留身份，
    /// 任何早于发布的失败都不留 <c>subagent/start</c>／目录／子会话。
    /// </para>
    /// <para>
    /// <b>创建期事务：</b> provider 只在首次创建时贡献一次脱钩种子（fork 的已完成回合前缀／spawn 的空种子）；
    /// 子会话头写 <c>parentSession</c>、<c>origin: subagent</c>、<c>delegationDepth</c>、<c>isSeeded</c> 与
    /// 继承来的 <c>agentPreset</c>；装配期挂载显式 preset（写 <c>agent-preset/selected</c>）或沿用父组合，
    /// 落 <c>subagent/descriptor</c>、设工作目录、注入委派作用域声明；初始提示在相邻
    /// <c>send_message</c> 工具可见且非 <see cref="SubagentDelivery.Caller"/> 时追加返回引导。
    /// </para>
    /// </remarks>
    public async Task<SubagentActivation> StartLocalProviderAsync(
        Context ownerCtx,
        string providerName,
        SubagentStartRequest request,
        SubagentDelivery delivery,
        CancellationToken cancellationToken)
    {
        ValidateExternalArguments(ownerCtx, providerName, request, delivery);
        var provider = _providers.FindProvider(providerName)
            ?? throw new InvalidOperationException($"subagent provider \"{providerName}\" is not registered");
        if (!provider.IsInProcess)
        {
            throw new SubagentError(
                $"subagent provider \"{providerName}\" does not run local children",
                "UNSUPPORTED_CAPABILITY");
        }

        return await StartLocalProviderCoreAsync(ownerCtx, provider, request, delivery, cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task<SubagentActivation> StartLocalProviderCoreAsync(
        Context ownerCtx,
        ISubagentProvider provider,
        SubagentStartRequest request,
        SubagentDelivery delivery,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ownerCtx);
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(request);
        var parent = request.Parent ?? throw new ArgumentNullException(nameof(request));

        var registry = _ctx.Get<AgentRegistry>(AgentRegistry.ServiceName, strict: false)
            ?? throw new InvalidOperationException("subagents.startActivation requires an agent registry");
        if (!ReferenceEquals(registry.Get(parent.Id), parent))
        {
            throw new SubagentError("subagent creation requires the exact live parent agent", "UNAUTHORIZED");
        }

        // 与外部分支共用同一张能力／上限表：preset 需独立选择能力，其余按声明能力逐项校验。
        ValidateExternalRequest(provider, request);
        var childDepth = SubagentDepth.ResolveChildDepth(parent, request.MaxDepth);
        var agentOptions = ResolveChildAgentOptions(parent, request.AgentOptions, childDepth);
        var label = request.Label
            ?? throw new ArgumentException("local subagent creation requires a label", nameof(request));
        var descriptor = SubagentDescriptors.Snapshot(new SubagentDescriptor
        {
            Mode = SubagentDescriptorMode.Continuable,
            Provider = provider.Name,
            Label = label,
            AgentProvider = agentOptions.Provider,
            AgentModel = agentOptions.Model,
            AgentReasoningEffort = agentOptions.ReasoningEffort,
        });
        var delegatedPolicies = SubagentDelegatedPolicyOverrides.Capture(parent);
        var metaPreset = request.AgentPreset ?? parent.Ctx
            .Get<AgentPresetComposition>(AgentPresetComposition.ServiceName, strict: false)
            ?.ComposedPreset(parent);
        var selectedPreset = request.AgentPreset;
        // 校验输出 schema 早于任何子会话创建（对齐上游 startActivation 的 assertObjectJsonSchema）。
        if (request.OutputSchema is not null)
        {
            _ = JsonSchemaGuard.AssertObjectJsonSchema(JsonNodes.From(request.OutputSchema));
        }

        var lifecycle = registry.SubagentLifecycle;
        using var materialization = lifecycle.BeginMaterialization(parent);
        lifecycle.ReserveSlot(materialization, _resolveMaxActiveSubagents());
        using var startCancellation = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            lifecycle.ShutdownToken,
            materialization.CancellationToken);
        var token = startCancellation.Token;

        AgentHandle? handle = null;
        SubagentActivation? activation = null;
        var startEmitted = false;
        var runId = Guid.NewGuid();
        try
        {
            token.ThrowIfCancellationRequested();
            var cwd = ResolveLocalCwd(parent, request.Cwd);
            var childId = new SessionId(Guid.NewGuid().ToString());
            var prepared = await provider.PrepareContinuableAsync(new SubagentContinuableCreateRequest
            {
                Cwd = cwd,
                SessionId = childId,
                Parent = parent,
                CancellationToken = token,
            }).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();

            var seed = prepared.Seed;
            var isSeeded = seed is not null;
            var createOptions = new CreateAgentOptions
            {
                SessionId = childId,
                ParentAgent = parent,
                Meta = new SessionCreationMeta
                {
                    Cwd = cwd,
                    ParentSession = parent.Id,
                    IsSeeded = isSeeded,
                    IsSubagentOrigin = true,
                    DelegationDepth = childDepth,
                    AgentPreset = metaPreset,
                },
                Seed = seed,
                InheritedEventCount = isSeeded ? new SessionLogOffset((long)seed!.Count) : null,
                AgentOptions = agentOptions,
                Setup = BuildLocalProviderSetup(parent, descriptor, selectedPreset, cwd, delegatedPolicies),
            };
            if (request.OutputSchema is not null)
            {
                createOptions = createOptions.WithStructuredOutput(request.OutputSchema);
            }

            handle = await registry.CreateAsync(ownerCtx, createOptions).ConfigureAwait(false);
            var outputStart = handle.Agent.Session.Seq;
            activation = new SubagentActivation(handle, parent, continuable: true, outputStart, CloseActivationAsync)
            {
                Lifecycle = new SubagentLifecycleEdge(runId, provider.Name),
            };
            activation.InstallFailureObservers(ownerCtx);
            if (token.IsCancellationRequested || !ReferenceEquals(registry.Get(parent.Id), parent))
            {
                throw token.IsCancellationRequested
                    ? new OperationCanceledException(token)
                    : new InvalidOperationException("subagent parent is no longer live");
            }

            var content = InitialLocalPrompt(request, delivery, handle.Agent);
            var message = Messages.CreateUserMessage(content);
            EmitExternalLifecycleEvent(
                parent,
                SubagentLifecycleEventNames.Start,
                new SubagentRunInfo(runId, provider.Name, handle.Agent.Id, Local: true));
            startEmitted = true;

            handle.Agent.Followup(message);
            SubagentCatalog.EstablishChild(parent.Session, handle.Agent.Session.Header, label);
            lifecycle.TrackLocalActivation(handle.Agent, activation, materialization);
            _ = ObserveNaturalSettlementAsync(activation, lifecycle);
            return activation;
        }
        catch (Exception failure)
        {
            if (activation is not null)
            {
                try
                {
                    await activation.DisposeFailureObserversAsync().ConfigureAwait(false);
                }
                catch (Exception cleanupFailure)
                {
                    _ctx.Logger.Log(
                        LogLevel.Warning,
                        $"subagent \"{handle?.Agent.Id}\" startup observer cleanup failed after {failure.GetType().Name}");
                    _ctx.Logger.Error(cleanupFailure);
                }
            }

            if (startEmitted && activation is not null)
            {
                EmitExternalLifecycleEvent(
                    parent,
                    SubagentLifecycleEventNames.End,
                    new SubagentRunEndInfo(
                        runId,
                        provider.Name,
                        activation.ChildId,
                        Local: true,
                        SubagentStopReason.Error,
                        null));
            }

            if (handle is not null)
            {
                await RollbackFailedStartAsync(handle, failure).ConfigureAwait(false);
            }

            ExceptionDispatchInfo.Capture(failure).Throw();
            throw;
        }
    }

    private IReadOnlyList<ContentBlock> InitialLocalPrompt(
        SubagentStartRequest request,
        SubagentDelivery delivery,
        IAgent child)
    {
        if (delivery == SubagentDelivery.Caller)
        {
            return request.Prompt;
        }

        var tools = _ctx.Get<ToolRuntime>(ToolRuntime.ServiceName, strict: false);
        var adjacentSendMessage = tools?.Get("send_message", child) is not null;
        if (!adjacentSendMessage)
        {
            return request.Prompt;
        }

        return SubagentSettlementMessage.WithContinuableReturnGuidance(request.Parent.Id, request.Prompt);
    }

    private AgentSetup BuildLocalProviderSetup(
        IAgent parent,
        SubagentDescriptor descriptor,
        string? selectedPreset,
        string cwd,
        SubagentDelegatedPolicyOverrides delegatedPolicies)
    {
        return async (childCtx, child) =>
        {
            if (selectedPreset is not null)
            {
                var presets = childCtx.Get<AgentPresetComposition>(AgentPresetComposition.ServiceName, strict: false)
                    ?? throw new SubagentError(
                        "selecting a child agent preset requires the agent-presets service",
                        "PRESET_UNAVAILABLE");
                await presets.ComposeAsync(childCtx, selectedPreset).ConfigureAwait(false);
                child.Session.Append(new UnknownSessionEvent(
                    AgentPresetProjectionUnit.EventType,
                    new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        [AgentPresetProjectionUnit.ProjectionKey] = selectedPreset,
                    }));
            }

            child.Session.Append(new UnknownSessionEvent(
                SubagentDescriptors.EventType,
                JsonNodes.From(SubagentDescriptors.ToPayload(descriptor))));
            // 委派策略排在种子与描述符之后，新鲜策略覆盖腐旧种子状态（对齐上游
            // appendDelegatedPolicyOverrides 在 setup 中、workingDirectory 之前的顺序）。
            delegatedPolicies.AppendTo(child.Session);

            var directories = childCtx.Get<WorkingDirectoryService>(
                WorkingDirectoryService.ServiceName,
                strict: false)
                ?? throw new InvalidOperationException("local subagents require the working-directory service");
            var files = childCtx.Get<IFileSystem>(
                WorkingDirectoryService.FileSystemServiceName,
                strict: false)
                ?? throw new InvalidOperationException("local subagents require a file system");
            _ = directories.Set(child.Session, cwd, files, notify: null, signal: null);

            if (selectedPreset is null)
            {
                childCtx.Get<AgentPresetComposition>(AgentPresetComposition.ServiceName, strict: false)
                    ?.ComposeFrom(childCtx, parent);
            }

            var prompt = childCtx.Get<PromptService>(PromptService.ServiceName, strict: false);
            if (prompt is not null)
            {
                _ = prompt.Context(new PromptContext
                {
                    Name = "subagent:delegation",
                    Order = prompt.GetContextOrder("SUBAGENT_DELEGATION"),
                    Text = SubagentDelegationContext,
                }, childCtx);
            }

            return null;
        };
    }

    private string ResolveLocalCwd(IAgent parent, string? requestedCwd)
    {
        var directories = _ctx.Get<WorkingDirectoryService>(
            WorkingDirectoryService.ServiceName,
            strict: false)
            ?? throw new InvalidOperationException("local subagents require the working-directory service");
        if (requestedCwd is not null && Path.IsPathFullyQualified(requestedCwd))
        {
            return requestedCwd;
        }

        var files = _ctx.Get<IFileSystem>(
            WorkingDirectoryService.FileSystemServiceName,
            strict: false)
            ?? throw new InvalidOperationException("local subagents require a file system");
        var inherited = directories.Ensure(parent.Session, files, signal: null, notify: null);
        return requestedCwd is null
            ? inherited
            : Path.GetFullPath(requestedCwd, inherited);
    }

    /// <summary>
    /// 解析子代理继承的 <see cref="AgentOptions"/>（上游 <c>resolveChildAgentOptions</c>）：
    /// 父的最新请求头优先，其次是创建选项（保留 maxTokens）；子请求覆盖其上的 provider/model/effort；
    /// 改路线且未显式指定 effort 时清除父 effort。
    /// </summary>
    internal static AgentOptions ResolveChildAgentOptions(IAgent parent, AgentOptions? requested, int childDepth)
    {
        ArgumentNullException.ThrowIfNull(parent);
        var inherited = parent.Options;
        if (parent.Session.RequestHeader()?.Config is { } config)
        {
            inherited = inherited with
            {
                Provider = config.Provider,
                Model = config.Model,
                ReasoningEffort = config.ReasoningEffort,
            };
        }

        var parentProvider = inherited.Provider;
        var parentModel = inherited.Model;
        var resolved = inherited with
        {
            Provider = requested?.Provider ?? inherited.Provider,
            Model = requested?.Model ?? inherited.Model,
            ReasoningEffort = requested?.ReasoningEffort ?? inherited.ReasoningEffort,
            MaxTokens = requested?.MaxTokens ?? inherited.MaxTokens,
            SubagentDepth = childDepth,
        };
        var routeChanged = resolved.Provider != parentProvider || resolved.Model != parentModel;
        if (routeChanged && requested?.ReasoningEffort is null)
        {
            resolved = resolved with { ReasoningEffort = null };
        }

        return resolved;
    }
}
