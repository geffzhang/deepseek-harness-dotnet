namespace Dsh.Sandbox.Policy;

using Dsh.Session;

/// <summary>一次能力调用解析出来的完整文件效果策略（上游 <c>SandboxExecutionPolicy</c>）。</summary>
/// <param name="Mode">这次执行跑在哪个文件效果模式下。</param>
/// <param name="WorkspaceRoot">
/// <c>workspace-write</c> 可写的绝对根目录。**在不消费它的模式下也照带**——上游的理由是
/// "调用方要先解析一次策略、再决定走哪条执行路径"，让根变成"看模式才有"的可选值，
/// 那条路径就要在模式分岔里再读一次策略。
/// </param>
/// <param name="SessionId">
/// 调用方会话的身份（上游 <c>sessionId?</c>）。无代理的调用**没有这一格**，执行侧退回到
/// 按调用维护自己的状态；C# 用可空值类型表达"没有"这件事，而不是一个空串哨兵。
/// </param>
/// <remarks>
/// <para>
/// <b>为什么住在策略包而不是上游的 <c>packages/sandbox</c>。</b> 与 <see cref="SandboxMode"/>
/// 住在 L4 是同一条理由的另一半：执行侧（供应商、roots、escalation）还没有移植计划，
/// 而这个记录**已经有消费者**——策略服务是它的唯一生产者。等执行侧落地时，它是被引用的
/// 那份词表，而不是反过来让策略层去引一个还没存在的东西（`C293`）。
/// </para>
/// <para>
/// <b>相等性是这张记录的语义。</b> 上游判据用 <c>toEqual({mode, workspaceRoot})</c> 比对
/// 无代理调用的结果，也就是"没有 <c>sessionId</c> 键"与"<c>sessionId</c> 为 null"必须同形。
/// 记录的结构相等性在这里正好给出这个语义，不需要手写比较器。
/// </para>
/// </remarks>
public sealed record SandboxExecutionPolicy(SandboxMode Mode, string WorkspaceRoot, SessionId? SessionId = null);

/// <summary>为一次能力调用选择沙箱策略的输入（上游 <c>SandboxPolicyRequest</c>）。</summary>
/// <param name="Session">发起调用的会话；它的不可变 <c>cwd</c> 就是工作区边界。</param>
/// <param name="Mode">
/// 已获批准的显式模式覆盖，**压过**会话策略。上游注释写的是 "explicit approved mode override,
/// which outranks session policy"——"approved" 是调用方的事，这里只保证优先级。
/// </param>
/// <remarks>
/// <b>两格都可空，而且可空的两格含义不同。</b> 没有会话是"无代理调用"（用部署的
/// <c>workspaceRoot</c>）；没有显式模式是"照会话解析"。把它们压成一个"有没有请求"的布尔，
/// 就没法表达"有会话、但没有批准的模式"这最常见的一格。
/// </remarks>
public sealed record SandboxPolicyRequest(Session? Session = null, SandboxMode? Mode = null);
