namespace Dsh.Llm.Replay;

using System.Runtime.CompilerServices;

using Dsh.Ai;
using Dsh.Session.Json;

/// <summary>
/// 把一条回放脚本条目播成 chunk 流（上游 <c>replayEntry</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>它是"脚本"与"流"之间唯一的一步。</b> 脚本存的是内容（条目是数据），
/// 而模型调用方要的是 <c>IAsyncEnumerable&lt;StreamChunk&gt;</c>——这一层负责把前者变成后者。
/// </para>
/// <para>
/// <b>⚠️ 三种条目的播放语义完全不同，其中 <c>throw</c> 最容易做错：</b>
/// </para>
/// <list type="bullet">
/// <item><c>chunks</c>：原样吐完。</item>
/// <item><c>throw</c>：**先把 <c>chunks</c> 全部吐完，再抛错**。这不是"抛错"而是
/// "重放抛错分支"——真实 provider 在流到一半挂掉时，调用方**已经看到了那些部分输出**。
/// 先抛错会让调用方看到一个空流 + 一个错误，而它在真实场景里看到的不是那样。</item>
/// <item><c>hang</c>：吐两个固定的 chunk（一个 <c>block-start</c> + 一个 <c>text-delta</c>），
/// 然后**停在那里等取消**。<c>readyFile</c> 是"我已经挂上了"的信号。</item>
/// </list>
/// <para>
/// <b>⚠️ 取消检查在每个 chunk 之前，而不是每次 yield 之后。</b> 上游写的是
/// <c>if (signal?.aborted) throw</c> 在 <c>yield</c> 之前——那样"已经取消"的调用
/// 连第一个 chunk 都不会吐。放到 <c>yield</c> 之后会让取消晚一个 chunk。
/// </para>
/// </remarks>
public static class ReplayEntryPlayer
{
    /// <summary><c>hang</c> 条目吐出的第一个 chunk 的文本块类型。</summary>
    public const string HangBlockType = "text";

    /// <summary><c>hang</c> 条目吐出的增量文本。</summary>
    public const string HangPartialText = "partial";

    /// <summary>回放一条脚本条目。</summary>
    /// <param name="entry">条目。</param>
    /// <param name="signal">取消信号。</param>
    /// <param name="pace">每条 chunk 之间的等待（<see langword="null"/> 表示不等待）。</param>
    /// <param name="signalReady">"我已经挂上了"的回调（对应 <c>hang</c> 的 <c>readyFile</c>）。</param>
    /// <returns>chunk 流。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="entry"/> 为 <see langword="null"/>。</exception>
    /// <remarks>
    /// <b>⚠️ <paramref name="pace"/> 用委托而不是 <see cref="TimeSpan"/>，是为了让调用方控制节奏。</b>
    /// 一个 <see cref="TimeSpan"/> 会把"怎么等"钉死在这里，而重放要能"等 0 秒"（快跑）
    /// 也能"等真实间隔"（看时序）——两种用法不该由这一层选。
    /// </remarks>
    public static async IAsyncEnumerable<StreamChunk> PlayAsync(
        ReplayEntry entry,
        CancellationToken signal = default,
        Func<CancellationToken, Task>? pace = null,
        Action? signalReady = null,
        [EnumeratorCancellation] CancellationToken enumeratorCancellation = default)
    {
        ArgumentNullException.ThrowIfNull(entry);

        // 两个取消来源合并：调用方显式传的 signal 与枚举器的取消令牌。
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(signal, enumeratorCancellation);
        var token = linked.Token;

        switch (entry)
        {
            case ReplayEntry.ChunksEntry chunks:
                foreach (var chunk in chunks.Chunks)
                {
                    await GateAsync(token, pace);
                    yield return chunk;
                }

                yield break;

            case ReplayEntry.ThrowEntry thrown:
                // ⚠️ **先吐完，再抛。** 真实 provider 流到一半挂掉时，调用方已经看到那些
                //    部分输出；先抛错会让它看到一个空流，而那不是它当时看到的东西。
                foreach (var chunk in thrown.Chunks)
                {
                    await GateAsync(token, pace);
                    yield return chunk;
                }

                throw new LlmError(thrown.Message, thrown.Code);

            case ReplayEntry.HangEntry hang:
                await GateAsync(token, pace);
                yield return new BlockStartChunk(0, HangBlockType);
                await GateAsync(token, pace);
                yield return new TextDeltaChunk(0, HangPartialText);

                signalReady?.Invoke();

                // ⚠️ 这里是**唯一**一个"永远不返回"的分支：它只在取消时退出。
                //    超时与取消的测试要的正是这个形状。
                await Task.Delay(Timeout.Infinite, token).ConfigureAwait(false);
                yield break;

            default:
                throw new InvalidOperationException(
                    $"replay entry kind \"{entry.Kind}\" has no playback implementation");
        }
    }

    /// <summary>每个 chunk 之前的闸门：先看取消，再按节奏等。</summary>
    /// <param name="token">取消令牌。</param>
    /// <param name="pace">节奏委托。</param>
    /// <returns>可等待的任务。</returns>
    /// <exception cref="OperationCanceledException">已取消。</exception>
    /// <remarks>
    /// <b>⚠️ 检查顺序是"取消 → 等待"。</b> 反过来的话，一次已经取消的调用要先把
    /// 节奏等完才会发现取消——在 <c>pace</c> 是真实间隔时那会白等一场。
    /// </remarks>
    private static async Task GateAsync(CancellationToken token, Func<CancellationToken, Task>? pace)
    {
        token.ThrowIfCancellationRequested();
        if (pace is not null)
        {
            await pace(token).ConfigureAwait(false);
        }

        token.ThrowIfCancellationRequested();
    }
}
