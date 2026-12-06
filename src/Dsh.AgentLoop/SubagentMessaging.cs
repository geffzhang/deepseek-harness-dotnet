namespace Dsh.AgentLoop;

using Dsh.Ai;
using Dsh.Llm;
using Dsh.Session;

public interface ISubagentMessagingRuntime
{
    Task<MessageId> SendMessageAsync(IAgent sender, SessionId targetSessionId,
        IReadOnlyList<ContentBlock> content, CancellationToken cancellationToken = default);
}

public sealed class SubagentError(string message, string code, Exception? innerException = null)
    : Exception(message, innerException)
{
    public string Code { get; } = code;
}

public sealed partial class SubagentRuntime
{
    public const string MessagingServiceName = "subagents.messagingRuntime";

    public async Task<MessageId> SendMessageAsync(IAgent sender, SessionId targetSessionId,
        IReadOnlyList<ContentBlock> content, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sender);
        ArgumentNullException.ThrowIfNull(content);
        var registry = _ctx.Get<AgentRegistry>(AgentRegistry.ServiceName, strict: false)
            ?? throw new InvalidOperationException("subagent messaging requires an agent registry");
        var lifecycle = registry.SubagentLifecycle;
        CheckSender(registry, sender);
        var origin = lifecycle.GetLocalActivation(sender);
        if (origin?.Parent is { } parent && parent.Id == targetSessionId)
        {
            if (!origin.Continuable) throw Unauthorized(sender.Id, targetSessionId);
            cancellationToken.ThrowIfCancellationRequested();
            var message = Relay(sender, content);
            using var reservation = registry.ReserveMessage(sender, parent, origin, cancellationToken);
            try
            {
                DeliverReserved(parent, message);
                return message.Id;
            }
            catch (Exception error)
            {
                throw new SubagentError("direct parent is not live; the message was not delivered", "PARENT_UNAVAILABLE", error);
            }
        }

        if (sender.Session.Header.ParentSession == targetSessionId)
            throw Unauthorized(sender.Id, targetSessionId);
        return await ResumeForMessageAsync(registry, sender, targetSessionId, content, cancellationToken)
            .ConfigureAwait(false);
    }

    private static MessageId AdmitChild(AgentRegistry registry, IAgent sender, SubagentActivation activation,
        IReadOnlyList<ContentBlock> content, CancellationToken token)
    {
        var message = Relay(sender, content);
        var child = activation.Handle.Agent;
        using var reservation = registry.ReserveMessage(sender, child, activation, token);
        DeliverReserved(child, message);
        return message.Id;
    }

    private static void DeliverReserved(IAgent target, UserMessage message)
    {
        if (StructuredSubagentOutput.For(target) is { } structured)
        {
            if (!structured.TryAcceptInput(() => Deliver(target, message)))
                throw new SubagentError("subagent is submitting or has submitted its structured result; the message was not accepted", "INPUT_CLOSED");
        }
        else Deliver(target, message);
    }

    private static void CheckSender(AgentRegistry registry, IAgent sender)
    {
        if (!ReferenceEquals(registry.Get(sender.Id), sender))
            throw new SubagentError("message delivery requires the exact live sender agent", "UNAUTHORIZED");
        registry.SubagentLifecycle.CheckMessagingAdmission(sender);
    }

    private static SubagentError Unauthorized(SessionId sender, SessionId target) =>
        new($"agent \"{sender}\" cannot send to \"{target}\"", "UNAUTHORIZED");

    private static UserMessage Relay(IAgent sender, IReadOnlyList<ContentBlock> content) =>
        Messages.CreateUserMessage([new TextBlock($"Agent {sender.Id} sent a message: "), .. content],
            new AgentMessageSource(sender.Id.Value));

    internal static void Deliver(IAgent agent, UserMessage message)
    {
        if (agent.Status == AgentStatus.Idle) agent.Followup(message);
        else agent.Steer(message);
    }

    private async Task CheckImageCapabilityAsync(IAgent target, IReadOnlyList<ContentBlock> content, CancellationToken token)
    {
        if (!ContentProjections.ContentHasImage(content) || target.Options is not { Provider: { } provider, Model: { } model }
            || _ctx.Get<LlmRuntime>(LlmRuntime.ServiceName, strict: false) is not { } llm) return;
        var info = await llm.ResolveModelInfoAsync(provider, model, token).ConfigureAwait(false);
        if (info.InputModalities is { } modalities && !ModelModalities.Contains(modalities, ModelModality.Image))
            throw new SubagentError($"Model \"{model}\" does not support image input.", "MODEL_DOES_NOT_SUPPORT_IMAGES");
    }
}
