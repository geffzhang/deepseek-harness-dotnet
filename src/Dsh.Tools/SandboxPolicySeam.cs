namespace Dsh.Tools;

using Dsh.Sandbox;

/// <summary>
/// 沙箱策略服务的接缝：只开 <c>run_code</c> 真正用到的那一格（上游
/// <c>sandboxPolicy.resolve(request)</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>为什么是接缝而不是直接引 <c>Dsh.Sandbox.Policy</c>。</b> 策略服务所在的工程与本工程
/// 同层（都是 L5，`C293`），同层不得横向（§195）。所以"注册表要读一次策略"这件事只能按名字
/// 读一个接口，方向仍是"服务 → 工具"（与 <see cref="IToolApprovalSeam"/>、<see cref="IWorkingDirectorySeam"/>
/// 同一处置，`C309`）。
/// </para>
/// <para>
/// <b>参数是"代理"而不是"会话"，这一格与上游不同。</b> 上游写
/// <c>policy.resolve(exec.agent === undefined ? {} : { session: exec.agent.session })</c>：
/// 它读得到代理身上的 <c>session</c>。本仓的 <see cref="ToolExecution.Agent"/> 是**不可解释的
/// 作用域键**（`object?`，`C309`），工具层不拆它。于是"键 → 会话"这一步交给实现：
/// 传 <see langword="null"/> 就是上游的 <c>{}</c>（无代理调用），传键就是"这个代理的会话"。
/// 把 <c>Session</c> 直接放进签名，会逼工具层认识代理的内部结构——那正是这层接缝要挡住的东西。
/// </para>
/// <para>
/// <b>返回值是词表里那张记录，不是本层另造一张。</b> <see cref="SandboxExecutionPolicy"/> 住在
/// L4（§212 之后），工具层因此既读得到 <see cref="SandboxExecutionPolicy.Mode"/>，也能
/// <c>with { Mode = … }</c> 之后原样递给下一段——上游那句 <c>{ ...standingPolicy, mode }</c>
/// 的等价物。造一张只有 <c>mode</c> 的本层记录会丢 <c>WorkspaceRoot</c> 与 <c>SessionId</c>，
/// 而执行侧正是靠那两格决定"哪个目录可写""状态算谁的"。
/// </para>
/// </remarks>
public interface ISandboxPolicySeam
{
    /// <summary>为一个能力调用解析出完整策略。</summary>
    /// <param name="agent">发起这次调用的代理；无代理调用传 <see langword="null"/>。</param>
    /// <returns>解析出来的模式与绝对工作区根。</returns>
    SandboxExecutionPolicy Resolve(object? agent);
}
