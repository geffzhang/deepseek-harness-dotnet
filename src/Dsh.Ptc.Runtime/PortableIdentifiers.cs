namespace Dsh.Ptc.Runtime;

using System.Collections.Frozen;
using System.Text.RegularExpressions;

/// <summary>
/// 可移植标识符的排除集合——<b>所有后端共用的一份</b>（上游 <c>RESERVED_BINDING_GLOBALS</c> /
/// <c>RESERVED_ERROR_MEMBERS</c> / <c>DUNDER_MEMBER</c> / <c>PORTABLE_RESERVED_WORDS</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>为什么这些集合住在服务定义包，而不是每个后端自己写一份。</b> 上游注释把契约写得极清楚：
/// "a namespace list valid on one backend is valid on all, so a caller cannot pick a name that
/// works on Node and collides on Python (or vice versa)." 若每个后端只拒**自己**的槽位，那么
/// 一份在 TypeScript 后端跑得通的绑定表，换到 Python 后端会撞上 <c>__builtins__</c>——而那时
/// 程序已经写了、判据已经绿了，症状是"换个运行时同一段程序就炸"。
/// </para>
/// <para>
/// <b>四个集合管的是四件不同的事，不要合并。</b>
/// <list type="bullet">
/// <item><description><see cref="ReservedBindingGlobals"/>——合法标识符，但**某个后端占了这个槽**；</description></item>
/// <item><description><see cref="ReservedErrorMembers"/>——错误对象上被协议占掉的自有属性名；</description></item>
/// <item><description><see cref="DunderMember"/>——<c>__x__</c> 这种**形式**（成批拒绝，不逐个列举）；</description></item>
/// <item><description><see cref="ReservedWords"/>——任一目标语言的保留字。</description></item>
/// </list>
/// 上游专门写了一句它们的差别："Error members differ: <c>DUNDER_MEMBER</c> refuses every dunder
/// form wholesale; binding globals refuse only the names listed here." 把四条并成一条的症状是
/// 某个名字在两个位置上的结论不一致，而没人说得清哪个才对。
/// </para>
/// </remarks>
public static partial class PortableIdentifiers
{
    /// <summary>
    /// 每个后端都拒绝的绑定全局名：<c>console</c>（Node 的日志捕获）、<c>__dsh_main__</c> /
    /// <c>__builtins__</c> / <c>__name__</c>（Python 后端的引导包装与种子模块全局）、<c>__debug__</c>。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b><c>__name__</c> 这几个**是**合法标识符，所以标识符规则本身挡不住它们。</b> 上游把这句
    /// 写进了注释：它们满足 <c>[A-Za-z_][A-Za-z0-9_]*</c>，靠 <see cref="ReservedWords"/>
    /// 也挡不住，只能在这里点名列。
    /// </para>
    /// <para>
    /// <b><c>__debug__</c> 的理由与"撞名"不同，而且更硬。</b> CPython 把裸的 <c>__debug__</c>
    /// 引用编译成常量 <c>True</c>，并且**在编译期**拒绝任何对它的赋值 ⇒ 注入一个叫这个名字的
    /// 全局，验证能过、程序里永远读不到。这正是"共用一份集合"要防的那类分叉：TypeScript 后端
    /// 能跑，Python 后端静默不可用。
    /// </para>
    /// </remarks>
    public static readonly IReadOnlySet<string> ReservedBindingGlobals = new[]
    {
        "console",
        "__dsh_main__",
        "__builtins__",
        "__name__",
        "__debug__",
    }.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>
    /// 每个后端都拒绝的错误成员名：JS <c>Error</c> 的 <c>name</c> / <c>message</c> / <c>stack</c>，
    /// Python 异常协议的 <c>args</c> / <c>with_traceback</c> / <c>add_note</c>。
    /// </summary>
    /// <remarks>
    /// <b>按名字列举，而不是按形式拒绝。</b> 上游注释解释了为什么 <c>__x__</c> 那种形式要**成批**
    /// 拒（有几个是 CPython 的受限描述符，<c>setattr</c> 会在构造拒绝词的时候自己抛，而具体是
    /// 哪几个是解释器版本细节），而这六个是**稳定的**协议成员名，点名列举才不会误伤
    /// <c>__enter__</c> 之类用户自己起的名字。六个之外任何非空自有属性名，在所有后端上都接受。
    /// </remarks>
    public static readonly IReadOnlySet<string> ReservedErrorMembers = new[]
    {
        "name",
        "message",
        "stack",
        "args",
        "with_traceback",
        "add_note",
    }.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>
    /// 任一目标语言（ECMAScript ∪ Python 3.x）的保留字——<b>并集，不是每语言各一份</b>。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>并集的代价是"更严"，而更严是刻意的。</b> <c>lambda</c> 在 TypeScript 后端上是合法名字，
    /// 在这里照样拒——因为按语言分别判断会让同一份绑定表在两个后端上得到两个结论，而"可移植"
    /// 这个承诺正是要禁掉那种事。上游把这句话也写进了注释："Extending the seam with a new
    /// language means widening this union (a breaking review of existing binding names, by design)."
    /// </para>
    /// <para>
    /// <b>它**不**包含宿主语言的保留字。</b> 本仓的宿主是 C#，但绑定的名字是给**程序**（TS 或
    /// Python）看的，不是给本仓源码看的：把 <c>namespace</c> / <c>string</c> / <c>partial</c>
    /// 加进来会让一份在两个后端上都合法的表被一个只与实现语言有关的理由拒掉。这条留了判据
    /// （<c>DoesNotReserveTheHostLanguageKeywords</c>），因为"顺手把 C# 关键字加进去"是最容易
    /// 发生的一次"善意修改"。
    /// </para>
    /// <para>
    /// <c>type</c> 与 <c>_</c> 在 Python 3 里是**软关键字**（实践中是合法名字），上游仍然把
    /// 它们列进来——理由是"安全优先"。这里逐字照抄，不擅自放宽。
    /// </para>
    /// </remarks>
    public static readonly IReadOnlySet<string> ReservedWords = new[]
    {
        // ECMAScript 的保留字，以及严格模式下保留的名字。
        "await", "break", "case", "catch", "class", "const", "continue", "debugger", "default", "delete",
        "do", "else", "enum", "export", "extends", "false", "finally", "for", "function", "if", "import",
        "in", "instanceof", "new", "null", "return", "super", "switch", "this", "throw", "true", "try",
        "typeof", "var", "void", "while", "with", "yield", "let", "static", "implements", "interface",
        "package", "private", "protected", "public", "arguments", "eval",

        // Python 3.x 的关键字，以及上面没列到的软关键字。
        "False", "None", "True", "and", "as", "assert", "async", "def", "del", "elif", "except", "from",
        "global", "is", "lambda", "nonlocal", "not", "or", "pass", "raise", "match", "type", "_",
    }.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>
    /// <c>__x__</c> 这种双下划线形式（中间非空）：Python 的对象协议槽位，在所有后端上作为错误成员
    /// 名一律拒绝。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>锚点是 <c>\A</c> / <c>\z</c>，不是 <c>^</c> / <c>$</c>。</b> 上游写的是
    /// <c>/^__.+__$/</c>，而 JS 的 <c>$</c>（没有 <c>m</c> 标志）只匹配**串尾**；.NET 的 <c>$</c>
    /// 在默认选项下还匹配**末尾换行之前**的位置 ⇒ 照抄 <c>$</c> 会让 <c>"__x__\n"</c> 被判成 dunder
    /// 形式。这个差别不会在正常路径上显形（名字里带换行的绑定本来就少见），但"名字末尾一个换行"
    /// 恰好是 `C244` 那条判据在别处已经咬过一次的同一件事。判据
    /// <c>DunderMemberDoesNotAcceptATrailingNewline</c> 钉的就是这一格。
    /// </para>
    /// <para>
    /// <b><c>__</c> 与 <c>____</c> 都不匹配。</b> 它们中间是空的，不是 CPython 里真实存在的
    /// dunder 形式；写成 <c>__.*__</c> 会把它们一起放进来，而那样一条"排除中间为空"的判据就没了。
    /// </para>
    /// </remarks>
    public static Regex DunderMember => DunderMemberPattern();

    /// <summary><see cref="DunderMember"/> 的源生成实现（AOT 下不走解释）。</summary>
    /// <returns>那条正则。</returns>
    [GeneratedRegex(@"\A__.+__\z", RegexOptions.CultureInvariant)]
    private static partial Regex DunderMemberPattern();
}
