namespace Dsh.Rpc;

using System.Runtime.CompilerServices;

/// <summary>
/// 把一条 <see cref="IAsyncEnumerable{T}"/> 变成一个下行帧序列（上游
/// <c>api/gateway/src/index.ts</c> 的 <c>cancellableStream</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 这个类的职责就一句话：把"异步迭代器"翻译成"帧流"。</b>
/// 上游的流载具之所以要这一层，是因为异步迭代器的语义比帧丰富：
/// 它有"下一次取值"（可挂起）、"提前放弃"（<c>return</c>）、"抛错"（区分业务错与取消）
/// 三种出口，而帧只有 <c>next</c> / <c>end</c> / <c>error</c> 三种形态。
/// 翻译的关键不在于映射，而在于**哪一种迭代器出口该落到哪一种帧，以及收尾顺序**。
/// </para>
/// <para>
/// <b>⚠️ 四条纪律（都来自上游注释，逐条落地）：</b>
/// </para>
/// <list type="number">
/// <item><b>取消要能打断"卡在 next 上"的流。</b> 上游用
/// <c>Promise.race([iterator.next(), aborted])</c>——只检查 <c>signal.aborted</c> 不够，
/// 因为一个挂在 <c>MoveNextAsync</c> 上的流永远不会回到循环体。
/// 本仓用 <see cref="Task.WhenAny(Task, Task)"/> 表达同一件事。</item>
/// <item><b>取消与业务失败要分开。</b> 上游 <c>streamAbortFailure</c>：如果中止原因本身是
/// 一个 Remote 失败（说明是载具在打断这条流，比如上行溢出），就原样抛；
/// 否则包装成"已取消"。**两者对调用方的含义完全不同**：一个是"你的流坏了"，
/// 一个是"你叫停的"。</item>
/// <item><b>收尾先关上行、再退方法自己的迭代器。</b> 上游注释原文：
/// *"The uplink closes first so a method blocked on <c>uplink.next()</c> unwinds
/// before its iterator is asked to return."* 反过来会让一个卡在等上行的方法收到
/// <c>return()</c> 却还在等输入，收不干净。</item>
/// <item><b>正常结束 → <c>end</c> 帧；抛错 → <c>error</c> 帧。</b>
/// 两者都是"流的终点"，区别只在调用方拿到的是"成功"还是"失败"。</item>
/// </list>
/// </remarks>
public static class RemoteStreamWriter
{
    /// <summary>
    /// 把一条异步序列写成帧序列。
    /// </summary>
    /// <param name="streamId">这条流的身份。</param>
    /// <param name="source">业务方法返回的序列。</param>
    /// <param name="serialize">把一项转成 JSON 文本。</param>
    /// <param name="onUplinkClose">收尾时先执行的动作（关上行）；省略时不做。</param>
    /// <param name="onFailure">把异常折成 <c>(code, message)</c>；省略时用 <see cref="DefaultFailure"/>。</param>
    /// <param name="signal">取消。</param>
    /// <returns>帧序列：零或多个 <see cref="DownlinkItemFrame"/>，最后恰有一个终点帧。</returns>
    /// <remarks>
    /// <b>⚠️ 终点帧恰好一个，且一定是最后一条。</b> 这不是约定而是本类的不变式：
    /// 序列要么以 <see cref="DownlinkEndFrame"/> 结束（正常），要么以
    /// <see cref="DownlinkErrorFrame"/> 结束（失败）。判据钉的就是这一条——
    /// 少了它，调用方会永远等下去。
    /// </remarks>
    public static async IAsyncEnumerable<RemoteFrame> WriteAsync<T>(
        string streamId,
        IAsyncEnumerable<T> source,
        Func<T, string> serialize,
        Func<CancellationToken, Task>? onUplinkClose = null,
        Func<Exception, (string Code, string Message)>? onFailure = null,
        [EnumeratorCancellation] CancellationToken signal = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(streamId);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(serialize);

        var fail = onFailure ?? DefaultFailure;
        var enumerator = source.GetAsyncEnumerator(signal);

        try
        {
            while (true)
            {
                // ⚠️ 纪律 1：取消要能打断"卡在 MoveNextAsync 上"的流。
                //    仅检查 signal.IsCancellationRequested 不够——挂住的那次等待不会回到这里。
                var move = enumerator.MoveNextAsync().AsTask();
                if (move.IsCompleted)
                {
                    // 快路径：已经很常见的"同步完成"情形，不必造一个无用的等待任务。
                    if (!move.GetAwaiter().GetResult()) break;
                }
                else
                {
                    var cancelled = new TaskCompletionSource<bool>(
                        TaskCreationOptions.RunContinuationsAsynchronously);
                    await using var registration = signal.Register(
                        static state => ((TaskCompletionSource<bool>)state!).TrySetResult(false),
                        cancelled);

                    if (await Task.WhenAny(move, cancelled.Task).ConfigureAwait(false) != move)
                    {
                        // 取消赢了：不再等那次挂起的 MoveNextAsync（它可能永远不回来）。
                        yield return new DownlinkErrorFrame
                        {
                            StreamId = streamId,
                            Code = RemoteStreamErrorCodes.Cancelled,
                            Message = $"Remote stream '{streamId}' was cancelled",
                        };
                        yield break;
                    }

                    if (!await move.ConfigureAwait(false)) break;
                }

                yield return new DownlinkItemFrame
                {
                    StreamId = streamId,
                    ValueJson = serialize(enumerator.Current),
                };
            }

            yield return new DownlinkEndFrame { StreamId = streamId };
        }
        finally
        {
            // ⚠️ 纪律 3：先关上行，再退方法自己的迭代器。
            if (onUplinkClose is not null)
            {
                try
                {
                    await onUplinkClose(CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception)
                {
                    // 关上行失败不该盖掉真正的流失败——真正的原因已经在 error 帧里了。
                }
            }

            try
            {
                await enumerator.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception)
            {
                // 同上：清理异常不改变已经交付的终点帧。
            }
        }
    }

    /// <summary>
    /// 把一条异步序列写成帧序列，并把异常折成 <see cref="DownlinkErrorFrame"/>。
    /// </summary>
    /// <param name="streamId">这条流的身份。</param>
    /// <param name="source">业务方法返回的序列。</param>
    /// <param name="serialize">把一项转成 JSON 文本。</param>
    /// <param name="onUplinkClose">收尾时先执行的动作（关上行）。</param>
    /// <param name="onFailure">把异常折成 <c>(code, message)</c>。</param>
    /// <param name="signal">取消。</param>
    /// <returns>帧序列：零或多个 <see cref="DownlinkItemFrame"/>，最后恰有一个终点帧。</returns>
    /// <remarks>
    /// <b>⚠️ 这一层把"抛错"翻译成"error 帧"，所以它自己永不抛。</b>
    /// 差异在于：<see cref="WriteAsync{T}"/> 让异常冒给调用方（载具可能想自己处理），
    /// 这个方法则把它变成协议的一部分——<b>流的失败是流的内容，不是载具的故障。</b>
    /// 上游取的是后者（<c>server.failure(error)</c> 折成 <c>{code, message, details}</c>）。
    /// </remarks>
    public static async IAsyncEnumerable<RemoteFrame> WriteTerminatedAsync<T>(
        string streamId,
        IAsyncEnumerable<T> source,
        Func<T, string> serialize,
        Func<CancellationToken, Task>? onUplinkClose = null,
        Func<Exception, (string Code, string Message)>? onFailure = null,
        [EnumeratorCancellation] CancellationToken signal = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(streamId);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(serialize);

        var fail = onFailure ?? DefaultFailure;
        var enumerator = source.GetAsyncEnumerator(signal);

        try
        {
            while (true)
            {
                RemoteFrame? failureFrame = null;
                var move = enumerator.MoveNextAsync().AsTask();
                if (move.IsCompleted)
                {
                    try
                    {
                        if (!move.GetAwaiter().GetResult()) break;
                    }
                    catch (Exception error)
                    {
                        failureFrame = ToErrorFrame(streamId, error, fail);
                    }
                }
                else
                {
                    var cancelled = new TaskCompletionSource<bool>(
                        TaskCreationOptions.RunContinuationsAsynchronously);
                    await using var registration = signal.Register(
                        static state => ((TaskCompletionSource<bool>)state!).TrySetResult(false),
                        cancelled);

                    if (await Task.WhenAny(move, cancelled.Task).ConfigureAwait(false) != move)
                    {
                        failureFrame = new DownlinkErrorFrame
                        {
                            StreamId = streamId,
                            Code = RemoteStreamErrorCodes.Cancelled,
                            Message = $"Remote stream '{streamId}' was cancelled",
                        };
                    }
                    else
                    {
                        try
                        {
                            if (!await move.ConfigureAwait(false)) break;
                        }
                        catch (Exception error)
                        {
                            failureFrame = ToErrorFrame(streamId, error, fail);
                        }
                    }
                }

                if (failureFrame is not null)
                {
                    yield return failureFrame;
                    yield break;
                }

                yield return new DownlinkItemFrame
                {
                    StreamId = streamId,
                    ValueJson = serialize(enumerator.Current),
                };
            }

            yield return new DownlinkEndFrame { StreamId = streamId };
        }
        finally
        {
            if (onUplinkClose is not null)
            {
                try
                {
                    await onUplinkClose(CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception)
                {
                    // 见 WriteAsync 的同处说明。
                }
            }

            try
            {
                await enumerator.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception)
            {
                // 同上。
            }
        }
    }

    /// <summary>把异常折成错误帧。</summary>
    /// <param name="streamId">流身份。</param>
    /// <param name="error">抛出的异常。</param>
    /// <param name="fail">折叠器。</param>
    /// <returns>错误帧。</returns>
    private static DownlinkErrorFrame ToErrorFrame(
        string streamId,
        Exception error,
        Func<Exception, (string Code, string Message)> fail)
    {
        var (code, message) = fail(error);
        return new DownlinkErrorFrame { StreamId = streamId, Code = code, Message = message };
    }

    /// <summary>默认的异常折叠：取消单独一码，其余走通用失败码。</summary>
    /// <param name="error">抛出的异常。</param>
    /// <returns><c>(code, message)</c>。</returns>
    /// <remarks>
    /// <b>⚠️ 消息只带异常类型名与 Message，不带栈。</b> 栈是本地诊断信息，
    /// 跨到线上会让协议帧带上实现细节（而且行号在 Release 里没有意义）。
    /// </remarks>
    public static (string Code, string Message) DefaultFailure(Exception error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return error is OperationCanceledException
            ? (RemoteStreamErrorCodes.Cancelled, error.Message)
            : (RemoteStreamErrorCodes.Failed, $"{error.GetType().Name}: {error.Message}");
    }
}

/// <summary>
/// 流终点帧上的稳定错误码（上游 <c>RemoteStreamFailure.code</c> 的本仓用词）。
/// </summary>
/// <remarks>
/// <b>⚠️ 只有两个码，且刻意不细分。</b> 上游的失败码来自 `typert` 那一套
/// （`gateway/*` 21 个），但那些描述的是**调用准入**的失败（参数不对、服务不在、
/// 访问被拒），而**已经开始的流**只剩两种结局：被取消、或业务自己炸了。
/// 细分会诱使调用方按码分支处理，而那些分支在流场景里没有对应的修复动作。
/// </remarks>
public static class RemoteStreamErrorCodes
{
    /// <summary>流被取消（调用方叫停，或载具在打断它）。</summary>
    public const string Cancelled = "stream/cancelled";

    /// <summary>业务方法自己抛了。</summary>
    public const string Failed = "stream/failed";
}
