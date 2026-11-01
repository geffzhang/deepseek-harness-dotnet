namespace Dsh.Sandbox.Policy;

using Dsh.Session;

/// <summary>把解析出来的策略渲染成 <c>sandbox:policy</c> 这条运行时上下文的正文。</summary>
/// <remarks>
/// <para>
/// <b>三段正文是逐字的契约，不是"大意如此"。</b> 它们进的是模型的系统提示词，上游用
/// <c>toBe(expected[mode])</c> 整段比对（含句末的句号与冒号后那个空格）。改一个字就会让
/// 重放出来的提示词与历史不一致。
/// </para>
/// <para>
/// <b>正文刻意不盘点"哪些能力被挂上了"。</b> 上游注释："The context describes that policy
/// without inventorying capabilities"——同一个策略下，挂没挂 bash 是执行侧的事；
/// 在这里写"你不能用 bash"会让模型把一个没装的能力当成被禁的能力。只读那一段因此带一句
/// "Do not refuse a required modification from this policy alone"，把"试试看、按拒绝提示走"教给模型。
/// </para>
/// </remarks>
internal static class SandboxPolicyPrompt
{
    /// <summary>工作区根在正文里的引号形式（上游 <c>JSON.stringify(policy.workspaceRoot)</c>）。</summary>
    /// <remarks>
    /// <para>
    /// <b>手写而不用 <c>JsonSerializer</c>，有两个理由。</b> 一是 AOT：<c>Serialize&lt;T&gt;(value, options)</c>
    /// 带 <c>RequiresUnreferencedCode</c>/<c>RequiresDynamicCode</c>，本仓警告即错误（这条一开始就是
    /// 编译失败抓出来的）。二是语义：`JSON.stringify` 的字符串转义与 .NET 两个编码器都不同——
    /// 默认编码器把非 ASCII 转成 <c>\uXXXX</c>，而 `JSON.stringify` 原样保留；宽松编码器不转非 ASCII，
    /// 但它对孤立代理项的处理是替换成 U+FFFD，而 `JSON.stringify`（ES2019 的 well-formed 规则）
    /// 把它写成 <c>\udXXX</c>。手写这 20 行两份差异都不存在，代价只是把规则抄一遍。
    /// </para>
    /// <para>
    /// <b>规则只有四条：</b> <c>"</c> 与 <c>\</c> 加反斜杠；<c>\b \f \n \r \t</c> 用短转义；
    /// 其余码位小于 0x20 的写 <c>\u00XX</c>（小写十六进制）；孤立的代理项写 <c>\udXXX</c>。
    /// 合法的代理对原样输出——它是一对**码元**，不是两个要转义的字符。
    /// </para>
    /// </remarks>
    private static string Quote(string value)
    {
        var builder = new System.Text.StringBuilder(value.Length + 2);
        builder.Append('"');

        for (var i = 0; i < value.Length; i++)
        {
            var unit = value[i];
            switch (unit)
            {
                case '"':
                    builder.Append("\\\"");
                    continue;
                case '\\':
                    builder.Append("\\\\");
                    continue;
                case '\b':
                    builder.Append("\\b");
                    continue;
                case '\f':
                    builder.Append("\\f");
                    continue;
                case '\n':
                    builder.Append("\\n");
                    continue;
                case '\r':
                    builder.Append("\\r");
                    continue;
                case '\t':
                    builder.Append("\\t");
                    continue;
                default:
                    break;
            }

            if (unit < ' ')
            {
                AppendCodeUnitEscape(builder, unit);
                continue;
            }

            if (char.IsHighSurrogate(unit))
            {
                if (i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
                {
                    builder.Append(unit).Append(value[++i]);
                }
                else
                {
                    AppendCodeUnitEscape(builder, unit);
                }

                continue;
            }

            if (char.IsLowSurrogate(unit))
            {
                AppendCodeUnitEscape(builder, unit);
                continue;
            }

            builder.Append(unit);
        }

        builder.Append('"');
        return builder.ToString();
    }

    private static void AppendCodeUnitEscape(System.Text.StringBuilder builder, char unit) =>
        builder.Append("\\u").Append(((int)unit).ToString("x4", System.Globalization.CultureInfo.InvariantCulture));

    /// <summary>渲染一个策略。</summary>
    /// <param name="policy">已解析的策略。</param>
    /// <returns>提示词正文。</returns>
    /// <exception cref="InvalidOperationException">模式不在三值词表里（等于静态穷尽性检查）。</exception>
    public static string Render(SandboxExecutionPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);

        return policy.Mode switch
        {
            SandboxMode.ReadOnly =>
                "Current DSH file policy: read-only. Any available operation enforced by the DSH file sandbox "
                + "cannot modify files in the standing mode. Do not refuse a required modification from this "
                + "policy alone: try an available tool normally and follow any denial and escalation guidance "
                + "it returns.",

            SandboxMode.WorkspaceWrite =>
                "Current DSH file policy: workspace-write. Any available operation enforced by the DSH file "
                + $"sandbox may modify files under the session workspace: {Quote(policy.WorkspaceRoot)}. "
                + "Some platform temporary areas may also be writable.",

            SandboxMode.DangerFullAccess =>
                "Current DSH file policy: danger-full-access. The DSH file sandbox does not restrict file "
                + "modifications by available operations.",

            // 上游这一支是 `const mode: never = policy.mode` 的静态穷尽性守卫，被 v8 忽略。
            // 本仓的枚举可以被强转进来，所以它是一条真守卫：印数字，因为越界值**没有**拼法。
            _ => throw new InvalidOperationException($"unreachable sandbox mode: {(int)policy.Mode}"),
        };
    }

}
