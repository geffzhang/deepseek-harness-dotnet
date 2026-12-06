namespace Dsh.Rpc.Host;

using System.Text.Json;
using System.Text.Json.Nodes;
using Dsh.Rpc;

/// <summary>Trusted identity snapshot of one authorized unary invocation.</summary>
public sealed class RemoteInvocationContext
{
    internal RemoteInvocationContext(GuestPrincipal? guest) => Guest = guest;

    /// <summary>Credential-free guest attribution; null for the owner.</summary>
    public GuestPrincipal? Guest { get; }

    /// <summary>Only the public attribution fields are suitable for session logs.</summary>
    public JsonElement? Principal => Guest is null ? null :
        JsonElement.Parse(new JsonObject { ["kind"] = "guest", ["guest"] = Guest.Id }.ToJsonString());
}

/// <summary>Unary receiver that requires the host-authenticated caller, separate from wire arguments.</summary>
public interface IRemoteContextualMethodInvoker
{
    /// <summary>Execute with the identity bound by the authorization gate.</summary>
    Task<object?> InvokeAsync(RemoteMethodDescriptor descriptor,
        IReadOnlyDictionary<string, object?> arguments, RemoteInvocationContext context,
        CancellationToken signal = default);
}
