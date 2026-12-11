namespace Dsh.Infra;

/// <summary>TextShimmer 所在的副本上下文；Root 是唯一能产生装饰副本的层。</summary>
public enum ShimmerContext
{
    Root,
    Content,
    Decoration,
}

/// <summary>根节点渲染整棵结构，嵌套实例只渲染一个文本 span。</summary>
public enum ShimmerRenderMode
{
    TextContentOnly,
    Root,
}

/// <summary>TextShimmer 在一层里的可观察投影；CSS 类名由宿主映射。</summary>
public sealed record TextShimmerProjection(
    ShimmerRenderMode Mode,
    bool ActiveMarker,
    bool HasDecoration,
    bool DecorationAriaHidden,
    bool DecorationInert,
    bool HasSweep,
    bool HasHighlight,
    bool GeneratedDecorationText,
    string? DataShimmerText,
    bool BaseShowsText,
    string? BaseText,
    bool HighlightShowsText,
    string? HighlightText,
    string? OuterClassName,
    string? ContentClassName);

/// <summary>
/// TextShimmer 的纯投影规则：字符串孩子保留为可访问文本，活动根节点另渲染一份
/// 惰性装饰副本；嵌套实例继承活动状态但只渲染一个文本 span。
/// 不含 React context、DOM、inert 属性实现与 CSS。
/// </summary>
public static class TextShimmerRules
{
    public const string DataShimmerAttribute = "data-shimmer";
    public const string DataShimmerValue = "true";
    public const string DataTextAttribute = "data-shimmer-text";
    public const string AriaHiddenValue = "true";
    public const string InertAttribute = "inert";

    public static bool IsNested(ShimmerContext context) => context != ShimmerContext.Root;

    public static bool GenerateText(ShimmerContext context, bool childIsString) =>
        context == ShimmerContext.Decoration && childIsString;

    public static int DecorationCount(ShimmerContext context, bool active) =>
        context == ShimmerContext.Root && active ? 1 : 0;

    public static bool UsesTextContentForChild(bool childIsString) => childIsString;

    public static bool AppliesContentClassName(ShimmerContext context) =>
        context == ShimmerContext.Root;

    public static TextShimmerProjection Project(
        ShimmerContext context,
        bool active,
        bool childIsString,
        string? text,
        string? className,
        string? contentClassName)
    {
        if (IsNested(context))
        {
            var nestedGenerated = GenerateText(context, childIsString);
            return new TextShimmerProjection(
                ShimmerRenderMode.TextContentOnly,
                false,
                false,
                false,
                false,
                false,
                false,
                nestedGenerated,
                nestedGenerated ? text : null,
                !nestedGenerated,
                nestedGenerated ? null : text,
                false,
                null,
                className,
                null);
        }

        var decoration = active;
        var generated = decoration && childIsString;
        return new TextShimmerProjection(
            ShimmerRenderMode.Root,
            active,
            decoration,
            decoration,
            decoration,
            decoration,
            decoration,
            generated,
            generated ? text : null,
            true,
            childIsString ? text : null,
            decoration && !generated,
            decoration && !generated ? text : null,
            className,
            contentClassName);
    }
}
