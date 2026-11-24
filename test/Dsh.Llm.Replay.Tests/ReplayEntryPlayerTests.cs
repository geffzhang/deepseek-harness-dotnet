namespace Dsh.Llm.Replay.Tests;

using Dsh.Ai;
using Dsh.Llm.Replay;
using Dsh.Session.Json;

/// <summary>
/// 回放条目播放的判据（§624）。
/// </summary>
/// <remarks>
/// <para>
/// <b>它是"脚本"与"流"之间唯一的一步。</b> 脚本存内容，调用方要
/// <c>IAsyncEnumerable&lt;StreamChunk&gt;</c>——这一层负责把前者变成后者。
/// </para>
/// <para>
/// <b>这组判据的重心在 <c>throw</c> 分支的**顺序**：先吐完再抛。</b>
/// 先抛错会让调用方看到一个空流 + 一个错误，而它在真实场景里看到的不是那样。
/// </para>
/// </remarks>
public sealed class ReplayEntryPlayerTests
{
    private static async Task<List<StreamChunk>> CollectAsync(
        ReplayEntry entry, CancellationToken signal = default)
    {
        var chunks = new List<StreamChunk>();
        await foreach (var chunk in ReplayEntryPlayer.PlayAsync(entry, signal))
        {
            chunks.Add(chunk);
        }

        return chunks;
    }

    private static ReplayEntry.ChunksEntry Chunks(params string[] texts) =>
        new([.. texts.Select(text => (StreamChunk)new TextDeltaChunk(0, text))]);

    [Fact]
    public async Task AChunksEntryYieldsEveryChunkInOrder()
    {
        var chunks = await CollectAsync(Chunks("a", "b", "c"));

        Assert.Equal(["a", "b", "c"], chunks.Select(c => Assert.IsType<TextDeltaChunk>(c).Text));
    }

    [Fact]
    public async Task AChunksEntryWithNoChunksYieldsNothing()
    {
        Assert.Empty(await CollectAsync(new ReplayEntry.ChunksEntry([])));
    }

    [Fact]
    public async Task AThrowEntryYieldsItsChunksBeforeThrowing()
    {
        // ⚠️ **本片最要紧的一条。** `throw` 是**重放抛错分支**，不是"抛错"。
        //    真实 provider 流到一半挂掉时，调用方**已经看到了那些部分输出**。
        //    先抛错会让它看到一个空流——那不是它当时看到的东西。
        var entry = new ReplayEntry.ThrowEntry(
            [new TextDeltaChunk(0, "partial-before-failure")], "boom", "E_BOOM");

        var chunks = new List<StreamChunk>();
        var error = await Assert.ThrowsAsync<LlmError>(async () =>
        {
            await foreach (var chunk in ReplayEntryPlayer.PlayAsync(entry))
            {
                chunks.Add(chunk);
            }
        });

        // 两个断言都要：**先吐出来**，然后才抛。
        Assert.Equal("partial-before-failure", Assert.IsType<TextDeltaChunk>(Assert.Single(chunks)).Text);
        Assert.Equal("boom", error.Message);
        Assert.Equal("E_BOOM", error.Code);
    }

    [Fact]
    public async Task AThrowEntryWithNoChunksThrowsImmediately()
    {
        var entry = new ReplayEntry.ThrowEntry([], "immediate", "E_IMM");

        var error = await Assert.ThrowsAsync<LlmError>(async () =>
        {
            await foreach (var _ in ReplayEntryPlayer.PlayAsync(entry))
            {
                Assert.Fail("a chunk-less throw entry must not yield anything");
            }
        });

        Assert.Equal("immediate", error.Message);
    }

    [Fact]
    public async Task AHangEntryYieldsItsTwoChunksThenWaitsForever()
    {
        // ⚠️ `hang` 只在取消时退出——这正是超时与取消测试要的形状。
        using var cts = new CancellationTokenSource();
        var chunks = new List<StreamChunk>();
        var ready = false;

        var task = Task.Run(async () =>
        {
            await foreach (var chunk in ReplayEntryPlayer.PlayAsync(
                new ReplayEntry.HangEntry(), cts.Token, signalReady: () => ready = true))
            {
                chunks.Add(chunk);
            }
        });

        // 等它把两个 chunk 吐完并挂上（用 ready 信号当同步点，不等时间）。
        for (var spin = 0; spin < 200 && !ready; spin++)
        {
            await Task.Delay(5);
        }

        Assert.True(ready, "the hang entry should have signalled ready");
        Assert.Equal(2, chunks.Count);
        Assert.Equal("block-start", chunks[0].Type);
        Assert.Equal("text-delta", chunks[1].Type);
        Assert.False(task.IsCompleted, "a hang entry must not complete before cancellation");

        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
    }

    [Fact]
    public async Task ACancelledSignalStopsBeforeTheFirstChunk()
    {
        // ⚠️ 取消检查在**每个 chunk 之前**。放到 yield 之后会让取消晚一个 chunk。
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (var _ in ReplayEntryPlayer.PlayAsync(Chunks("a", "b"), cts.Token))
            {
                Assert.Fail("a cancelled replay must not yield");
            }
        });
    }

    [Fact]
    public async Task GCancellationBetweenChunksIsObserved()
    {
        using var cts = new CancellationTokenSource();
        var seen = 0;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (var _ in ReplayEntryPlayer.PlayAsync(Chunks("a", "b", "c"), cts.Token))
            {
                seen += 1;
                await cts.CancelAsync();
            }
        });

        // 第一条吐出来之后被取消 ⇒ 只看到一条。
        Assert.Equal(1, seen);
    }

    [Fact]
    public async Task PaceIsConsultedOncePerChunk()
    {
        var calls = 0;
        var chunks = new List<StreamChunk>();

        await foreach (var chunk in ReplayEntryPlayer.PlayAsync(
            Chunks("a", "b"), pace: _ =>
            {
                calls += 1;
                return Task.CompletedTask;
            }))
        {
            chunks.Add(chunk);
        }

        Assert.Equal(2, chunks.Count);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task AThrowingPaceStopsTheStream()
    {
        var chunks = new List<StreamChunk>();

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await foreach (var chunk in ReplayEntryPlayer.PlayAsync(
                Chunks("a", "b"), pace: _ => throw new InvalidOperationException("pace broke")))
            {
                chunks.Add(chunk);
            }
        });

        Assert.Empty(chunks);
    }

    [Fact]
    public async Task NullEntryIsRejected()
    {
        await Assert.ThrowsAsync<ArgumentNullException>(async () =>
        {
            await foreach (var _ in ReplayEntryPlayer.PlayAsync(null!))
            {
                // never reached
            }
        });
    }
}
