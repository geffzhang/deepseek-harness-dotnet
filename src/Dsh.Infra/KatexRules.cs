namespace Dsh.Infra;

using System.Text.RegularExpressions;

/// <summary>style 属性里的一条声明；名称已经转成 React 的 camelCase。</summary>
/// <param name="Name">camelCase 属性名。</param>
/// <param name="Value">去掉两端空白后的值。</param>
public sealed record CssStyleProperty(string Name, string Value);

/// <summary>KaTeX DOM 属性映射到 React 后的三种形态。</summary>
public enum KatexAttributeKind
{
    /// <summary>class 改名为 className。</summary>
    ClassName,

    /// <summary>style 字符串转成声明列表。</summary>
    Style,

    /// <summary>其余属性原名原值。</summary>
    Other,
}

/// <summary>一个 DOM 属性到 React props 的投影；不含 React 元素创建。</summary>
/// <param name="Kind">属性形态。</param>
/// <param name="Name">React props 中的名字。</param>
/// <param name="Value">属性值；style 保留原字符串。</param>
/// <param name="Style">style 属性的声明列表；其余属性为空。</param>
public sealed record KatexAttributeProjection(
    KatexAttributeKind Kind,
    string Name,
    string Value,
    IReadOnlyList<CssStyleProperty> Style);

/// <summary>三段渲染链实际选择的一支。</summary>
public enum KatexRenderKind
{
    /// <summary>严格渲染成功。</summary>
    Strict,

    /// <summary>strict: ignore 重试成功。</summary>
    StrictIgnore,

    /// <summary>两次都失败，走手工错误 span。</summary>
    ErrorSpan,
}

/// <summary>传给 KaTeX 的一次渲染选项。</summary>
/// <param name="DisplayMode">块级/行内模式。</param>
/// <param name="ThrowOnError">上游 throwOnError。</param>
/// <param name="Strict">上游 strict；严格渲染为 null。</param>
public sealed record KatexRenderOptions(bool DisplayMode, bool ThrowOnError, string? Strict);

/// <summary>两次渲染都失败时的手工错误 span 投影。</summary>
/// <param name="ClassName">上游 katex-error 字面量。</param>
/// <param name="Style">内联样式声明。</param>
/// <param name="Title">调用方给出的 String(error)，逐字保留。</param>
/// <param name="Text">原 TeX 源码，逐字保留。</param>
public sealed record KatexErrorProjection(
    string ClassName,
    IReadOnlyList<CssStyleProperty> Style,
    string Title,
    string Text);

/// <summary>整个三段链的渲染决策；Html 只在成功分支出现。</summary>
/// <param name="DisplayMode">透传的 displayMode。</param>
/// <param name="Kind">命中的分支。</param>
/// <param name="Html">KaTeX 输出的 HTML 字符串；错误分支为 null。</param>
/// <param name="Options">该分支使用的渲染选项。</param>
/// <param name="Error">错误分支的 span 投影；成功分支为 null。</param>
public sealed record KatexRenderPlan(
    bool DisplayMode,
    KatexRenderKind Kind,
    string? Html,
    KatexRenderOptions Options,
    KatexErrorProjection? Error);

/// <summary>
/// 上游 katex.tsx 的纯规则：styleObject、属性改名与三段渲染决策。
/// 不实现 DOMParser、KaTeX 渲染、React createElement 或 CSS 视觉等价。
/// </summary>
public static class KatexRules
{
    /// <summary>DOM 的 class 属性名。</summary>
    public const string ClassAttribute = "class";

    /// <summary>React 的 className 属性名。</summary>
    public const string ClassPropertyName = "className";

    /// <summary>DOM/React 的 style 属性名。</summary>
    public const string StyleAttribute = "style";

    /// <summary>手工错误 span 的 class。</summary>
    public const string ErrorClass = "katex-error";

    /// <summary>手工错误 span 的颜色字面量。</summary>
    public const string ErrorColor = "#cc0000";

    /// <summary>重试时的 strict 字面量。</summary>
    public const string IgnoreStrictness = "ignore";

    private static readonly Regex KebabProperty = new(
        "-([a-z])",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>
    /// 复刻 styleObject：按分号切声明、按首个冒号拆开、两端 trim、kebab 小写字母转大写。
    /// 同名声明后写覆盖前写，但保留首次插入位置。
    /// </summary>
    public static IReadOnlyList<CssStyleProperty> StyleObject(string css)
    {
        ArgumentNullException.ThrowIfNull(css);
        var properties = new List<CssStyleProperty>();
        var positions = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var declaration in css.Split(';'))
        {
            var colon = declaration.IndexOf(':');
            if (colon < 0) continue;

            var name = declaration[..colon].Trim();
            var key = CamelCase(name);
            var value = declaration[(colon + 1)..].Trim();
            if (positions.TryGetValue(key, out var position))
            {
                properties[position] = new CssStyleProperty(key, value);
                continue;
            }

            positions[key] = properties.Count;
            properties.Add(new CssStyleProperty(key, value));
        }

        return properties.ToArray();
    }

    /// <summary>一个 DOM 属性到 React props 的映射；其余属性原名原值。</summary>
    public static KatexAttributeProjection ProjectAttribute(string name, string value)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(value);
        if (name == ClassAttribute)
        {
            return new KatexAttributeProjection(KatexAttributeKind.ClassName, ClassPropertyName, value, []);
        }

        if (name == StyleAttribute)
        {
            return new KatexAttributeProjection(
                KatexAttributeKind.Style, StyleAttribute, value, StyleObject(value));
        }

        return new KatexAttributeProjection(KatexAttributeKind.Other, name, value, []);
    }

    /// <summary>第一支：throwOnError: true，不传 strict。</summary>
    public static KatexRenderOptions StrictOptions(bool displayMode) => new(displayMode, true, null);

    /// <summary>第二支：strict: 'ignore' 且 throwOnError: false。</summary>
    public static KatexRenderOptions IgnoreOptions(bool displayMode) =>
        new(displayMode, false, IgnoreStrictness);

    /// <summary>两次渲染都失败时的手工 span；title 由调用方给出 String(error) 文本。</summary>
    public static KatexErrorProjection ErrorSpan(string value, string errorText) =>
        new(ErrorClass, [new CssStyleProperty("color", ErrorColor)], errorText, value);

    /// <summary>
    /// 三段渲染链：严格结果优先；否则 ignore 重试；再用手工 span。
    /// null 表示该支抛出异常，空字符串仍是成功结果。
    /// </summary>
    public static KatexRenderPlan Plan(
        string? strictHtml,
        string? ignoreHtml,
        string value,
        string errorText,
        bool displayMode)
    {
        if (strictHtml is not null)
        {
            return new KatexRenderPlan(
                displayMode,
                KatexRenderKind.Strict,
                strictHtml,
                StrictOptions(displayMode),
                null);
        }

        if (ignoreHtml is not null)
        {
            return new KatexRenderPlan(
                displayMode,
                KatexRenderKind.StrictIgnore,
                ignoreHtml,
                IgnoreOptions(displayMode),
                null);
        }

        return new KatexRenderPlan(
            displayMode,
            KatexRenderKind.ErrorSpan,
            null,
            IgnoreOptions(displayMode),
            ErrorSpan(value, errorText));
    }

    private static string CamelCase(string name) => KebabProperty.Replace(
        name,
        match => char.ToUpperInvariant(match.Groups[1].Value[0]).ToString());
}
