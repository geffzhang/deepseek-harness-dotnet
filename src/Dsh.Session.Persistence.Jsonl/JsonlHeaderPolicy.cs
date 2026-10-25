namespace Dsh.Session.Persistence.Jsonl;

using Dsh.Session.Format;

/// <summary>物理头的"退役政策字段"拒绝规则（上游 <c>assertNoRetiredHeaderFields</c>）。</summary>
/// <remarks>
/// <para>
/// <b>为什么它必须在结构校验之前跑。</b> <c>sandboxMode</c> 与 <c>approvalPolicy</c> 是
/// 预发布期塞进头里的两个策略字段，后来搬进了事件（<c>sandbox/mode</c>、<c>approval/policy</c>）。
/// 一份还带着它们的日志，**结构上完全合法**——判定它为坏日志的只有这一条：
/// "这两个键出现在头里"本身。所以它排在 <c>isHeaderLine</c> 之前，
/// 否则会先报成 <c>first line is not a session header</c>，把"这是旧版本写的"
/// 说成"这份日志坏了"。
/// </para>
/// <para>
/// <b>非对象直接放行，不是漏判。</b> 上游的类型是 <c>unknown</c>：调用方此时还没判
/// "是不是对象"，那一步在后面的 <c>isHeaderLine</c> 里，两条消息不同。
/// 这里也放行，让"不是对象"由那道校验报。
/// </para>
/// </remarks>
public static class JsonlHeaderPolicy
{
    /// <summary>拒绝带退役政策字段的头。</summary>
    /// <param name="value">解析出来的头候选（可以是任何 JSON 值）。</param>
    /// <exception cref="SessionFormatException">头里出现 <c>sandboxMode</c> 或 <c>approvalPolicy</c>。</exception>
    /// <remarks>
    /// 上游抛的是裸 <see cref="Exception"/>；本仓抛 <see cref="SessionFormatException"/>。
    /// 这是**有意的差异**：裸异常在 C# 里无法与"程序出错"区分，而这条结论是
    /// "这份日志来自旧版本"，必须能被调用方单独认出来。文案逐字相同。
    /// </remarks>
    public static void AssertNoRetiredHeaderFields(SessionJsonValue? value)
    {
        if (value is not SessionJsonObject header)
        {
            return;
        }

        if (header.ContainsKey("sandboxMode") || header.ContainsKey("approvalPolicy"))
        {
            throw new SessionFormatException("session header uses retired policy baseline fields");
        }
    }
}
