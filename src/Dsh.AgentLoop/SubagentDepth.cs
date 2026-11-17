namespace Dsh.AgentLoop;

using Dsh.Session;

/// <summary>
/// 委派深度账：父代理传给子代理的递归预算（上游
/// <c>packages/subagent/subagent/src/depth.ts</c> 51 行 2 个纯函数 ＋
/// <c>child-agent.ts</c> 的 <c>resolveChildDepth</c>／<c>SubagentDepthError</c>；
/// 判据 <c>child-agent.spec.ts</c> 的 <c>describe('delegation depth limits')</c> 2 条 <c>it</c>，
/// 其中 5 档是 <c>it.each</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 本片边界：</b> 上游 <c>dsh-subagent</c> 整包 19 个源文件、约 300 条 <c>it</c>
/// （<c>manager.ts</c> 1493 行、<c>index.ts</c> 655、<c>types.ts</c> 356 等）；
/// 本片只落其中最底、最独立的一格：<strong>深度账</strong>。它的输入只有
/// <see cref="IAgent.Options"/> 上的 <see cref="AgentOptions.SubagentDepth"/> 与
/// <see cref="SessionHeader.DelegationDepth"/> 两个字段 ⇒ **零新增依赖**
/// （两个字段都已在场），且上游有**直接判据**（两条 <c>it</c> 直呼
/// <c>resolveChildDepth</c>，抛错消息逐字可钉）。服务本体
/// （provider 注册、生命周期、投影、跨进程）**不提供方法、不假装成功**。
/// </para>
/// <para>
/// <b>⚠️ 判重（关键）：</b> 全仓 <c>src/</c>／<c>test/</c> 里
/// <c>DelegationDepthOf</c>／<c>ResolveChildDepth</c>／<c>AssertSubagentMaxDepth</c>
/// 零引用；<c>SessionHeaderRules</c> 里那条「<c>delegationDepth</c> 非负安全整数」
/// 是**会话边界**的头部校验（创建与持久化加载都过它），本条读的是
/// 「父深度 → 子深度」的**委派计算**（含运行时可加深与 <c>maxDepth</c> 上限），
/// 两者观察点不同：前者拒非法头，后者算下一次委派。
/// </para>
/// <para>
/// <b>⚠️ 形状差按 §198 改钉等价后果、不新增号：</b>
/// </para>
/// <list type="number">
/// <item>
/// 上游用 <c>declare module</c> 往 <c>AgentOptions</c> 补 <c>subagentDepth?</c>；
/// 本仓并进同一个 record（`C250`）。
/// </item>
/// <item>
/// 上游抛 <c>TypeError</c>（运行时字段非法）与 <c>RangeError</c>（子深度越界），
/// 本仓按 `C297` 的处置收成 <see cref="SubagentDepthException"/> 一族（带
/// <see cref="SubagentDepthFailureKind"/> 两态），因为 C# 没有那两个内置类，
/// 而「调用方该纠什么」这条语义必须留在类型上。**消息文本逐字抄上游。**
/// </item>
/// <item>
/// <c>Number.isSafeInteger</c> ⇒ <c>&gt;= 0 &amp;&amp; &lt;= 2^53 − 1</c>；
/// <c>Object.is(runtime, -0)</c> ⇒ C# 的 <c>int</c> 没有负零，但 <c>-0.0</c> 转
/// <c>int</c> 就是 <c>0</c> ⇒ 这一档**在本仓不可表达**，如实记账而非假装判过。
/// </item>
/// <item>
/// 上游深度是 JS <c>number</c>（安全整数域）；本仓用 <see cref="int"/>（`long` 到
/// <c>int</c> 的收窄在 <see cref="SessionHeader.DelegationDepth"/> 那一侧已由
/// 会话边界保证），但**子深度 +1 的溢出**仍要用 <c>long</c> 中间量判，
/// 否则 <c>int.MaxValue</c> 的父深度会静默回绕成负数。
/// </item>
/// </list>
/// </remarks>
public static class SubagentDepth
{
    /// <summary>JS 安全整数的上界（<c>Number.MAX_SAFE_INTEGER</c>）。</summary>
    public const long MaxSafeInteger = 9_007_199_254_740_991L;

    /// <summary>
    /// 委派深度失败的两种成因（上游 <c>TypeError</c> 与 <c>RangeError</c> 的等价物）。
    /// </summary>
    public enum SubagentDepthFailureKind
    {
        /// <summary>运行时深度字段不是非负安全整数（上游 <c>TypeError</c>）。</summary>
        InvalidRuntimeDepth,

        /// <summary>子深度超出安全整数范围（上游 <c>RangeError</c>）。</summary>
        ExceedsSafeRange,

        /// <summary>子深度超过调用方给的绝对上限（上游 <c>SubagentDepthError</c>）。</summary>
        ExceedsMaxDepth,
    }

    /// <summary>委派深度失败（上游 <c>TypeError</c>／<c>RangeError</c>／<c>SubagentDepthError</c>）。</summary>
    public sealed class SubagentDepthException : Exception
    {
        /// <summary>构造一次深度失败。</summary>
        /// <param name="message">人读原因（逐字抄上游）。</param>
        /// <param name="kind">成因分类。</param>
        /// <param name="attemptedDepth">尝试的子深度；仅 <see cref="SubagentDepthFailureKind.ExceedsMaxDepth"/> 有值。</param>
        /// <param name="maxDepth">调用方给的绝对上限；仅 <see cref="SubagentDepthFailureKind.ExceedsMaxDepth"/> 有值。</param>
        public SubagentDepthException(
            string message,
            SubagentDepthFailureKind kind,
            int? attemptedDepth = null,
            int? maxDepth = null)
            : base(message)
        {
            Kind = kind;
            AttemptedDepth = attemptedDepth;
            MaxDepth = maxDepth;
        }

        /// <summary>成因分类。</summary>
        public SubagentDepthFailureKind Kind { get; }

        /// <summary>尝试的子深度；其他成因时为 <see langword="null"/>。</summary>
        public int? AttemptedDepth { get; }

        /// <summary>调用方给的绝对上限；其他成因时为 <see langword="null"/>。</summary>
        public int? MaxDepth { get; }
    }

    /// <summary>
    /// 读一个代理的委派深度，把缺席当作顶层深度 0（上游 <c>delegationDepthOf</c>）。
    /// </summary>
    /// <param name="agent">头部与选项都携带深度的代理。</param>
    /// <returns>非负的安全整数深度。</returns>
    /// <exception cref="SubagentDepthException">
    /// 运行时 <see cref="AgentOptions.SubagentDepth"/> 不是非负安全整数。
    /// </exception>
    /// <remarks>
    /// <para>
    /// <b>持久化头部是权威，而且是单调的。</b> 上游原文：<c>runtime AgentOptions.subagentDepth
    /// may DEEPEN the count but can never lower it — a resumed child arrives with fresh
    /// options, and counting it from zero would let it delegate as if it were top-level</c>。
    /// 所以取的是两者的 <b>max</b>，不是「运行时优先」也不是「头部优先」。
    /// </para>
    /// <para>
    /// <b>运行时字段非法就抛。</b> 头部那一侧在会话边界已校验过
    /// （<c>SessionHeaderRules</c>），运行时这一侧没有别的守卫，所以这条检查是唯一的。
    /// </para>
    /// </remarks>
    public static int DelegationDepthOf(IAgent agent)
    {
        ArgumentNullException.ThrowIfNull(agent);

        var runtime = agent.Options.SubagentDepth;
        // ⚠️ 只判负：`int` 的上界（2^31−1）远小于 JS 安全整数上界（2^53−1），
        // 所以「超过安全整数」这一半**在本仓的类型上恒为假**——写出来编译器会
        // 直接报 CS0652（与整数常量比较无意义）。这不是漏判，是承载类型更窄
        // 带来的等价后果：`int` 域内的每个值都是安全整数。
        if (runtime is { } value && value < 0)
        {
            throw new SubagentDepthException(
                "agent subagentDepth must be a non-negative safe integer",
                SubagentDepthFailureKind.InvalidRuntimeDepth);
        }

        var header = agent.Session is { } session
            ? session.Header.DelegationDepth ?? 0
            : 0;
        return (int)Math.Max(header, runtime ?? 0);
    }

    /// <summary>
    /// 从父代理算出子代理的深度，并强制一个可选上限（上游 <c>resolveChildDepth</c>）。
    /// </summary>
    /// <param name="parent">委派的父代理。</param>
    /// <param name="maxDepth">可选的绝对上限；<see langword="null"/> 表示不限。</param>
    /// <returns>子代理的非负安全整数深度。</returns>
    /// <exception cref="SubagentDepthException">
    /// 子深度越出安全整数范围（<see cref="SubagentDepthFailureKind.ExceedsSafeRange"/>），
    /// 或超过 <paramref name="maxDepth"/>（<see cref="SubagentDepthFailureKind.ExceedsMaxDepth"/>）。
    /// </exception>
    /// <remarks>
    /// <b>两道门的顺序是契约。</b> 先判安全整数、再判上限：一个溢出的深度不该被报成
    /// 「超过 maxDepth 0」，因为那是两个不同的调用方纠错方向。
    /// </remarks>
    public static int ResolveChildDepth(IAgent parent, int? maxDepth)
    {
        ArgumentNullException.ThrowIfNull(parent);

        var parentDepth = DelegationDepthOf(parent);

        // ⚠️ 中间量必须是 long：int.MaxValue + 1 在 int 上会回绕成负数，
        // 于是「溢出」会伪装成「合法的小深度」。
        // ⚠️ 上界判的是 `int.MaxValue` 而不是 `MaxSafeInteger`：本仓深度是 `int`，
        // 它的上界（2^31−1）比 JS 安全整数上界（2^53−1）更窄 ⇒ 溢出先在这里发生。
        // 上游那条 `!Number.isSafeInteger(childDepth)` 在本仓的等价后果就是这一条。
        var childDepth = (long)parentDepth + 1;
        if (childDepth > int.MaxValue)
        {
            throw new SubagentDepthException(
                "subagent child depth exceeds the safe-integer range",
                SubagentDepthFailureKind.ExceedsSafeRange);
        }

        if (maxDepth is { } cap && childDepth > cap)
        {
            throw new SubagentDepthException(
                $"subagent depth {childDepth} exceeds maxDepth {cap}",
                SubagentDepthFailureKind.ExceedsMaxDepth,
                attemptedDepth: (int)childDepth,
                maxDepth: cap);
        }

        return (int)childDepth;
    }

    /// <summary>
    /// 拒一个无法表示精确委派深度的递归上限（上游 <c>assertSubagentMaxDepth</c>）。
    /// </summary>
    /// <param name="maxDepth">待校验的可选运行时值。</param>
    /// <exception cref="SubagentDepthException">给出且不是非负安全整数。</exception>
    /// <remarks>
    /// <b>缺席是合法的</b>（「不设上限」）。这条函数的存在意义是把「配置里写了个
    /// 小数或负数」挡在 provider 启动之前——上游判据同时断言
    /// <c>provider.startCount === 0</c>，即校验必须早于任何副作用。
    /// </remarks>
    public static void AssertSubagentMaxDepth(int? maxDepth)
    {
        // ⚠️ 同上：`int` 域内不可能超出安全整数上界，只判负。
        if (maxDepth is { } value && value < 0)
        {
            throw new SubagentDepthException(
                "subagent maxDepth must be a non-negative safe integer",
                SubagentDepthFailureKind.InvalidRuntimeDepth);
        }
    }
}
