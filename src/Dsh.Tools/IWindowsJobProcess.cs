namespace Dsh.Tools;

/// <summary>
/// Windows Job runner 进程的<strong>事件面</strong>：<c>launchWindowsJob</c> 真正会订阅的五类事件
/// 与它读的四个成员（上游 <c>RunnerProcess</c> 在 <c>windows-job.ts</c> 里被用到的全部）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 这个抽象是从真实调用点反推出来的，不是先有接口再找地方用。</b> §507 逐行数过
/// <c>launchWindowsJob</c>（<c>windows-job.ts</c> 的 <c>125–247</c> 行）里 <c>child</c> 的每一处用法：
/// 五类事件（<c>message</c>｜<c>spawn</c>｜<c>error</c>｜<c>exit</c>｜<c>disconnect</c>）＋ 四个成员
/// （<c>stdio[4]</c>／<c>stdio[5]</c>／<c>stdio[6]</c>／<c>send</c>）。**一个不多、一个不少。**
/// 这就是 §494 那个 <see cref="IWindowsJobRunner"/> 同款的论证：缝窄到「调用点真的碰的那几样」，
/// 而不是把整个 <c>ChildProcess</c> 抄一遍。
/// </para>
/// <para>
/// <b>⚠️ 为什么这次能开、而 §489 时判「为测试开缝」不可接受。</b> §489 的结论是「把整个
/// <c>ChildProcess</c> 事件面抽象进来」——那确实是改设计。§507 换个切法：只抽象<strong>被订阅的
/// 五类事件与四个成员</strong>，且**事件回调的签名就是上游 <c>child.on('message', cb)</c> 的签名**
/// （<c>message</c> 收 <c>object?</c>、<c>exit</c> 收 <c>exitCode</c>＋<c>signal</c>、<c>error</c> 收
/// <c>Exception</c>）。真实调用点上，这五类事件是 <c>Node</c> 的 <c>ChildProcess</c> 天生就有的
/// 属性——所以「在真实调用点自然成立」这条前置，检查方式是<strong>列出上游用法清单</strong>，
/// 而不是自问自答。
/// </para>
/// <para>
/// <b>⚠️ 一次订阅 vs 多次订阅是契约。</b> 上游 <c>message</c> 用 <c>on</c>（可多次：runner 可能先发
/// <c>start</c> 回执再发结果）；其余四类用 <c>once</c>。本接口把它们分成两组方法名
/// （<see cref="OnMessage"/> vs <see cref="OnSpawn"/> 等），**用类型把「只能一次」写死**，
/// 而不是靠调用方自律。
/// </para>
/// </remarks>
public interface IWindowsJobProcess : IWindowsJobRunner
{
    /// <summary>读一条目标流（上游 <c>child.stdio[n]</c>）。</summary>
    /// <param name="descriptor">0-based 槽位号（4／5／6 是目标的三条流）。</param>
    /// <returns>那条流的句柄；该槽位没有流时 <see langword="null"/>。</returns>
    object? GetStdio(int descriptor);

    /// <summary>订阅 <c>message</c>；<strong>可多次</strong>（上游用 <c>on</c>）。</summary>
    /// <param name="handler">收到一条直接结果或控制消息。</param>
    void OnMessage(Action<object?> handler);

    /// <summary>订阅 <c>spawn</c>；只触发一次（上游用 <c>once</c>）。</summary>
    /// <param name="handler">runner 进程真的起来了。</param>
    void OnSpawn(Action handler);

    /// <summary>订阅 <c>error</c>；只触发一次（上游用 <c>once</c>）。</summary>
    /// <param name="handler">启动失败或运行期错误。</param>
    void OnError(Action<Exception> handler);

    /// <summary>订阅 <c>exit</c>；只触发一次（上游用 <c>once</c>）。</summary>
    /// <param name="handler">退出码与信号；两者都可能为 <see langword="null"/>。</param>
    void OnExit(Action<int?, string?> handler);

    /// <summary>订阅 <c>disconnect</c>；只触发一次（上游用 <c>once</c>）。</summary>
    /// <param name="handler">IPC 通道断了。</param>
    void OnDisconnect(Action handler);
}
