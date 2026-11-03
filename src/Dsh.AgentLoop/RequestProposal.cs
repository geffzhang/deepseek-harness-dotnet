namespace Dsh.AgentLoop;

using Dsh.Ai;
using Dsh.Session;

/// <summary>
/// 从会话日志里已记的那个头，算出"这次请求该提议什么配置"（上游 <c>requestProposal</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>它做的事只有一件：把"适配器物化出来的字段"摘掉。</b>
/// 一个精确适配器可能自己物化了推理强度或输出上限（那是**它**的能力，不是调用方的意图）；
/// 而下一轮的建议必须只包含调用方的意图——否则那个值会一代一代地漂下去，
/// 于是"切回普通模型"这件事永远做不干净。
/// </para>
/// <para>
/// <b>所以摘的是"这一项由适配器物化过"这个标记，不是"这一项有值"。</b>
/// 一个调用方**自己**设了推理强度、而适配器没有物化过它 ⇒ 那个值要保留；
/// 一个适配器物化了推理强度 ⇒ 那个值要摘掉，于是新一轮重新按调用方的选项来。
/// 上游那句话是 <c>adapterDefaults.reasoningEffort === true</c> 才摘。
/// </para>
/// <para>
/// <b>本仓与上游的一个形状差异。</b> 上游那个 <c>delete proposal.reasoningEffort</c> 是
/// "把键删掉"，而本仓 <see cref="LlmCallConfig"/> 的字段是<see langword="null"/>就缺席——
/// 于是"删掉"就是"置 <see langword="null"/>"。差别在于：置空之后这个配置**仍然带着
/// 那个键的位置</strong>（C# 的可空属性恒在），所以比较配置时要用
/// <see cref="LlmCallConfig.Equals(LlmCallConfig?)"/>，不能靠"属性是不是 null"判。
/// </para>
/// </remarks>
public static class RequestProposal
{
    /// <summary>算出这次请求该提议的配置（上游 <c>prepareRequest</c> 那个种子的两支）。</summary>
    /// <param name="header">会话日志里已记的那个头；没有时为 <see langword="null"/>。</param>
    /// <param name="headerLogged">这个循环实例**自己**是否已经记过一个头。</param>
    /// <param name="route">这个代理声明的路由（provider 与模型）。</param>
    /// <param name="reasoningEffort">调用方选项里的推理强度（可缺席）。</param>
    /// <param name="maxTokens">调用方选项里的输出上限（可缺席）。</param>
    /// <returns>这次请求该提议的配置。</returns>
    /// <remarks>
    /// <para>
    /// <b>两支不是"合并"，是"二选一"。</b> 上游那个三元表达式的两支给的是**不同的东西**：
    /// 这个实例已经记过头 ⇒ 种子是**已记的那个头**（摘掉适配器物化的字段）；
    /// 这个实例还没记过 ⇒ 种子是**路由 ＋ 选项**。
    /// </para>
    /// <para>
    /// <b>为什么"已记过头"那一支不看调用方的选项。</b> 因为已记的头里已经有上一轮算出来的
    /// 全部字段（推理强度、温度、停止序列），它比"路由 ＋ 选项"更完整——
    /// 而这一支要的是"续跑时别把上一轮的温度之类忘掉"。第三支（继承推理强度）只在
    /// **还没记过头**时起作用：一个恢复出来的循环第一次发请求，日志里已有头，
    /// 而那个头里的推理强度属于**精确同一代模型**、且不是适配器物化的 ⇒ 继承它。
    /// </para>
    /// <para>
    /// <b>为什么"精确同一代模型"才敢继承。</b> provider 与 model 都要逐字相等，
    /// 而且那个推理强度**不是**适配器物化的。否则切了模型还在用旧模型的强度，
    /// 就是"换模型不换参数"那种静默的贵。
    /// </para>
    /// </remarks>
    public static LlmCallConfig Resolve(
        EpochHeader? header,
        bool headerLogged,
        LlmCallConfig route,
        ReasoningEffortId? reasoningEffort,
        int? maxTokens)
    {
        ArgumentNullException.ThrowIfNull(route);

        if (headerLogged)
        {
            // 上游：`requestProposal(persistedHeader!)`。已记的头一定存在——
            // 记过头这个事实本身保证了它（`requestHeaderLogged` 只在真的落过一条头之后才置真）。
            return From(header!);
        }

        var persisted = header?.Config;
        var persistedEffort = persisted is not null
            && persisted.Provider == route.Provider
            && persisted.Model == route.Model
            && header?.AdapterDefaults?.ReasoningEffort != true
            ? persisted.ReasoningEffort
            : null;

        return new LlmCallConfig
        {
            Provider = route.Provider,
            Model = route.Model,
            ReasoningEffort = reasoningEffort ?? persistedEffort,
            MaxTokens = maxTokens,
        };
    }

    /// <summary>把一份已记的头还原成"只有调用方意图"的提议。</summary>
    /// <param name="header">已记的头。</param>
    /// <returns>摘掉适配器物化字段之后的配置。</returns>
    /// <remarks>
    /// <b>温度与停止序列原样保留。</b> 上游 <c>requestProposal</c> 只摘
    /// <c>reasoningEffort</c> 与 <c>maxTokens</c> 两项——那两项是适配器**物化**出来的
    /// （"这一项的值是它替我定的"），而温度与停止序列是调用方给的，原样留着。
    /// </remarks>
    public static LlmCallConfig From(EpochHeader header)
    {
        ArgumentNullException.ThrowIfNull(header);

        var config = header.Config;
        var defaults = header.AdapterDefaults;

        return new LlmCallConfig
        {
            Provider = config.Provider,
            Model = config.Model,
            ReasoningEffort = defaults?.ReasoningEffort == true ? null : config.ReasoningEffort,
            MaxTokens = defaults?.MaxTokens == true ? null : config.MaxTokens,
            Temperature = config.Temperature,
            Stop = config.Stop,
        };
    }
}
