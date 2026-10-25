namespace Dsh.Session;

/// <summary>一份可采纳（可恢复）种子的事件的别名状态（上游 <c>SessionSeedEventState</c>）。</summary>
/// <remarks>
/// <para>
/// <b>两个取值区分的是"我能不能就地采纳"。</b> <see cref="Detached"/> 表示事件归我独占，
/// 于是可以只校验、不复制；<see cref="SharedFrozen"/> 表示其中有的值与别处共享但已深冻结，
/// 于是同样可以就地采纳，不必再走一遍复制。
/// </para>
/// <para>
/// <b>本仓目前没有第二条路。</b> 上游 <c>Session</c> 的快照语义靠 <c>snapshotJsonValue</c>
/// （一次无损 JSON 往返）实现，而那个边界在本仓属于 JSONL 读写器（`C115`）。
/// 所以本枚举现在只用来表达"这次构造是恢复而不是快照"，
/// 决定的是要不要在种子循环里复制外壳、以及 <see cref="Session.FirstLifecycleSeq"/> 从哪开始。
/// </para>
/// </remarks>
public enum SessionSeedEventState
{
    /// <summary>事件与调用方共享，但凡是共享的值都已深冻结。</summary>
    SharedFrozen,

    /// <summary>事件由本次调用独占。</summary>
    Detached,
}

/// <summary>一个已进入存储的会话，对 <see cref="Session"/> 暴露的发布接缝。</summary>
/// <remarks>
/// <para>
/// <b>为什么是接缝而不是直接引用存储。</b> 上游把这两者的耦合放在一个模块私有的
/// <c>WeakMap&lt;Session, SessionEntry&gt;</c> 里：<c>Session</c> 认识 <c>SessionEntry</c>，
/// 而 <c>SessionEntry</c> 是 <c>SessionStore</c> 的内部类型——同一文件里互相看见，公开出去
/// 谁也不认识谁。本仓两个类型分属两批（本批只有 <c>Session</c>），所以把
/// "会话需要存储做的四件事"提成一个接口：单写者标记、监听器快照、监听器调用、延迟卸载。
/// </para>
/// <para>
/// <b>它同时是"分离的会话"与"活会话"的分界线。</b> 没有挂接缝的 <see cref="Session"/>
/// （<see cref="Session.Create"/> 与构造期的自动追加）完全离线：不发布、不校验重入、
/// 不会因为监听器抛错而失败。
/// </para>
/// <para>
/// <b>快照与调用必须分成两步。</b> 上游的顺序是：先解析监听器快照，再把事件推进日志，
/// 最后逐个调用。合并成一次 <c>emit</c> 会得到"监听器看到的事件还没进日志"或
/// "解析失败把已落盘的事件吞掉"两种坏结果，两者都被上游 spec 钉住过。
/// </para>
/// </remarks>
internal interface ISessionPublication
{
    /// <summary>当前是否正处于"接纳并发布"的边界内。</summary>
    /// <remarks>
    /// 读写都由 <see cref="Session"/> 负责：置真之后任何重入的 append 都被拒，
    /// 而 <see cref="Detach"/> 请求要等它回落才执行。
    /// </remarks>
    bool Appending { get; set; }

    /// <summary>当前是否正处于 <c>session/created</c> 的分发里。</summary>
    bool Announcing { get; }

    /// <summary>是否已有一次被推迟的卸载请求。</summary>
    bool DetachRequested { get; }

    /// <summary>立即卸载：摘发布钩子、移出存储，并按需发布成对的销毁边。</summary>
    void Detach();

    /// <summary>在事件进入日志**之前**解析监听器快照。</summary>
    /// <param name="evt">即将进入日志的事件。</param>
    /// <returns>监听器快照；无人监听时为空。</returns>
    /// <remarks>
    /// <b>返回的是"还没调用的调用"而不是 <see cref="Action"/>。</b> 观察者可以返回一个任务，
    /// 而它的失败**必须被观察**（否则会变成一个没人接的异常）；<see cref="Action"/> 会把返回值
    /// 丢掉，于是这条纪律就落不了地。上游用 <c>Promise.resolve(returned).catch(...)</c> 观察它。
    /// </remarks>
    IReadOnlyList<Func<object?>> ResolveEventCallbacks(SessionEvent evt);

    /// <summary>在事件进入日志**之后**逐个调用，并逐个吞掉失败。</summary>
    /// <param name="evt">已进入日志的事件，原样。</param>
    /// <param name="callbacks">先前解析出的快照。</param>
    void InvokeEventObservers(SessionEvent evt, IReadOnlyList<Func<object?>> callbacks);
}
