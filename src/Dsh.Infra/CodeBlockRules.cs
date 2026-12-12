using System.Globalization;

namespace Dsh.Infra;

/// <summary>CodeBlock 正文的三条渲染臂。</summary>
public enum CodeBlockBodyKind
{
    /// <summary>流式高亮会话生成的 token 树。</summary>
    Streamed,
    /// <summary>shiki 生成的静态 HTML。</summary>
    Html,
    /// <summary>未启用高亮时的逐行纯文本。</summary>
    Plain,
}

/// <summary>CodeBlock 头部形态。</summary>
public enum CodeBlockBannerKind
{
    /// <summary>不渲染头部。</summary>
    None,
    /// <summary>渲染共享 CodeToolbar。</summary>
    Toolbar,
    /// <summary>渲染 CodeBlock 自己的语言与复制条。</summary>
    Plain,
}

/// <summary>流式 pre 需要镜像的 shiki css-variables 属性。</summary>
/// <param name="ClassName">pre 的 class 字面量。</param>
/// <param name="Style">内联样式键和值，顺序与上游对象一致。</param>
/// <param name="TabIndex">pre 的 tabIndex。</param>
public sealed record CodeShikiPreProjection(
    string ClassName,
    IReadOnlyList<CssStyleProperty> Style,
    int TabIndex);

/// <summary>已经完成、后续帧不再重 tokenize 的一段连续行。</summary>
/// <param name="StartLine">段首行号，从 0 开始。</param>
/// <param name="LineCount">段内行数。</param>
public sealed record CodeLineGroupRange(int StartLine, int LineCount);

/// <summary>流式分组状态。</summary>
/// <param name="Groups">已经封口的行组。</param>
/// <param name="PendingLines">尚未封口的后续行数。</param>
/// <param name="NextLine">下一个待渲染行的行号。</param>
public sealed record CodeLineGroupState(
    IReadOnlyList<CodeLineGroupRange> Groups,
    int PendingLines,
    int NextLine)
{
    /// <summary>pending 与 tail 合并后的尾组起点。</summary>
    public int TailStartLine => NextLine - PendingLines;

    /// <summary>没有收到任何行时的初始状态。</summary>
    public static CodeLineGroupState Empty { get; } = new([], 0, 0);
}

/// <summary>CodeBlock 头部的可观察投影。</summary>
/// <param name="Kind">头部形态。</param>
/// <param name="InfoString">纯文本 banner 的语言文案；其它形态为空串。</param>
/// <param name="LocalWrapToggleVisible">CodeBlock 是否给 toolbar 传本地 wrap 切换回调。</param>
public sealed record CodeBlockBannerProjection(
    CodeBlockBannerKind Kind,
    string InfoString,
    bool LocalWrapToggleVisible);

/// <summary>CodeBlock 一次渲染的可观察投影；不含 React、高亮、DOM、clipboard 与 CSS 实现。</summary>
/// <param name="TrimmedCode">只裁掉一个末尾换行的显示源文本。</param>
/// <param name="SourceLines">开启行号时的逐行文本；否则为 null。</param>
/// <param name="RootClasses">根节点 class token，顺序与 clsx 实参一致。</param>
/// <param name="LineNumbersAttributeValue">data-line-numbers 的值；缺席时为 null。</param>
/// <param name="CodeWrapAttributeValue">data-code-wrap 的值；缺席时为 null。</param>
/// <param name="GutterVarName">行号栏宽度自定义属性名；缺席时为 null。</param>
/// <param name="GutterVarValue">行号栏宽度 ch 值；缺席时为 null。</param>
/// <param name="Banner">头部投影。</param>
/// <param name="Body">正文渲染臂。</param>
/// <param name="ShikiPre">流式臂的 pre 属性；其它臂为 null。</param>
public sealed record CodeBlockProjection(
    string TrimmedCode,
    IReadOnlyList<string>? SourceLines,
    IReadOnlyList<string> RootClasses,
    string? LineNumbersAttributeValue,
    string? CodeWrapAttributeValue,
    string? GutterVarName,
    string? GutterVarValue,
    CodeBlockBannerProjection Banner,
    CodeBlockBodyKind Body,
    CodeShikiPreProjection? ShikiPre);

/// <summary>
/// 上游 CodeBlock 的纯规则：显示裁剪、行号栏、根标记、wrap 属性、头部分支、
/// 正文三臂选择与流式 32 行分组。toolbar 内部归 CodeToolbarRules，
/// ReadBlock 的 data-code-wrap 语义不在本片复用。
/// </summary>
public static class CodeBlockRules
{
    /// <summary>完成行进入稳定 DOM 组的长度。</summary>
    public const int StreamingLineGroupSize = 32;

    /// <summary>行号栏宽度至少保留两位。</summary>
    public const int MinimumLineNumberDigits = 2;

    /// <summary>根节点 CSS module token。</summary>
    public const string RootClass = "block";

    /// <summary>所有 CodeBlock 共有的语义 token。</summary>
    public const string SemanticClass = "md-code-block";

    /// <summary>开启行号时的根节点 CSS module token。</summary>
    public const string NumberedClass = "numbered";

    /// <summary>带共享 toolbar 时的根节点 CSS module token。</summary>
    public const string CardClass = "card";

    /// <summary>源内容容器 CSS module token。</summary>
    public const string ContentClass = "content";

    /// <summary>纯文本 pre CSS module token。</summary>
    public const string PlainClass = "plain";

    /// <summary>每一行 CSS module token。</summary>
    public const string LineClass = "line";

    /// <summary>头部外层 CSS module token。</summary>
    public const string BannerWrapClass = "bannerWrap";

    /// <summary>纯文本 banner CSS module token。</summary>
    public const string BannerClass = "banner";

    /// <summary>语言文案 CSS module token。</summary>
    public const string InfoStringClass = "infostring";

    /// <summary>复制按钮容器 CSS module token。</summary>
    public const string ActionClass = "action";

    /// <summary>复制按钮 CSS module token。</summary>
    public const string CopyButtonClass = "copyButton";

    /// <summary>纯文本 banner 的固定标记，复用 CodeToolbar 的同一字面量。</summary>
    public const string DataBanner = CodeToolbarRules.DataBanner;

    /// <summary>源内容容器固定标记。</summary>
    public const string DataContent = "data-code-block-content";

    /// <summary>行号栏宽度自定义属性名。</summary>
    public const string GutterVarName = "--dsl-code-block-line-number-width";

    /// <summary>行号栏标记属性名。</summary>
    public const string LineNumbersAttribute = "data-line-numbers";

    /// <summary>wrap 标记属性名。</summary>
    public const string CodeWrapAttribute = "data-code-wrap";

    /// <summary>流式 pre 的 class 字面量。</summary>
    public const string ShikiClassName = "shiki css-variables";

    /// <summary>流式 pre 的背景色。</summary>
    public const string ShikiBackground = "var(--shiki-background)";

    /// <summary>流式 pre 的前景色。</summary>
    public const string ShikiForeground = "var(--shiki-foreground)";

    /// <summary>流式 pre 的 tabIndex。</summary>
    public const int ShikiTabIndex = 0;

    /// <summary>只裁掉一个末尾 \n；CRLF 只去掉 LF，多个换行只去掉最后一个。</summary>
    public static string TrimForDisplay(string code)
    {
        ArgumentNullException.ThrowIfNull(code);
        return code.EndsWith('\n') ? code[..^1] : code;
    }

    /// <summary>行号开启时按裁剪后的 \n 切行；每行空串也保留。</summary>
    public static IReadOnlyList<string>? SourceLines(string code, bool lineNumbers) =>
        lineNumbers ? TrimForDisplay(code).Split('\n') : null;

    /// <summary>行号栏取行数位数但不小于两位；未开启行号时不写自定义属性。</summary>
    public static string? GutterVarValue(IReadOnlyList<string>? sourceLines)
    {
        if (sourceLines is null) return null;
        var digits = Math.Max(
            MinimumLineNumberDigits,
            sourceLines.Count.ToString(CultureInfo.InvariantCulture).Length);
        return digits.ToString(CultureInfo.InvariantCulture) + "ch";
    }

    /// <summary>根 class 按 clsx 实参顺序投影；null/空串自定义 class 忽略，空白 class 保留。</summary>
    public static IReadOnlyList<string> ClassTokens(
        bool lineNumbers,
        bool hasToolbarLabels,
        string? className)
    {
        List<string> tokens = [RootClass, SemanticClass];
        if (lineNumbers) tokens.Add(NumberedClass);
        if (hasToolbarLabels) tokens.Add(CardClass);
        if (!string.IsNullOrEmpty(className)) tokens.Add(className);
        return tokens;
    }

    /// <summary>data-line-numbers 只在开启行号时写出 true。</summary>
    public static string? LineNumbersAttributeValue(bool lineNumbers) => lineNumbers ? "true" : null;

    /// <summary>只有 undefined 的 wrap 才取本地默认 true；显式 false 保持 false。</summary>
    public static bool EffectiveWrap(bool? wrap) => wrap ?? true;

    /// <summary>没有 toolbarLabels 时完全不写 data-code-wrap；有时总写 true/false 字符串。</summary>
    public static string? CodeWrapAttributeValue(bool hasToolbarLabels, bool? wrap) =>
        hasToolbarLabels ? (EffectiveWrap(wrap) ? "true" : "false") : null;

    /// <summary>只有渲染头部、传入 toolbarLabels 且 wrap 未受控时才传本地切换回调。</summary>
    public static bool LocalWrapToggleVisible(bool showHeader, bool hasToolbarLabels, bool? wrap) =>
        showHeader && hasToolbarLabels && wrap is null;

    /// <summary>按 showHeader 与 toolbarLabels 分出三条头部形态；语言文案只在纯 banner 出现。</summary>
    public static CodeBlockBannerProjection Banner(
        bool showHeader,
        bool hasToolbarLabels,
        bool? wrap,
        string? language)
    {
        var kind = !showHeader
            ? CodeBlockBannerKind.None
            : hasToolbarLabels
                ? CodeBlockBannerKind.Toolbar
                : CodeBlockBannerKind.Plain;
        return new CodeBlockBannerProjection(
            kind,
            kind == CodeBlockBannerKind.Plain ? language ?? string.Empty : string.Empty,
            LocalWrapToggleVisible(showHeader, hasToolbarLabels, wrap));
    }

    /// <summary>流式 token 树优先；否则非流式高亮走 HTML；其余走纯文本。</summary>
    public static CodeBlockBodyKind ChooseBody(
        bool highlighting,
        bool streaming,
        bool streamedBodyAvailable,
        bool htmlAvailable)
    {
        if (highlighting && streaming && streamedBodyAvailable) return CodeBlockBodyKind.Streamed;
        if (highlighting && !streaming && htmlAvailable) return CodeBlockBodyKind.Html;
        return CodeBlockBodyKind.Plain;
    }

    /// <summary>流式 pre 镜像的 shiki css-variables 属性。</summary>
    public static CodeShikiPreProjection ShikiPreProps() =>
        new(
            ShikiClassName,
            [
                new CssStyleProperty("backgroundColor", ShikiBackground),
                new CssStyleProperty("color", ShikiForeground),
            ],
            ShikiTabIndex);

    /// <summary>把新增完成行压入分组状态；generation 变化时丢弃旧组从头计。</summary>
    public static CodeLineGroupState AdvanceGroups(
        CodeLineGroupState? previous,
        int appendedLines,
        bool sameGeneration)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(appendedLines);
        var state = sameGeneration ? previous ?? CodeLineGroupState.Empty : CodeLineGroupState.Empty;
        var groups = state.Groups.ToList();
        var pending = state.PendingLines;
        var nextLine = state.NextLine;

        for (var index = 0; index < appendedLines; index++)
        {
            pending += 1;
            nextLine += 1;
            if (pending != StreamingLineGroupSize) continue;
            groups.Add(new CodeLineGroupRange(nextLine - StreamingLineGroupSize, StreamingLineGroupSize));
            pending = 0;
        }

        return new CodeLineGroupState(groups, pending, nextLine);
    }

    /// <summary>把上游 props 与可用渲染结果折成结构化投影。</summary>
    public static CodeBlockProjection Project(
        string code,
        string? language = null,
        bool lineNumbers = false,
        bool showHeader = true,
        bool hasToolbarLabels = false,
        bool? wrap = null,
        bool highlighting = false,
        bool streaming = false,
        bool streamedBodyAvailable = false,
        bool htmlAvailable = false,
        string? className = null)
    {
        ArgumentNullException.ThrowIfNull(code);
        var trimmed = TrimForDisplay(code);
        var sourceLines = SourceLines(code, lineNumbers);
        var body = ChooseBody(highlighting, streaming, streamedBodyAvailable, htmlAvailable);

        return new CodeBlockProjection(
            trimmed,
            sourceLines,
            ClassTokens(lineNumbers, hasToolbarLabels, className),
            LineNumbersAttributeValue(lineNumbers),
            CodeWrapAttributeValue(hasToolbarLabels, wrap),
            sourceLines is null ? null : GutterVarName,
            GutterVarValue(sourceLines),
            Banner(showHeader, hasToolbarLabels, wrap, language),
            body,
            body == CodeBlockBodyKind.Streamed ? ShikiPreProps() : null);
    }
}
