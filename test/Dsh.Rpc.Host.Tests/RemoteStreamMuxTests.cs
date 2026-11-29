namespace Dsh.Rpc.Host.Tests;

using System.Runtime.CompilerServices;
using System.Text.Json;
using Dsh.Rpc;
using Dsh.Rpc.Host;

/// <summary>
/// 连接级流多路复用：open/item/end/cancel 四种上行帧与流隔离。
/// </summary>
public sealed class RemoteStreamMuxTests
{
    [Fact]
    public async Task T2475ItemsAreEchoedAndEndProducesOneTerminalFrame()
    {
        var (mux, frames) = Fixture();
        await using var _ = mux;

        mux.Receive(Frame("open", "s1", ("endpoint", "\"echo/stream\""), ("payload", "\"{}\"")));
        mux.Receive(Frame("item", "s1", ("value", "\"a\"")));
        mux.Receive(Frame("item", "s1", ("value", "\"b\"")));
        mux.Receive(Frame("end", "s1"));
        await WaitUntilEmptyAsync(mux);

        Assert.Equal(["\"a\"", "\"b\"", "<end>"], Project(frames));
    }

    [Fact]
    public async Task T2476ADuplicateOpenIsTheOnlyProtocolViolation()
    {
        var (mux, _) = Fixture();
        await using var _ = mux;
        var open = Frame("open", "s1", ("endpoint", "\"echo/stream\""), ("payload", "\"{}\""));
        mux.Receive(open);

        var failure = Assert.Throws<RemoteStreamFrameException>(() => mux.Receive(open));
        Assert.Equal("gateway/protocol", failure.Code);
    }

    [Fact]
    public async Task T2477LateFramesForUnknownStreamsAreDropped()
    {
        var (mux, frames) = Fixture();
        await using var _ = mux;

        mux.Receive(Frame("item", "gone", ("value", "1")));
        mux.Receive(Frame("end", "gone"));
        mux.Receive(Frame("cancel", "gone"));

        Assert.Empty(frames);
        Assert.Equal(0, mux.Count);
    }

    [Fact]
    public async Task T2478CancelEndsTheStreamWithoutAnyTerminalFrame()
    {
        var (mux, frames) = Fixture();
        await using var _ = mux;
        mux.Receive(Frame("open", "s1", ("endpoint", "\"echo/stream\""), ("payload", "\"{}\"")));

        mux.Receive(Frame("cancel", "s1"));
        await WaitUntilEmptyAsync(mux);

        Assert.Empty(frames);
    }

    [Fact]
    public async Task T2479AnUplinkFailureBecomesAnErrorFrameOnThatStream()
    {
        var frames = new List<RemoteFrame>();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var mux = new RemoteStreamMux(
            frame =>
            {
                lock (frames)
                {
                    frames.Add(frame);
                }

                return Task.CompletedTask;
            },
            GatedOpener(gate));
        await using var _ = mux;
        mux.Receive(Frame("open", "s1", ("endpoint", "\"echo/stream\""), ("payload", "\"{}\"")));
        mux.Receive(Frame("end", "s1"));
        await Task.Yield();

        mux.Receive(Frame("item", "s1", ("value", "\"late\"")));
        gate.SetResult();
        await WaitUntilEmptyAsync(mux);

        var error = Assert.IsType<DownlinkErrorFrame>(Assert.Single(frames));
        Assert.Equal("gateway/protocol", error.Code);
        Assert.Equal("s1", error.StreamId);
    }

    private static (RemoteStreamMux Mux, List<RemoteFrame> Frames) Fixture()
    {
        var frames = new List<RemoteFrame>();
        var mux = new RemoteStreamMux(
            frame =>
            {
                lock (frames)
                {
                    frames.Add(frame);
                }

                return Task.CompletedTask;
            },
            Echo);
        return (mux, frames);
    }

    private static RemoteStreamMux.Opener GatedOpener(TaskCompletionSource gate) =>
        (streamId, endpoint, payload, uplink, signal) => GatedEcho(streamId, gate, uplink, signal);

    private static async IAsyncEnumerable<RemoteFrame> GatedEcho(
        string streamId,
        TaskCompletionSource gate,
        IAsyncEnumerable<string> uplink,
        [EnumeratorCancellation] CancellationToken signal)
    {
        await foreach (var _ in uplink)
        {
        }

        await gate.Task.ConfigureAwait(false);
        if (signal.IsCancellationRequested)
        {
            yield break;
        }

        throw new RemoteUplinkException(streamId, RemoteUplinkFailure.Protocol, "uplink failed");
    }

    private static async IAsyncEnumerable<RemoteFrame> Echo(
        string streamId,
        string endpoint,
        string payloadJson,
        IAsyncEnumerable<string> uplink,
        [EnumeratorCancellation] CancellationToken signal)
    {
        _ = RemoteStreamFrames.ParseArguments(payloadJson);
        await foreach (var value in uplink)
        {
            yield return new DownlinkItemFrame { StreamId = streamId, ValueJson = value };
        }

        yield return new DownlinkEndFrame { StreamId = streamId };
    }

    private static string Frame(string type, string streamId, params (string Key, string JsonValue)[] extra)
    {
        var parts = new List<string>
        {
            "\"type\":" + JsonSerializer.Serialize(type),
            "\"streamId\":" + JsonSerializer.Serialize(streamId),
        };
        foreach (var (key, value) in extra)
        {
            parts.Add(JsonSerializer.Serialize(key) + ":" + value);
        }

        return "{" + string.Join(",", parts) + "}";
    }

    private static List<string> Project(List<RemoteFrame> frames)
    {
        lock (frames)
        {
            return frames
                .Select(f => f is DownlinkItemFrame item
                    ? item.ValueJson
                    : f is DownlinkEndFrame
                        ? "<end>"
                        : "<error>")
                .ToList();
        }
    }

    private static async Task WaitUntilEmptyAsync(RemoteStreamMux mux)
    {
        for (var i = 0; i < 200 && mux.Count != 0; i++)
        {
            await Task.Delay(10);
        }

        Assert.Equal(0, mux.Count);
    }
}
