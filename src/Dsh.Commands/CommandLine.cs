namespace Dsh.Commands;

using System.Text.RegularExpressions;

/// <summary>
/// 一条语法合法但尚未解析到注册项的斜杠命令（上游 <c>ParsedCommand</c>）。
/// </summary>
/// <param name="Name">小写命令名，**不含**前导斜杠。</param>
/// <param name="RawInput">命令名之后的**原文**，含分隔空白。</param>
/// <remarks>
/// <para>
/// <b>⚠️ <see cref="RawInput"/> 保留分隔空白，不做规范化。</b> 上游注释：
/// *"Exact text following the command name, including separator whitespace."*
/// <c>/compact now</c> 拿到的是 <c>" now"</c>（**前导一个空格**），不是 <c>"now"</c>。
/// </para>
/// <para>
/// <b>⚠️ 那个空格为什么不能在这里去掉。</b> "有没有参数"与"参数是什么"是两件事：
/// 一个零参命令要判的是"去掉空白之后还有没有内容"（§583 的 <c>RejectArguments</c> 正是这么做的），
/// 而一个带参命令可能**需要**知道原始分隔（例如参数本身以空格开头有意义时）。
/// **在解析层提前 trim 会让下游再也拿不到原文。**
/// </para>
/// </remarks>
public sealed record ParsedCommand(string Name, string RawInput);

/// <summary>
/// 斜杠命令的行解析（上游 <c>parseCommand</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 它只回答"这行是不是命令、命令叫什么、后面是什么"</b>——不认识注册表、
/// 不判命令是否存在、不校验参数。那三件事都是注册表与处理器的事。
/// </para>
/// <para>
/// <b>⚠️ 语法是刻意的窄：</b>小写字母开头、其后只允许小写字母／数字／下划线／连字符。
/// 大写、点、斜杠都不收——**这不是"为了简单"，是为了让"命令名"这个命名空间保持可预测**。
/// 一个允许大写的命名空间会让 <c>/Compact</c> 与 <c>/compact</c> 变成两个命令，
/// 而它们在用户看来是同一个。
/// </para>
/// </remarks>
public static partial class CommandLine
{
    /// <summary>
    /// 解析一行斜杠命令，**不**规范化尾部输入。
    /// </summary>
    /// <param name="line">完整候选命令行。</param>
    /// <returns>解析出的命令；这行不是命令时返回 <see langword="null"/>。</returns>
    /// <exception cref="ArgumentNullException">当 <paramref name="line"/> 为 <see langword="null"/>。</exception>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 结尾那个前瞻 <c>(?=$|[\t\n\r ])</c> 是核心。</b> 它要求命令名之后**必须**是
    /// 行尾或一个空白字符。没有它，<c>/compacted foo</c> 会被解析成命令 <c>compacted</c> ——
    /// 那是对的；但 <c>/compact now</c> 里的名字若贪婪匹配到 <c>compactnow</c> 就错了。
    /// **前瞻保证名字在第一个非名字字符处停下。**
    /// </para>
    /// <para>
    /// <b>⚠️ 正则用 <c>^\/(...)</c> 而不是"先找斜杠"。</b> 斜杠必须在**行首**——
    /// 一句 <c>please run /compact</c> 不是命令，而是一次普通对话。
    /// </para>
    /// <para>
    /// <b>⚠️ 四个空白字符都要认</b>（<c>\t</c>／<c>\n</c>／<c>\r</c>／空格）。只认空格会让
    /// <c>/compact\tx</c> 被判成"不是命令"——而 tab 分隔在某些输入法里很常见。
    /// </para>
    /// </remarks>
    public static ParsedCommand? Parse(string line)
    {
        ArgumentNullException.ThrowIfNull(line);

        // ⚠️ 与上游逐字相同：`/^\/([a-z][a-z0-9_-]*)(?=$|[\t\n\r ])/u`
        var match = CommandPattern().Match(line);
        if (!match.Success) return null;

        var name = match.Groups[1].Value;

        // ⚠️ 名字之后是原文的余下部分（含分隔空白）。
        return new ParsedCommand(name, line[match.Length..]);
    }

    /// <summary>命令名的语法（小写字母开头，其后小写字母／数字／下划线／连字符）。</summary>
    /// <returns>编译好的正则。</returns>
    /// <remarks>
    /// <b>⚠️ 用源生成的正则（<c>GeneratedRegex</c>）而不是运行时编译。</b> 本仓开着 AOT，
    /// 运行时编译的正则在裁剪后可能不可用；源生成在编译期就固定下来。
    /// </remarks>
    [GeneratedRegex(@"^/([a-z][a-z0-9_-]*)(?=$|[\t\n\r ])", RegexOptions.CultureInvariant)]
    private static partial Regex CommandPattern();
}
