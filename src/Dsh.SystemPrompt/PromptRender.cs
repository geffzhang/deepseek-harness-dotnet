namespace Dsh.SystemPrompt;

using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

using Dsh.Ai;

/// <summary>插值失败时那句话归给谁（上游 <c>kind</c> 参数的两个取值）。</summary>
internal enum PromptKind
{
    /// <summary>系统提示词分区。</summary>
    Section,

    /// <summary>运行时上下文。</summary>
    Context,
}

/// <summary>
/// 把装配结果渲染成模型读到的文字（上游 <c>renderPrompt</c> / <c>renderContextSections</c> /
/// <c>joinContextSections</c> / <c>renderContextSnapshot</c> 与私有的 <c>interpolate</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>插值是"严格"的：未注册、没有值、写坏了的引用一律抛，不静默留着 <c>{{name}}</c>。</b>
/// 理由是不对称的代价——提示词里躺着一个没替换的花括号，模型会把它当正文读，
/// 于是"配置写错了"变成"模型行为怪"，而没有任何一层会红。所以宁可让这一回合失败。
/// </para>
/// <para>
/// <b>只有一种情况算字面正文：一个 <c>{{</c> 之后**再也找不到** <c>}}</c>。</b> 上游的理由写在注释里：
/// shell 的 <c>${X:-{{fallback}</c> 这种写法必须原样活下去。但"后面还有 <c>}}</c>"就一定是写坏了，
/// 两种情况的区别在于**全文扫描**而不是局部猜测。
/// </para>
/// <para>
/// <b>替换进去的值不再被扫描。</b> 一次替换的结果是数据不是模板——否则一个值里带
/// <c>{{sneaky}}</c> 就会被当成引用再解析一遍，等于把用户数据当代码执行。
/// </para>
/// </remarks>
public static partial class PromptRender
{
    /// <summary>运行时上下文快照的开场白（逐字）。</summary>
    /// <remarks>
    /// 这句话是给模型的**覆盖声明**：新的快照作废所有更早的快照。少了它，多轮之后模型会把
    /// 历史里每一份旧快照都当现行事实。
    /// </remarks>
    public const string ContextSnapshotHeader =
        "Current runtime context. This snapshot supersedes earlier runtime-context snapshots.";

    /// <summary>变量名语法的**人读形式**，只用于错误文案。</summary>
    /// <remarks>
    /// 上游用 <c>String(VARIABLE_NAME)</c> 从正则本身印出来，所以文案与行为不可能分叉。
    /// 本仓做不到：.NET 的 <see cref="Regex.ToString"/> 印的是 <c>\A…\z</c>，与上游的
    /// <c>/^…$/</c> 逐字不同。于是这里写死人读形式，并由两条判据把两者钉在一起——
    /// 一条判文案、一条判 <c>{{a\n}}</c> 必须被拒（`C244`）。
    /// </remarks>
    private const string VariableNameSyntax = "/^[a-z][a-z0-9_]*$/";

    /// <summary>变量名语法的<b>人读形式</b>（供注册侧的错误文案复用）。</summary>
    /// <remarks>
    /// <b>这是第二份，不是一个"顺便导出的实现细节"。</b> 注册侧（<c>SystemPrompt.variable</c>）
    /// 与渲染侧（插值器）用的是同一条语法，但两处文案不同、该指的方向也不同，
    /// 所以只共享这句文本、不共享"要不要抛"的判断。`C244` 记的就是这一格。
    /// </remarks>
    internal static string VariableNameSyntaxText => VariableNameSyntax;

    /// <summary>判断一个名字是不是合法的变量名。</summary>
    /// <param name="name">要判的名字。</param>
    /// <returns>合法为真。</returns>
    internal static bool IsVariableName(string name) => VariableName().IsMatch(name);

    /// <summary>渲染系统提示词：插值、丢掉空分区、其余用空行连接。</summary>
    /// <param name="assembly">要渲染的装配。</param>
    /// <returns>渲染结果；所有分区都为空时是空串。</returns>
    /// <exception cref="InvalidOperationException">遇到写坏、未注册或没有值的引用。</exception>
    public static string RenderPrompt(PromptAssembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);

        var rendered = new List<string>(assembly.Sections.Count);
        foreach (var section in assembly.Sections)
        {
            var text = section.Interpolate == false
                ? section.Text
                : Interpolate(section.Name, section.Text, assembly.Variables, PromptKind.Section);
            if (text.Length > 0)
            {
                rendered.Add(text);
            }
        }

        return string.Join("\n\n", rendered);
    }

    /// <summary>渲染完整的动态上下文快照，字面量贡献原样保留。</summary>
    /// <param name="assembly">要渲染的装配。</param>
    /// <returns>当前完整快照；没有上下文生效时是空串。</returns>
    /// <exception cref="InvalidOperationException">遇到写坏、未注册或没有值的引用。</exception>
    public static string RenderContextSnapshot(PromptAssembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);

        return JoinContextSections(RenderContextSections(assembly));
    }

    /// <summary>把已经渲染好的一组分节连成模型读到的那段快照。</summary>
    /// <param name="sections">已经渲染过的分节。</param>
    /// <returns>当前完整快照，或以空串表示"没有上下文生效"。</returns>
    /// <remarks>
    /// <b>单独一个函数是有原因的：</b> 同时需要"分节"与"连起来的文字"的调用方
    /// （`agent.ts` 要前者去回答"这段是谁贡献的"，要后者写进消息）只该插值一次。
    /// 分成两个入口就必然有人插两遍，而插值会求值提供者——那不是纯函数。
    /// </remarks>
    public static string JoinContextSections(IReadOnlyList<ContextSnapshotSection> sections)
    {
        ArgumentNullException.ThrowIfNull(sections);

        var body = string.Join("\n\n", sections.Select(section => section.Text));
        if (body.Length == 0)
        {
            return string.Empty;
        }

        return $"{ContextSnapshotHeader}\n\n{body}";
    }

    /// <summary>
    /// 渲染快照，但保留它是从哪些具名贡献拼出来的。
    /// </summary>
    /// <param name="assembly">要渲染的装配。</param>
    /// <returns>每条渲染出非空正文的贡献一项。</returns>
    /// <exception cref="InvalidOperationException">遇到写坏、未注册或没有值的引用。</exception>
    public static IReadOnlyList<ContextSnapshotSection> RenderContextSections(PromptAssembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);

        var rendered = new List<ContextSnapshotSection>(assembly.Contexts.Count);
        foreach (var context in assembly.Contexts)
        {
            var text = context.Interpolate == false
                ? context.Text
                : Interpolate(context.Name, context.Text, assembly.Variables, PromptKind.Context);
            if (text.Length > 0)
            {
                rendered.Add(new ContextSnapshotSection(context.Name, text));
            }
        }

        return rendered;
    }

    /// <summary>求值一段正文里的全部 <c>{{variable}}</c> 引用。</summary>
    /// <param name="name">这段正文属于谁，用于错误文案。</param>
    /// <param name="text">正文。</param>
    /// <param name="variables">变量表；<see langword="null"/> 值表示"注册过但没有值"。</param>
    /// <param name="kind">归因到分区还是上下文。</param>
    /// <returns>插值后的正文。</returns>
    /// <exception cref="InvalidOperationException">写坏、未注册或没有值。</exception>
    private static string Interpolate(
        string name,
        string text,
        OrderedDictionary<string, string?> variables,
        PromptKind kind)
    {
        var builder = new StringBuilder(text.Length);
        var last = 0;
        var kindName = kind == PromptKind.Section ? "section" : "context";
        for (var open = text.IndexOf("{{", 0, StringComparison.Ordinal);
             open >= 0;
             open = text.IndexOf("{{", last, StringComparison.Ordinal))
        {
            // 上游是对 `text.slice(open)` 做 `^...` 匹配，这里照做：切片之后的行首锚才落到
            // 要扫的位置上。用 `Regex.Match(text, open)` 配 `\A` 会锚在 index 0，是另一个东西。
            var group = GroupAt().Match(text.Substring(open));
            if (!group.Success)
            {
                // 后面还有 `}}` 就是写坏了；一个也没有才是字面正文。
                if (text.IndexOf("}}", open + 2, StringComparison.Ordinal) >= 0)
                {
                    throw new InvalidOperationException(
                        $"malformed prompt variable reference at \"{SafeSlice(text, open, 16)}…\" in {kindName} \"{name}\" (references are complete simple {{{{name}}}} groups)");
                }

                builder.Append(text, last, open + 2 - last);
                last = open + 2;
                continue;
            }

            // `{{}}` 得到一个空名字，走"名字不合法"那条。
            var variable = group.Value[2..^2];
            if (!VariableName().IsMatch(variable))
            {
                throw new InvalidOperationException(
                    $"malformed prompt variable reference \"{{{{{variable}}}}}\" in {kindName} \"{name}\" (variable names match {VariableNameSyntax})");
            }

            // 不把未注册的名字解析成"别的什么东西"。C# 的 OrderedDictionary 没有原型链，
            // 这一条在本仓**结构上恒真**；判据留着当钉子（`C245`）。
            if (!variables.TryGetValue(variable, out var value))
            {
                var known = variables.Keys.ToList();
                throw new InvalidOperationException(
                    $"unknown prompt variable \"{{{{{variable}}}}}\" in {kindName} \"{name}\"; registered variables: {(known.Count > 0 ? string.Join(", ", known) : "(none)")}");
            }

            if (value is null)
            {
                throw new InvalidOperationException(
                    $"prompt variable \"{{{{{variable}}}}}\" has no value for this assembly ({kindName} \"{name}\")");
            }

            builder.Append(text, last, open - last);
            builder.Append(value);
            last = open + group.Value.Length;
        }

        builder.Append(text, last, text.Length - last);
        return builder.ToString();
    }

    /// <summary>取从 <paramref name="start"/> 起最多 <paramref name="length"/> 个字符，越过末尾就截到末尾。</summary>
    /// <param name="text">源文本。</param>
    /// <param name="start">起点。</param>
    /// <param name="length">期望长度。</param>
    /// <returns>那一段。</returns>
    /// <remarks>上游用 <c>String.prototype.slice</c>，它越界时自动截断；<c>Substring</c> 会抛。</remarks>
    private static string SafeSlice(string text, int start, int length)
    {
        var end = Math.Min(text.Length, start + length);
        return text[start..end];
    }

    /// <summary>一个完整 <c>{{…}}</c> 组（名字之后再校验）。</summary>
    /// <returns>锚在切片开头的匹配。</returns>
    [GeneratedRegex(@"\A\{\{([^{}]*)\}\}", RegexOptions.CultureInvariant)]
    private static partial Regex GroupAt();

    /// <summary>合法的变量名：写在大括号之间的那一段。</summary>
    /// <returns>锚住整串的匹配。</returns>
    /// <remarks>
    /// <b>⚠️ 这里必须是 <c>\A…\z</c>，不能照抄上游的 <c>^…$</c>。</b> JS 的 <c>$</c> 只匹配输入末尾，
    /// 而 .NET 的 <c>$</c> 还匹配**末尾换行之前**的那个位置 —— 于是 <c>{{a\n}}</c> 在 JS 里
    /// 是"名字不合法"，在 .NET 里会**静默通过**、变成一个"未注册变量"。两种结局的文案不同，
    /// 但都不会拦住它；判据 <c>RejectsANameThatEndsWithANewline</c> 钉的就是这一处。
    /// </remarks>
    [GeneratedRegex(@"\A[a-z][a-z0-9_]*\z", RegexOptions.CultureInvariant)]
    private static partial Regex VariableName();
}
