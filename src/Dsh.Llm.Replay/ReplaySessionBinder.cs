namespace Dsh.Llm.Replay;

using System.Runtime.CompilerServices;

using Dsh.Ai;
using Dsh.Session.Json;

/// <summary>
/// 把活的会话绑定到录下来的脚本上，并按调用顺序取条目（上游 <c>installLlmReplay</c> 的状态机）。
/// </summary>
/// <remarks>
/// <para>
/// <b>它管的是"哪一次调用喂哪一条脚本"。</b> 一个场景可能录了多个会话（父＋子代理），
/// 而重放时这些会话是新生成的 id——所以必须按**首次调用的先后顺序**把新 id 绑到录下的脚本上。
/// </para>
/// <para>
/// <b>⚠️ 没有 <c>sessionId</c> 的调用共用一个匿名键。</b> 它们全部算同一个"匿名会话"，
/// 因此共享一条脚本与一个游标。给每次匿名调用各绑一条脚本会让"单会话场景"在第二次调用时
/// 就撞上"脚本耗尽"——**而那本来是完全正常的重放**。
/// </para>
/// <para>
/// <b>⚠️ 游标是"先自增再取条目"。</b> 这样错误信息里的 <c>#N</c> 是**第几次调用**（1 基），
/// 而不是"数组下标"——两者在人读的时候差一，而错误信息就是给人读的。
/// </para>
/// <para>
/// <b>⚠️ "未录制的会话"这条错误必须推迟到消费时才抛。</b> 上游的注释写得很清楚：
/// 监听器**必须返回一个 <see cref="IAsyncEnumerable{T}"/>，不能抛**。在绑定那一刻抛
/// 会让整个 provider 的注册链断掉，而真正的问题只是"这一次调用没有脚本"。
/// </para>
/// </remarks>
public sealed class ReplaySessionBinder
{
    /// <summary>没有 <c>sessionId</c> 的调用共用的键（含 NUL 字符，不可能与真 id 撞）。</summary>
    public const string AnonymousKey = "\0anon\0";

    private readonly IReadOnlyList<IReadOnlyList<ReplayEntry>> _scripts;
    private readonly Dictionary<string, BoundState> _bound = new(StringComparer.Ordinal);
    private readonly string?[] _liveSessionIds;
    private int _nextScript;

    /// <summary>造一个绑定器。</summary>
    /// <param name="scripts">每个会话一份脚本，**按绑定顺序**。</param>
    /// <exception cref="ArgumentNullException"><paramref name="scripts"/> 为 <see langword="null"/>。</exception>
    public ReplaySessionBinder(IReadOnlyList<IReadOnlyList<ReplayEntry>> scripts)
    {
        ArgumentNullException.ThrowIfNull(scripts);

        _scripts = scripts;
        _liveSessionIds = new string?[scripts.Count];
    }

    /// <summary>已经绑定出去的脚本数。</summary>
    /// <remarks>
    /// <b>⚠️ 它只为可观察性存在</b>（判据要能分辨"还没绑完"与"绑完了"），不参与判断逻辑。
    /// </remarks>
    public int BoundScriptCount => _nextScript;

    /// <summary>脚本总数。</summary>
    public int ScriptCount => _scripts.Count;

    /// <summary>取一次调用的条目。</summary>
    /// <param name="sessionId">活的会话 id；<see langword="null"/> 表示匿名调用。</param>
    /// <returns>这次调用该喂的条目，或一条推迟到消费时才抛的失败。</returns>
    /// <exception cref="ArgumentNullException">仅当 <paramref name="sessionId"/> 为空串时不会抛。</exception>
    /// <remarks>
    /// <b>⚠️ 它**永不抛**。</b> 三种失败（未录制的会话、脚本耗尽）都包装成返回值，
    /// 由消费方在枚举时抛出——那条链必须是流，不能是异常。
    /// </remarks>
    public ReplayCall Take(string? sessionId)
    {
        var key = sessionId ?? AnonymousKey;
        var scriptIndex = -1;

        if (!_bound.TryGetValue(key, out var state))
        {
            if (_nextScript >= _scripts.Count)
            {
                // 活会话比录下来的多 —— 出现了一个没录过的子代理。
                // 把失败推迟进返回的流（监听器必须返回流，不能抛）。
                var seen = _nextScript;
                return ReplayCall.Unrecorded(
                    $"llm-replay: a model call arrived from an unrecorded session (#{seen + 1}); "
                    + $"the scenario recorded only {_scripts.Count} session(s) — re-record it");
            }

            scriptIndex = _nextScript;
            _nextScript += 1;
            state = new BoundState(_scripts[scriptIndex]);
            _bound.Add(key, state);
            if (!string.Equals(key, AnonymousKey, StringComparison.Ordinal))
            {
                _liveSessionIds[scriptIndex] = key;
            }
        }

        // ⚠️ **先自增再取条目**：错误信息里的 #N 因此是"第几次调用"（1 基），
        //    而不是"数组下标"——两者在人读的时候差一，而错误信息就是给人读的。
        var index = state.Cursor;
        state.Cursor += 1;

        if (index >= state.Entries.Count)
        {
            return ReplayCall.Exhausted(
                $"llm-replay: script exhausted — session requested model call #{index + 1} "
                + $"but its script has only {state.Entries.Count}; re-record the scenario");
        }

        return ReplayCall.Ready(state.Entries[index], _liveSessionIds);
    }

    /// <summary>断言整份 fixture 被完整消费（上游 <c>assertConsumed</c>）。</summary>
    /// <exception cref="InvalidOperationException">还有脚本没绑，或某个会话没把脚本吃完。</exception>
    /// <remarks>
    /// <para>
    /// <b>两条独立的判据，都会收集后再一起报：</b>
    /// </para>
    /// <list type="number">
    /// <item><b>有脚本从未被绑定</b>——场景录了 N 个会话，但这次只跑了 M &lt; N 个。
    /// 那通常意味着某个子代理没被触发，而这套测试本来要测的就是它。</item>
    /// <item><b>某个会话没把脚本吃完</b>——它只驱动了若干次调用就结束了。
    /// 那意味着场景提前收敛，后半段没被验证。</item>
    /// </list>
    /// <para>
    /// <b>⚠️ 两条一起报而不是报第一条就抛。</b> 一次修好一个问题的循环很贵；
    /// 而这两条**互不影响**，同时看到它们能一次改对。
    /// </para>
    /// </remarks>
    public void AssertConsumed()
    {
        var problems = new List<string>(2);

        if (_nextScript < _scripts.Count)
        {
            problems.Add($"{_scripts.Count - _nextScript} recorded script(s) never bound to a live session");
        }

        foreach (var pair in _bound)
        {
            var state = pair.Value;
            if (state.Cursor < state.Entries.Count)
            {
                var who = string.Equals(pair.Key, AnonymousKey, StringComparison.Ordinal)
                    ? "the anonymous session"
                    : $"session {pair.Key}";
                problems.Add($"{who} consumed {state.Cursor}/{state.Entries.Count} recorded call(s)");
            }
        }

        if (problems.Count > 0)
        {
            throw new InvalidOperationException(
                $"llm-replay: fixture not fully consumed — {string.Join("; ", problems)}; "
                + "the scenario drove fewer model calls than recorded");
        }
    }

    /// <summary>一个会话的绑定状态。</summary>
    private sealed class BoundState(IReadOnlyList<ReplayEntry> entries)
    {
        /// <summary>这个会话的脚本。</summary>
        public IReadOnlyList<ReplayEntry> Entries { get; } = entries;

        /// <summary>已经取走的条目数。</summary>
        public int Cursor { get; set; }
    }
}

/// <summary>一次调用的结论。</summary>
/// <remarks>
/// <b>⚠️ 它是"结论"而不是"条目或异常"。</b> 上游把失败推迟进返回的流，
/// 所以这一层不能抛——把三种结局做成三个静态构造，调用方必须显式处理。
/// </remarks>
public sealed class ReplayCall
{
    private ReplayCall(
        ReplayEntry? entry,
        string? failure,
        IReadOnlyList<string?>? liveSessionIds)
    {
        Entry = entry;
        Failure = failure;
        LiveSessionIds = liveSessionIds;
    }

    /// <summary>这次调用该喂的条目；失败时为 <see langword="null"/>。</summary>
    public ReplayEntry? Entry { get; }

    /// <summary>推迟到消费时才抛的失败信息；正常时为 <see langword="null"/>。</summary>
    public string? Failure { get; }

    /// <summary>当前已绑定的活会话 id（<c>{{session:N}}</c> 令牌用）。</summary>
    /// <remarks>
    /// <b>⚠️ 它是"到目前为止"的快照，不是终态。</b> 子代理可能在后续调用里才绑上，
    /// 所以每取一次都要拿到最新的那份——缓存住会让后面的令牌解析不出值。
    /// </remarks>
    public IReadOnlyList<string?>? LiveSessionIds { get; }

    /// <summary>这次调用有脚本可播。</summary>
    /// <param name="entry">条目。</param>
    /// <param name="liveSessionIds">当前绑定的会话 id。</param>
    /// <returns>结论。</returns>
    internal static ReplayCall Ready(ReplayEntry entry, IReadOnlyList<string?> liveSessionIds) =>
        new(entry, null, liveSessionIds);

    /// <summary>这次调用来自一个没录过的会话。</summary>
    /// <param name="failure">失败信息。</param>
    /// <returns>结论。</returns>
    internal static ReplayCall Unrecorded(string failure) => new(null, failure, null);

    /// <summary>这个会话的脚本已经用完了。</summary>
    /// <param name="failure">失败信息。</param>
    /// <returns>结论。</returns>
    internal static ReplayCall Exhausted(string failure) => new(null, failure, null);
}
