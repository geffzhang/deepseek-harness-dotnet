namespace Dsh.Loader;

/// <summary>
/// 一段<b>没有求值</b>的配置表达式（上游 include 标签产出的 <c>{__jsExpr: "..."}</c>）。
/// </summary>
/// <param name="Source">表达式源。</param>
/// <remarks>
/// <para>
/// <b>它在配置树里是数据，不是行为。</b> 这一点必须坚持：只要它还是一个值，
/// "配置里写了什么"就仍然可比较、可写回、可 diff——表达式本身没有副作用。
/// 一旦在加载配置时把它求值掉，写回就会把用户写的表达式替换成当时的计算结果，
/// 而那是不可逆的（用户下次改环境变量，配置里已经是死值了）。
/// </para>
/// <para>
/// <b>本仓不求值它（<c>C047</c> 是缺口）。</b> 上游用 <c>new Function('with (ctx) { return eval(expr) }</c>
/// 执行，C# 里没有等价物也不必等价：那个 <c>with</c> 是"把上下文的作用域铺开成变量"，
/// 而 C# 的配置在编译期就定形了。真实影响是：<b>配置里不能写表达式</b>，
/// 需要按环境变化的值必须由插件自己在运行时读环境。这条比"支持一个阉割版表达式语言"诚实——
/// 阉割版会让用户以为写的是 JS。
/// </para>
/// <para>
/// 保留这个类型（而不是直接不支持）的理由是它<b>出现在数据里</b>：
/// 读到它要能认出"这是表达式"并给出明确报错，而不是把它当成一个多余的普通对象塞给插件。
/// </para>
/// </remarks>
public sealed record JsExpression(string Source);

/// <summary>判定一个配置值里是否有未求值的表达式。</summary>
public static class JsExpressionValues
{
    /// <summary>是不是表达式节点。</summary>
    /// <param name="value">值。</param>
    /// <returns>是则为 <see langword="true"/>。</returns>
    public static bool Is(object? value) => value is JsExpression;

    /// <summary>把字典里那个表达式节点取出来。</summary>
    /// <param name="value">值。</param>
    /// <returns>表达式源；不是表达式时为 <see langword="null"/>。</returns>
    public static string? SourceOf(object? value) => value is JsExpression expression ? expression.Source : null;
}
