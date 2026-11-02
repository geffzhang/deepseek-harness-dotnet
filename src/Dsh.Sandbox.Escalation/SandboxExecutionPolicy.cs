namespace Dsh.Sandbox;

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
/// <b>为什么住在沙箱词表包（L4）而不是策略包。</b> 上游这两个记录与 <c>escalation.ts</c>
/// **同一个包**；本仓把它拆成两片之后，"解析策略"（L5 的 <c>Dsh.Sandbox.Policy</c>）与
/// "沙箱词表"（L4 的 <c>Dsh.Sandbox.Escalation</c>）分居两层，而这两个记录是**被引用的那份
/// 词表**、不是策略服务的私有产物。§212 落地升级面之后消费者多了一个 <c>Dsh.Tools</c>（L5 的
/// 工具层要读 <c>mode</c> 并"换一个 mode 再传下去"）：词表留在 L5 的话，工具层只能看见同层的
/// 兄弟，横向边被 §195 禁掉 ⇒ 只能发明第二份只有 <c>mode</c> 的投影。搬下来一条边都不用加。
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
