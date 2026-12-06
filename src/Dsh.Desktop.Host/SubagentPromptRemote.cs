namespace Dsh.Desktop.Host;

using System.Text.Json;
using System.Text.Json.Nodes;
using Dsh.AgentLoop;
using Dsh.Ai;
using Dsh.Cordis;
using Dsh.RemoteAccess;
using Dsh.Rpc;
using Dsh.Rpc.Host;
using Dsh.Sdk;

/// <summary>The human prompt RPC is a separate binding from the model's messaging capability.</summary>
public sealed class SubagentPromptRemote : IRemoteBoundService, IRemoteContextualMethodInvoker
{
    public const string ServiceName = "subagents.remote";
    public static RemoteMethodCatalog RemoteMethods { get; } = new([new()
    {
        Service = "subagents", Method = "PromptAsync", ExportName = "prompt",
        Parameters = [new() { Name = "request" }], HasCancellationParameter = true,
    }]);

    private readonly Context _ctx;
    private readonly RemoteAccessDecider _access;
    public RemoteServiceBinding RemoteBinding { get; }

    internal SubagentPromptRemote(Context ctx, RemoteAccessDecider access)
    {
        _ctx = ctx;
        _access = access;
        RemoteBinding = new() { Service = this, ServiceKey = "subagents", Namespace = "subagents" };
    }

    /// <summary>Dispatch wire arguments in the authenticated peer's host; callers cannot supply a catalog or override admission.</summary>
    public static async Task<RemoteEncodedResult> DispatchAsync(Peer peer, string endpoint,
        IReadOnlyDictionary<string, JsonElement> arguments, CancellationToken signal = default)
    {
        var receiver = peer.Context.Get<SubagentPromptRemote>(ServiceName)
            ?? throw new RemoteServiceUnavailableException(endpoint, "subagents");
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(signal, peer.Signal);
        var prepared = await RemoteInvocationGate.PrepareAsync(RemoteMethods, peer, endpoint, arguments,
            receiver._ctx.Get<LookupRegistry>(LookupRegistry.ServiceName)!, receiver._access.Decide, linked.Token).ConfigureAwait(false);
        return await RemoteInvocationExecutor.InvokeEncodedAsync(receiver._ctx, prepared, linked.Token).ConfigureAwait(false);
    }

    public async Task<object?> InvokeAsync(RemoteMethodDescriptor descriptor, IReadOnlyDictionary<string, object?> arguments,
        RemoteInvocationContext context, CancellationToken signal = default)
    {
        if (RemoteMethodCatalog.EndpointOf(descriptor) != SubagentPromptRequest.Endpoint)
            throw new RemoteInvocationException(RemoteMethodCatalog.EndpointOf(descriptor), "gateway/method-unavailable", "Unknown subagent method");

        var request = SubagentPromptRequest.Parse(arguments);
        var parent = _ctx.Get<AgentRegistry>(AgentRegistry.ServiceName, strict: false)?.Get(request.Parent)
            ?? throw new RemoteInvocationException(SubagentPromptRequest.Endpoint, "subagent/parent-unavailable",
                $"parent session \"{request.Parent}\" is not live") { Details = new() { ["parentSessionId"] = request.Parent.Value } };
        var child = new JsonObject { ["childSessionId"] = request.Child.Value };
        try
        {
            signal.ThrowIfCancellationRequested();
            var parts = await AdmitAsync(request.Content).ConfigureAwait(false);
            signal.ThrowIfCancellationRequested();
            var runtime = _ctx.Get<SubagentRuntime>(SubagentRuntime.ServiceName)
                ?? throw new InvalidOperationException("subagent runtime was not mounted");
            var id = await runtime.DeliverHostPromptAsync(parent, request.Child, parts,
                new BrowserPromptSource(request.RequestId, request.TimeZone, context.Principal), request.Steer, signal).ConfigureAwait(false);
            return new Dictionary<string, object?> { ["messageId"] = id.Value };
        }
        catch (Exception error)
        {
            throw error switch
            {
                _ when signal.IsCancellationRequested || error is SubagentError { Code: "CANCELLED" } =>
                    Failure("gateway/cancelled", "subagent prompt was cancelled", new(), error),
                SdkAttachmentException a => Failure("subagent/attachment-invalid", a.Message, new() { ["reason"] = a.Code }, error),
                SubagentError { Code: "MODEL_DOES_NOT_SUPPORT_IMAGES" } e =>
                    Failure("subagent/attachment-invalid", e.Message, new() { ["reason"] = e.Code }, error),
                SubagentError { Code: "NOT_RESUMABLE" } => Failure("subagent/not-resumable", "subagent cannot be resumed", child, error),
                SubagentError { Code: "UNAUTHORIZED" } => Failure("subagent/unauthorized", "subagent does not belong to this parent", child, error),
                SubagentError { Code: "DRAINING" or "ACTIVATION_CLOSING" or "ACTIVATION_LIMIT_REACHED" or
                    "CONTINUATION_UNAVAILABLE" or "PERSISTENCE_UNAVAILABLE" } =>
                    Failure("subagent/delivery-unavailable", "subagent follow-up is temporarily unavailable", child, error),
                _ => Failure("gateway/internal", "subagent prompt failed", new(), error),
            };
        }
    }

    private async Task<IReadOnlyList<ContentBlock>> AdmitAsync(JsonArray parts)
    {
        if (!SdkPromptContent.ContainsInlineImage(parts)) return SdkPromptContent.TextBlocksOnly(parts);
        var store = _ctx.Get<ISdkImageStore>(SdkDirectoryImageStore.ServiceName, strict: false)
            ?? throw new InvalidOperationException("subagent image prompt requires an attachment store");
        try
        {
            return SdkPromptContent.ProjectBlocks(parts, await SdkPromptContent.AdmitAsync(parts, store).ConfigureAwait(false));
        }
        catch (NotSupportedException) when (store is SdkDirectoryImageStore)
        {
            throw new SdkAttachmentException("Unsupported image type.", "UNSUPPORTED_IMAGE_TYPE");
        }
        catch (ArgumentException) when (store is SdkDirectoryImageStore)
        {
            throw new SdkAttachmentException("Invalid image.", "INVALID_IMAGE");
        }
    }

    private static RemoteInvocationException Failure(string code, string message, JsonObject details, Exception cause) =>
        new(SubagentPromptRequest.Endpoint, code, message, cause) { Details = details };
}
