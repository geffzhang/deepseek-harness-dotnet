namespace Dsh.Rpc.Tests;

using System.Text;

/// <summary>
/// 有界上行窗口（上游 <c>UplinkInbox</c>）：半关闭、溢出、迟到帧与单消费者。
/// </summary>
public sealed class RemoteUplinkWindowTests
{
    [Fact]
    public async Task T2468ItemsQueuedBeforeTheReaderAreDrainedThenEnded()
    {
        var window = new RemoteUplinkWindow("s");
        window.Push("\"a\"", 20);
        window.Push("\"b\"", 20);
        window.End();

        Assert.Equal(["\"a\"", "\"b\""], await CollectAsync(window));
        Assert.Equal(0, window.BufferedBytes);
    }

    [Fact]
    public async Task T2469AnItemAfterEndFailsTheStreamButNotTheConnection()
    {
        var window = new RemoteUplinkWindow("s");
        window.End();

        window.Push("\"late\"", 20);

        var failure = await Assert.ThrowsAsync<RemoteUplinkException>(async () =>
        {
            await foreach (var _ in window.ReadAsync())
            {
            }
        });
        Assert.Equal("gateway/protocol", failure.Code);
        window.Push("\"later\"", 20); // 失败后静默丢弃，不追加新失败。
    }

    [Fact]
    public async Task T2470OverflowFailsWithItsOwnWireCode()
    {
        var window = new RemoteUplinkWindow("s", maxBytes: 30);

        window.Push("\"a\"", 20);
        window.Push("\"b\"", 20);

        var failure = await Assert.ThrowsAsync<RemoteUplinkException>(async () =>
        {
            await foreach (var _ in window.ReadAsync())
            {
            }
        });
        Assert.Equal("gateway/uplink-overflow", failure.Code);
    }

    [Fact]
    public async Task T2471CloseDropsUnreadItemsAndEndsPendingReads()
    {
        var window = new RemoteUplinkWindow("s");
        window.Push("\"a\"", 20);
        window.Close();

        Assert.Empty(await CollectAsync(window));
        Assert.Equal(0, window.BufferedBytes);
    }

    [Fact]
    public async Task T2472CancellationWakesAPendingRead()
    {
        var window = new RemoteUplinkWindow("s");
        using var cts = new CancellationTokenSource();
        var read = CollectAsync(window, cts.Token);
        await Task.Yield();

        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => read);
    }

    [Fact]
    public async Task T2473TheWindowAllowsExactlyOneConsumer()
    {
        var window = new RemoteUplinkWindow("s");
        var first = CollectAsync(window);
        await Task.Yield();

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await foreach (var _ in window.ReadAsync())
            {
            }
        });
        Assert.Equal("uplink window already has a consumer", failure.Message);
        window.End();
        await first;
    }

    [Fact]
    public void T2474OverheadIsChargedForTheEnvelopeNotTheValue()
    {
        var shortId = RemoteUplinkWindow.OverheadBytes("s");
        var longId = RemoteUplinkWindow.OverheadBytes(string.Concat(Enumerable.Repeat("很长", 20)));

        Assert.True(shortId > 0);
        Assert.True(longId > shortId);
        Assert.Equal(
            Encoding.UTF8.GetByteCount(string.Concat(Enumerable.Repeat("很长", 20))) - Encoding.UTF8.GetByteCount("s"),
            longId - shortId);
    }

    private static async Task<List<string>> CollectAsync(RemoteUplinkWindow window, CancellationToken signal = default)
    {
        var result = new List<string>();
        await foreach (var item in window.ReadAsync(signal))
        {
            result.Add(item);
        }

        return result;
    }
}
