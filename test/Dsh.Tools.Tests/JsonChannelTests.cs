namespace Dsh.Tools.Tests;

using System.Buffers.Binary;

/// <summary>
/// 有界 JSON 帧控制通道（上游 <c>ptc-runtime-node/tests/channel.spec.ts</c> 的 13 条判据）。
/// </summary>
public sealed class JsonChannelTests
{
    [Fact]
    public void T2614ReassemblesSplitHeadersAndMultibyteUtf8Bodies()
    {
        var transport = new FakeTransport();
        var received = new List<(PtcJsonValue Value, int Bytes)>();
        using var channel = new JsonChannel(transport, 1024, (value, bytes) => received.Add((value, bytes)), Ignore);
        var frame = Frame(new PtcJsonObject(new Dictionary<string, PtcJsonValue>
        {
            ["text"] = new PtcJsonString("你好🙂"),
        }));

        transport.Feed(frame.AsSpan(0, 2));
        transport.Feed(frame.AsSpan(2, 4));
        Assert.Empty(received);
        transport.Feed(frame.AsSpan(6));

        var (value, bytes) = Assert.Single(received);
        Assert.Equal(new PtcJsonString("你好🙂"), ((PtcJsonObject)value).Entries["text"]);
        Assert.Equal(frame.Length - 4, bytes);
    }

    [Fact]
    public async Task T2615ConsecutiveFramesKeepOrderAndDrainAwaitsReceipts()
    {
        var transport = new FakeTransport { AutoComplete = false };
        var received = new List<PtcJsonValue>();
        using var channel = new JsonChannel(transport, 1024, (value, _) => received.Add(value), Ignore);

        var first = channel.SendAsync(new PtcJsonObject(new Dictionary<string, PtcJsonValue>
        {
            ["n"] = new PtcJsonNumber(1),
        }));
        var second = channel.SendAsync(new PtcJsonObject(new Dictionary<string, PtcJsonValue>
        {
            ["n"] = new PtcJsonNumber(2),
        }));
        Assert.False(first.IsCompleted);
        Assert.False(second.IsCompleted);

        transport.CompleteWrite(0);
        transport.CompleteWrite(1);
        await Task.WhenAll(first, second);
        await channel.DrainAsync();

        Assert.Equal(2, transport.Frames.Count);
        Assert.Equal(
            Text(PtcJsonValueBytes.Serialize(new PtcJsonObject(new Dictionary<string, PtcJsonValue>
            {
                ["n"] = new PtcJsonNumber(1),
            }))),
            Text(transport.Frames[0].AsSpan(4)));
        Assert.Equal(
            Text(PtcJsonValueBytes.Serialize(new PtcJsonObject(new Dictionary<string, PtcJsonValue>
            {
                ["n"] = new PtcJsonNumber(2),
            }))),
            Text(transport.Frames[1].AsSpan(4)));
    }

    [Fact]
    public void T2616RejectsEmptyAndOversizedDeclaredFramesBeforeTheirBody()
    {
        foreach (var length in new uint[] { 0, 65 })
        {
            var transport = new FakeTransport();
            var failures = new List<(Exception Error, JsonChannelFailureKind Kind)>();
            var received = new List<PtcJsonValue>();
            using var channel = new JsonChannel(transport, 64, (value, _) => received.Add(value),
                (error, kind) => failures.Add((error, kind)));
            var header = new byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(header, length);

            transport.Feed(header);
            transport.Feed(new byte[] { 0x7b, 0x7d });

            Assert.Empty(received);
            var failure = Assert.Single(failures);
            Assert.Equal(JsonChannelFailureKind.Protocol, failure.Kind);
            Assert.Contains("control frame", failure.Error.Message);
        }
    }

    [Fact]
    public void T2617ContainsMalformedJsonInvalidUtf8AndReceiverFailures()
    {
        foreach (var body in new[] { new byte[] { 0x7b }, new byte[] { 0xff }, new byte[] { 0x7b, 0x7d } })
        {
            var transport = new FakeTransport();
            var failures = new List<Exception>();
            using var channel = new JsonChannel(transport, 64,
                (_, _) => throw new InvalidOperationException("receiver blew up"),
                (error, _) => failures.Add(error));

            transport.Feed(FrameBytes(body));

            Assert.IsAssignableFrom<Exception>(Assert.Single(failures));
        }
    }

    [Fact]
    public async Task T2618RejectsOversizedWritesAndClosedChannelWrites()
    {
        var transport = new FakeTransport();
        using var channel = new JsonChannel(transport, 20, Ignore, Ignore);

        var oversized = await Assert.ThrowsAsync<InvalidOperationException>(
            () => channel.SendAsync(new PtcJsonString(new string('x', 30))).WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Contains("queued bytes", oversized.Message);
        Assert.Empty(transport.Frames);

        channel.Close();
        channel.Close();
        var closed = await Assert.ThrowsAsync<InvalidOperationException>(
            () => channel.SendAsync(new PtcJsonString("x")).WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Contains("closed", closed.Message);
    }

    [Fact]
    public void T2619ReportsPeerEndWhileAProgramIsActive()
    {
        var transport = new FakeTransport();
        var failures = new List<(Exception Error, JsonChannelFailureKind Kind)>();
        using var channel = new JsonChannel(transport, 64, Ignore,
            (error, kind) => failures.Add((error, kind)));

        transport.End();

        var failure = Assert.Single(failures);
        Assert.Equal(JsonChannelFailureKind.Io, failure.Kind);
        Assert.Contains("ended", failure.Error.Message);
    }

    [Fact]
    public void T2620CloseStopsDispatchingDataEndAndError()
    {
        var transport = new FakeTransport();
        var received = new List<PtcJsonValue>();
        var failures = new List<Exception>();
        var channel = new JsonChannel(transport, 64, (value, _) => received.Add(value),
            (error, _) => failures.Add(error));
        channel.Close();

        transport.Feed(Frame(new PtcJsonNull()));
        transport.End();
        transport.Error(new InvalidOperationException("late"));

        Assert.Empty(received);
        Assert.Empty(failures);
    }

    [Fact]
    public async Task T2621CloseRejectsPendingWritesAndDrainSwallowsTheirFailures()
    {
        var transport = new FakeTransport { AutoComplete = false };
        using var channel = new JsonChannel(transport, 64, Ignore, Ignore);
        var pending = channel.SendAsync(new PtcJsonString("x"));

        channel.Close();

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => pending.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Contains("closed", error.Message);
        await channel.DrainAsync();
    }

    [Fact]
    public async Task T2622QueuedBytesCountUnsettledWritesAgainstTheSameCap()
    {
        var transport = new FakeTransport { AutoComplete = false };
        using var channel = new JsonChannel(transport, 10, Ignore, Ignore);
        var first = channel.SendAsync(new PtcJsonString("1234"));

        var second = await Assert.ThrowsAsync<InvalidOperationException>(
            () => channel.SendAsync(new PtcJsonString("1234")).WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Contains("queued bytes", second.Message);
        Assert.Single(transport.Frames);

        transport.CompleteWrite(0);
        await first;
        var third = channel.SendAsync(new PtcJsonString("1234"));
        transport.CompleteWrite(1);
        await third;
    }

    [Fact]
    public async Task T2623TransportErrorReportsIoAndCloseOnlySettlesWrites()
    {
        var transport = new FakeTransport { AutoComplete = false };
        var failures = new List<(Exception Error, JsonChannelFailureKind Kind)>();
        using var channel = new JsonChannel(transport, 64, Ignore,
            (error, kind) => failures.Add((error, kind)));
        var first = channel.SendAsync(new PtcJsonString("x"));

        transport.Error(new InvalidOperationException("transport failed"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => first);
        Assert.Equal(JsonChannelFailureKind.Io, Assert.Single(failures).Kind);

        var second = channel.SendAsync(new PtcJsonString("x"));
        transport.Close();
        var closed = await Assert.ThrowsAsync<InvalidOperationException>(
            () => second.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Contains("closed", closed.Message);
        Assert.Single(failures);
    }

    [Fact]
    public async Task T2624SerializedBytesUseTheSameMeterVocabularyAsThePrecheck()
    {
        var value = new PtcJsonString("你好🙂");
        var metered = JsonByteMeter.ValueBytesUpTo(value, 1024);
        Assert.NotNull(metered);
        Assert.Equal(metered.Value, PtcJsonValueBytes.Serialize(value).Length);

        var transport = new FakeTransport();
        using var channel = new JsonChannel(transport, 1024, Ignore, Ignore);
        await channel.SendAsync(value);
        var frame = Assert.Single(transport.Frames);
        Assert.Equal(metered.Value, (int)BinaryPrimitives.ReadUInt32BigEndian(frame.AsSpan(0, 4)));
        Assert.Equal(Text(PtcJsonValueBytes.Serialize(value)), Text(frame.AsSpan(4)));
    }

    [Fact]
    public async Task T3005SendRejectsNegativeZeroWithoutQueueingAFrame()
    {
        var transport = new FakeTransport();
        using var channel = new JsonChannel(transport, 1024, Ignore, Ignore);
        var negativeZero = new PtcJsonObject(new Dictionary<string, PtcJsonValue>
        {
            ["n"] = new PtcJsonNumber(-0.0),
        });
        var rejected = await Assert.ThrowsAsync<InvalidOperationException>(() => channel.SendAsync(negativeZero));
        Assert.Contains("exceeds", rejected.Message);
        Assert.Empty(transport.Frames);

        var positiveZero = new PtcJsonObject(new Dictionary<string, PtcJsonValue>
        {
            ["n"] = new PtcJsonNumber(0.0),
        });
        await channel.SendAsync(positiveZero);
        Assert.Equal("{\"n\":0}", Text(Assert.Single(transport.Frames).AsSpan(4)));
    }

    private static void Ignore(PtcJsonValue _, int __) { }

    private static void Ignore(Exception _, JsonChannelFailureKind __) { }

    private static string Text(ReadOnlySpan<byte> utf8) => System.Text.Encoding.UTF8.GetString(utf8);

    private static byte[] Frame(PtcJsonValue value) => FrameBytes(PtcJsonValueBytes.Serialize(value));

    private static byte[] FrameBytes(byte[] body)
    {
        var frame = new byte[4 + body.Length];
        BinaryPrimitives.WriteUInt32BigEndian(frame.AsSpan(0, 4), (uint)body.Length);
        body.CopyTo(frame, 4);
        return frame;
    }

    private sealed class FakeTransport : IJsonChannelTransport, IDisposable
    {
        private IJsonChannelSink? _sink;

        public bool AutoComplete { get; init; } = true;

        public List<byte[]> Frames { get; } = [];

        public List<TaskCompletionSource> Receipts { get; } = [];

        public void Attach(IJsonChannelSink sink) => _sink = sink;

        public void Detach() => _sink = null;

        public Task WriteAsync(ReadOnlyMemory<byte> frame)
        {
            Frames.Add(frame.ToArray());
            var receipt = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Receipts.Add(receipt);
            if (AutoComplete) receipt.SetResult();
            return receipt.Task;
        }

        public void Destroy() { }

        public void Feed(ReadOnlySpan<byte> data) => _sink?.OnData(data);

        public void Error(Exception error) => _sink?.OnError(error);

        public void End() => _sink?.OnEnd();

        public void Close() => _sink?.OnClose();

        public void CompleteWrite(int index) => Receipts[index].SetResult();

        public void Dispose() => _sink = null;
    }
}
