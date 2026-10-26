namespace Dsh.Boot.Cmdline;

/// <summary>进程 stdin 上"EOF 到了"这一件事。</summary>
/// <remarks>
/// <para>
/// <b>只有订阅 EOF 的能力，没有读的能力。</b> 上游的接缝是 <c>AppStdin</c>，形如
/// <c>once('end', …)</c> / <c>off('end', …)</c>，读的能力是"没被用到"而不是"没有"——
/// 于是 spec 里要专门写一条用例断言 <c>readableFlowing</c> 不为真，
/// 证明绑定寿命没有顺手把流打开。
/// </para>
/// <para>
/// 本仓把它做成<b>类型上就读不了</b>：协议层（尚未移植的 stdio 传输）拥有输入，
/// 在这个接缝上开一个 <c>Read</c> 只会让人以为该由它来读。代价是"没读"这条
/// 从判据变成不可表达——这不是放松，是更强：没有一条路径能读。
/// </para>
/// </remarks>
public interface IAppStdin
{
    /// <summary>EOF 是否在应用绑上监听器之前就到了。</summary>
    /// <remarks>
    /// <b>这个标志是竞态的正解。</b> 没有它，一个"stdio 已经关掉"的调用会永远等下去
    /// （EOF 事件不会再来第二次）。上游的处理不是"再读一次"，而是绑完之后补一次
    /// 延迟检查——延迟是必须的：它让"刚绑上就被拆掉"那种情形有插队的机会。
    /// </remarks>
    bool ReadableEnded { get; }

    /// <summary>订阅一次 EOF。</summary>
    /// <param name="listener">EOF 监听器。</param>
    void OnceEnd(Action listener);

    /// <summary>摘掉一个之前装上的 EOF 监听器。</summary>
    /// <param name="listener">要摘的监听器。</param>
    void OffEnd(Action listener);
}
