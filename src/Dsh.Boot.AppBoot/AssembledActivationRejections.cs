namespace Dsh.Boot.AppBoot;

/// <summary>
/// 启动审计期间"已经折进诊断"的拒绝原因（上游 <c>assembledActivationRejections</c>，<c>C196</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>为什么按引用计数而不是一张 <c>HashSet</c>。</b> 同一个失败原因可以被多条配置行共用
/// （Loader 派生并丢掉的那份 rejected promise），也可以有两段审计窗口在时间上重叠。
/// 上游用 <c>Map&lt;unknown, number&gt;</c>：<c>retain</c> 加一、<c>release</c> 减一、归零才删。
/// 换成集合的话，先结束的那段窗口会把还活着的另一段窗口的豁免一起抹掉——
/// 症状是"同一次启动失败偶尔报两次"，而它只在并发时复现。
/// </para>
/// <para>
/// <b>按引用，不按值。</b> 两个 <see cref="Exception"/> 消息逐字相同也不是同一个拒绝；
/// 用值相等会把一个恰好同消息的无关失败豁免掉。<c>null</c> 用一个哨兵键登记，
/// 因为上游的 <c>Map</c> 同样能装 <c>undefined</c>。
/// </para>
/// <para>
/// <b>窗口 = <c>StartupAudit.AuditAsync</c> 的诊断/抛错那一段。</b> 上游
/// <c>observeLoaderRejectionCheckpoint</c> 在 <c>collectInactiveEntries</c> 末尾
/// <c>await</c> 一次 <c>setImmediate</c>，所以"审计这个 promise 完成之前"就是它的可观察边界。
/// 本仓 <c>using var</c> 的租约在方法返回（或抛 <c>StartupError</c>）时释放，边界逐字对齐；
/// 更早的收集期那一半由 <c>C195</c> 的载体差（.NET 的
/// <see cref="TaskScheduler.UnobservedTaskException"/> 在终结器时才触发）覆盖不到，
/// 按既有口径记在别处，不在这里假装有第二个事件循环。
/// </para>
/// </remarks>
internal static class AssembledActivationRejections
{
    private static readonly object Gate = new();
    private static readonly object NullReason = new();
    private static readonly Dictionary<object, int> Counts = new(ReferenceEqualityComparer.Instance);

    /// <summary>把一批失败原因登记到影子表，返回一段在 <c>Dispose</c> 时释放的租约。</summary>
    /// <param name="reasons">失败原因；同一个对象出现几次就加几次。</param>
    /// <returns>租约；调用方必须在窗口结束时释放。</returns>
    internal static IDisposable Retain(IEnumerable<object?> reasons)
    {
        ArgumentNullException.ThrowIfNull(reasons);

        var keys = reasons.Select(KeyOf).ToArray();
        lock (Gate)
        {
            foreach (var key in keys)
            {
                Counts.TryGetValue(key, out var count);
                Counts[key] = count + 1;
            }
        }

        return new Lease(keys);
    }

    /// <summary>这个拒绝原因是不是已经折进启动诊断了。</summary>
    /// <param name="reason">进程拒绝事件给出的那个值。</param>
    /// <returns>在影子表里为 <see langword="true"/>。</returns>
    internal static bool Contains(object? reason)
    {
        var key = KeyOf(reason);
        lock (Gate)
        {
            return Counts.ContainsKey(key);
        }
    }

    private static object KeyOf(object? reason) => reason ?? NullReason;

    private sealed class Lease(object[] keys) : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            // 租约只能释放一次：一次 `using` 被复制成两次 Dispose 不该把别人的计数减掉。
            if (Interlocked.Exchange(ref _released, 1) != 0)
            {
                return;
            }

            lock (Gate)
            {
                foreach (var key in keys)
                {
                    if (!Counts.TryGetValue(key, out var count))
                    {
                        continue;
                    }

                    if (count <= 1)
                    {
                        Counts.Remove(key);
                    }
                    else
                    {
                        Counts[key] = count - 1;
                    }
                }
            }
        }
    }
}
