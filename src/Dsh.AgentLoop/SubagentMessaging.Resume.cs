namespace Dsh.AgentLoop;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Infra;
using Dsh.Session;
using Dsh.Session.Projection;
using Dsh.SessionQuery;
using Dsh.SystemPrompt;
using Dsh.Tools;

public sealed partial class SubagentRuntime
{
    private readonly Dictionary<SessionId, TaskCompletionSource> _messageResumes = [];

    private async Task<MessageId> ResumeForMessageAsync(AgentRegistry registry, IAgent sender, SessionId childId,
        ChildInput input, CancellationToken token)
    {
        TaskCompletionSource? resume;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            CheckSender(registry, sender);
            var live = registry.Get(childId);
            lock (_messageResumes)
            {
                if (!_messageResumes.TryGetValue(childId, out resume) && live is null)
                {
                    _messageResumes.Add(childId, resume = new(TaskCreationOptions.RunContinuationsAsynchronously));
                    break;
                }
            }
            if (resume is not null)
            {
                await resume.Task.WaitAsync(token).ConfigureAwait(false);
                continue;
            }
            return await AdmitLiveChildAsync(registry, sender, live!, input, token).ConfigureAwait(false);
        }

        try
        {
            // The earlier registry miss can be stale if another cold sender finished before we took the gate.
            if (registry.Get(childId) is { } live)
                return await AdmitLiveChildAsync(registry, sender, live, input, token).ConfigureAwait(false);
            if (registry.SubagentLifecycle.HasExternalResident(childId)) throw NotContinuable(childId);
            return await MaterializeForMessageAsync(registry, sender, childId, input, token).ConfigureAwait(false);
        }
        finally
        {
            lock (_messageResumes) _messageResumes.Remove(childId);
            resume.SetResult();
        }
    }

    private async Task<MessageId> AdmitLiveChildAsync(AgentRegistry registry, IAgent sender, IAgent child,
        ChildInput input, CancellationToken token)
    {
        var lifecycle = registry.SubagentLifecycle;
        if (lifecycle.HasExternalResident(child.Id)) throw NotContinuable(child.Id);
        var active = lifecycle.GetLocalActivation(child);
        if (active is null || !ReferenceEquals(active.Parent, sender)) throw Unauthorized(sender.Id, child.Id);
        if (!active.Continuable) throw NotContinuable(child.Id);
        await CheckImageCapabilityAsync(child, input.Content, token).ConfigureAwait(false);
        return AdmitChild(registry, sender, active, input, token);
    }

    private static SubagentError NotContinuable(SessionId childId) =>
        new($"subagent \"{childId}\" does not accept follow-up input", "NOT_CONTINUABLE");

    private async Task<MessageId> MaterializeForMessageAsync(AgentRegistry registry, IAgent sender, SessionId childId,
        ChildInput input, CancellationToken token)
    {
        var lifecycle = registry.SubagentLifecycle;
        using var materialization = lifecycle.BeginMaterialization(sender);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, materialization.CancellationToken);
        var admission = linked.Token;
        AgentHandle handle;
        try
        {
            var reader = _ctx.Get<SessionHistoryReader>(SessionHistoryReader.ServiceName, strict: false);
            if (reader is null)
            {
                const string missing = "subagent resume requires a session history reader";
                if (input.Source is not null) throw new SubagentError(missing, "CONTINUATION_UNAVAILABLE");
                throw new InvalidOperationException(missing);
            }
            var history = await reader.ReadAsync(childId, admission).ConfigureAwait(false);
            CheckSender(registry, sender);
            admission.ThrowIfCancellationRequested();
            if (history.Header.ParentSession != sender.Id) throw Unauthorized(sender.Id, childId);
            var ownEvents = history.Events.Where(e => e.Seq.Value >= history.InheritedEventCount.Value).ToArray();
            var descriptor = SubagentDescriptors.Fold(ownEvents);
            if (descriptor is not { Mode: SubagentDescriptorMode.Continuable })
                throw new SubagentError($"subagent \"{childId}\" has no supported continuation state and cannot be resumed; choose a different target", "NOT_RESUMABLE");
            var presets = _ctx.Get<AgentPresetComposition>(AgentPresetComposition.ServiceName, strict: false);
            string? preset = null;
            if (ownEvents.TakeWhile(e => e.Type != SubagentDescriptors.EventType).Any(e => e.Type == AgentPresetProjectionUnit.EventType))
            {
                var projections = _ctx.Get<SessionProjectionRegistry>(SessionProjectionRegistry.ServiceName, strict: false);
                preset = projections?.Restore(ProjectionCheckpoint.Empty, history.Events, SessionLogOffset.Zero,
                    history.Header, history.InheritedEventCount, [AgentPresetProjectionUnit.ProjectionKey])
                    .Snapshot.Values.GetValueOrDefault(AgentPresetProjectionUnit.ProjectionKey)?.GetValue<string>();
                if (preset is null)
                    throw new SubagentError($"subagent \"{childId}\" has no agent preset projection for restoration", "NOT_RESUMABLE");
                if (presets is null) throw new InvalidOperationException("cannot restore independent preset without agentPresets");
            }

            var controller = new AbortController();
            using var registration = admission.Register(() =>
                controller.Abort(new OperationCanceledException(token.IsCancellationRequested ? token : admission)));
            admission.ThrowIfCancellationRequested();
            lifecycle.ReserveSlot(materialization, _resolveMaxActiveSubagents());
            handle = await registry.ResumeAsync(_ctx, new ResumeAgentOptions
            {
                ParentAgent = sender,
                ResumeSessionId = childId,
                Signal = controller.Signal,
                AgentOptions = new()
                {
                    Provider = descriptor.AgentProvider,
                    Model = descriptor.AgentModel,
                    ReasoningEffort = descriptor.AgentReasoningEffort,
                },
                Setup = RestoreMessageScope(descriptor, presets, preset, sender),
            }).ConfigureAwait(false);
        }
        catch (Exception error) when (error is not OperationCanceledException and not SubagentError)
        {
            token.ThrowIfCancellationRequested();
            admission.ThrowIfCancellationRequested();
            throw new SubagentError($"subagent \"{childId}\" is unavailable", "NOT_RESUMABLE", error);
        }

        SubagentActivation? activation = null;
        var tracked = false;
        try
        {
            CheckSender(registry, sender);
            token.ThrowIfCancellationRequested();
            admission.ThrowIfCancellationRequested();
            activation = new(handle, sender, true, handle.Agent.Session.Seq, CloseActivationAsync);
            await CheckImageCapabilityAsync(handle.Agent, input.Content, admission).ConfigureAwait(false);
            activation.InstallFailureObservers(_ctx);
            ObserveResultFailure(activation.Result);
            lifecycle.TrackLocalActivation(handle.Agent, activation, materialization);
            tracked = true;
            var id = AdmitChild(registry, sender, activation, input, admission);
            // An idle, newly resumed child must not settle before its first message is admitted.
            _ = ObserveNaturalSettlementAsync(activation, lifecycle);
            return id;
        }
        catch (Exception failure)
        {
            try
            {
                if (tracked) await activation!.DisposeAsync().ConfigureAwait(false);
                else if (activation is not null) await activation.DisposeFailureObserversAsync().ConfigureAwait(false);
            }
            catch (Exception cleanup)
            {
                _ctx.Logger.Log(LogLevel.Warning, $"subagent \"{childId}\" cleanup after failed admission also failed");
                _ctx.Logger.Error(cleanup);
            }
            if (!tracked) await RollbackFailedStartAsync(handle, failure).ConfigureAwait(false);
            throw;
        }
    }

    private static AgentSetup RestoreMessageScope(SubagentDescriptor descriptor, AgentPresetComposition? presets,
        string? preset, IAgent parent)
    {
        return async (ctx, _) =>
        {
            if (presets is not null)
            {
                if (preset is not null) await presets.ComposeAsync(ctx, preset).ConfigureAwait(false);
                else presets.ComposeFrom(ctx, parent);
            }
            // 冷恢复同样重放 applyChildOverrides：委派作用域声明是每个进程内子代理的固定组合项，
            // 与历史描述符里的 persona／toolFilter 一起并按同一顺序挂进子作用域。
            var prompt = ctx.Get<SystemPrompt>(SystemPrompt.ServiceName, strict: false);
            if (prompt is not null)
            {
                prompt.Context(new PromptContext
                {
                    Name = "subagent:delegation",
                    Order = prompt.GetContextOrder("SUBAGENT_DELEGATION"),
                    Text = SubagentDelegationContext,
                }, ctx);
            }
            if (descriptor.Persona is { } persona)
            {
                if (prompt is null) throw new InvalidOperationException("cannot restore subagent persona without systemPrompt");
                prompt.Section(new PromptSection
                {
                    Name = PromptOrders.PersonaPrefixSection,
                    Order = PromptOrders.SectionOrder("DEPLOYMENT_PERSONA_PREFIX"),
                    Text = persona,
                }, ctx);
            }
            if (descriptor.ToolFilter is { } restriction)
            {
                var tools = ctx.Get<ToolRuntime>(ToolRuntime.ServiceName)
                    ?? throw new InvalidOperationException("cannot restore subagent tool filter without tools");
                tools.Restrict(restriction, ctx);
            }
            return null;
        };
    }
}
