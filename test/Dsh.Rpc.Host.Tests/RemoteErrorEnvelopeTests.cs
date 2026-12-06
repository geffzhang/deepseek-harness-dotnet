namespace Dsh.Rpc.Host.Tests;

using System.Text.Json.Nodes;
using Dsh.Rpc;
using Dsh.Rpc.Host;

/// <summary>
/// 远端错误信封：把已经分好档的异常投影成对端可按 <c>code</c> 分支的形状。
/// </summary>
public sealed class RemoteErrorEnvelopeTests
{
    [Fact]
    public void ExplicitErrorDetailsRenderAsAnObjectWithoutMutatingIt()
    {
        var details = new JsonObject { ["reason"] = "corrupt" };
        var error = new RemoteInvocationException("images/add", "example", "invalid") { Details = details };

        var envelope = RemoteErrorEnvelope.Of(error);
        const string expected = """{"code":"example","message":"invalid","details":{"reason":"corrupt"}}""";
        Assert.Equal(expected, envelope.Render());
        Assert.Equal(expected, envelope.Render());
        Assert.Null(details.Parent);
    }

    [Fact]
    public void T2462EveryFailureKindGetsItsOwnWireCode()
    {
        var cases = new (Exception Error, string Code)[]
        {
            (new RemoteInvocationException("x/y", "gateway/example", "m"), "gateway/example"),
            (new RemoteArgumentsException("x/y", "bad"), "gateway/arguments-invalid"),
            (new RemoteLookupException("x/y", "sessionId", RemoteLookupFailure.MissingProvider, "bad"),
                "gateway/lookup-unavailable"),
            (new RemoteLookupException("x/y", "sessionId", RemoteLookupFailure.WireMismatch, "bad"),
                "gateway/provider-mismatch"),
            (new RemoteLookupException("x/y", "sessionId", RemoteLookupFailure.Failed, "bad"),
                "gateway/lookup-failed"),
            (new RemoteLookupException("x/y", "sessionId", RemoteLookupFailure.NotFound, "bad"),
                "gateway/lookup-not-found"),
            (new RemoteBindingException("x/y", "bad"), "gateway/binding-invalid"),
            (new RemoteServiceUnavailableException("x/y", "llm"), "gateway/context-not-found"),
            (new WireStreamException("x/y", WireStreamFailure.PeerDisposed, "bad"), "gateway/peer-disposed"),
            (new WireStreamException("x/y", WireStreamFailure.InteractionsForbidden, "bad"),
                "gateway/interactions-forbidden"),
            (new InvalidOperationException("unclassified"), "gateway/failed"),
        };

        foreach (var (error, code) in cases)
        {
            var envelope = RemoteErrorEnvelope.Of(error);
            Assert.Equal(code, envelope.Code);
            Assert.Equal(error.Message, envelope.Message);
        }
    }

    [Fact]
    public void T2463RenderWritesCodeBeforeMessageWithJsonEscaping()
    {
        var error = new RemoteArgumentsException("session/get", "missing \"sessionId\"");

        var json = RemoteErrorEnvelope.Of(error).Render();

        Assert.Equal(
            "{\"code\":\"gateway/arguments-invalid\",\"message\":"
            + "\"Remote invocation \\\"session/get\\\" has invalid arguments: missing \\\"sessionId\\\"\"}",
            json);
    }

    [Fact]
    public void T2464TheEnvelopeDoesNotLeakAnInnerException()
    {
        var error = new RemoteLookupException(
            "x/y", "sessionId", RemoteLookupFailure.Failed, "bad", new InvalidOperationException("secret"));

        var envelope = RemoteErrorEnvelope.Of(error);

        Assert.Equal("gateway/lookup-failed", envelope.Code);
        Assert.DoesNotContain("secret", envelope.Message, StringComparison.Ordinal);
    }
}
