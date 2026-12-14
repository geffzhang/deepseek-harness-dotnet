namespace Dsh.Desktop.Host;

using Dsh.Infra;
using Dsh.Tools;

/// <summary>时间线在视图上真正画出来的行类别。</summary>
public enum DesktopVisualRowKind
{
    User,
    Step,
    Stream,
    Heading,
    Code,
    Quote,
    List,
    Rule,
    Math,
    Call,
    Result,
    Read,
    Search,
    Diff,
    Web,
    Approval,
    ApprovalResult,
    Done,
    Canceled,
    Failed,
}

/// <summary>一条可直接交给 Avalonia 建控件的纯规则行。</summary>
/// <param name="TimelineIndex">投影器里的行下标；增量更新仍按它定位。</param>
/// <param name="Sequence">产生该行的事件序号。</param>
/// <param name="TimelineKind">原时间线的语义类别。</param>
/// <param name="Kind">视图行的类别。</param>
/// <param name="Text">可直接显示的文本。</param>
/// <param name="CodeBlock">代码块的显示裁剪与行号投影；仅代码行携带。</param>
/// <param name="AnsiSpans">终端输出这一行的样式 run；仅终端结果行携带。</param>
/// <param name="CopyText">复制按钮写入的原始负载；与可见文本分开，保留 ANSI 与末尾换行。</param>
/// <param name="ReadBlock">读文件结果的投影；仅 read 行携带。</param>
/// <param name="ReadLines">读文件结果的行号与正文；仅 read 行携带。</param>
/// <param name="InlineRuns">Markdown 行内样式 run；仅模型 Markdown 块携带。</param>
/// <param name="HighlightLines">逐行高亮 span；仅代码块携带，未解析到语法时是明文 span。</param>
/// <param name="Toolbar">代码块共享工具栏的语言标签与按钮投影；仅代码块携带。</param>
public sealed record DesktopVisualRow(
    int TimelineIndex,
    long Sequence,
    DesktopTimelineRowKind TimelineKind,
    DesktopVisualRowKind Kind,
    string Text,
    CodeBlockProjection? CodeBlock = null,
    IReadOnlyList<AnsiTextSpan>? AnsiSpans = null,
    string? CopyText = null,
    ReadBlockView? ReadBlock = null,
    IReadOnlyList<ReadBlockLine>? ReadLines = null,
    IReadOnlyList<MarkdownInlineRun>? InlineRuns = null,
    IReadOnlyList<IReadOnlyList<HighlightSpan>>? HighlightLines = null,
    CodeToolbarView? Toolbar = null)
{
    /// <summary>控件名字与样式都用的稳定 token。</summary>
    public string StyleToken => Kind switch
    {
        DesktopVisualRowKind.User => "user",
        DesktopVisualRowKind.Step => "step",
        DesktopVisualRowKind.Stream => "stream",
        DesktopVisualRowKind.Heading => "heading",
        DesktopVisualRowKind.Code => "code",
        DesktopVisualRowKind.Quote => "quote",
        DesktopVisualRowKind.List => "list",
        DesktopVisualRowKind.Rule => "rule",
        DesktopVisualRowKind.Math => "math",
        DesktopVisualRowKind.Call => "call",
        DesktopVisualRowKind.Result => "result",
        DesktopVisualRowKind.Read => "read",
        DesktopVisualRowKind.Search => "search",
        DesktopVisualRowKind.Diff => "diff",
        DesktopVisualRowKind.Web => "web",
        DesktopVisualRowKind.Approval => "approval",
        DesktopVisualRowKind.ApprovalResult => "approval-result",
        DesktopVisualRowKind.Done => "done",
        DesktopVisualRowKind.Canceled => "canceled",
        DesktopVisualRowKind.Failed => "failed",
        _ => throw new ArgumentOutOfRangeException(nameof(Kind)),
    };
}

/// <summary>
/// 把时间线行再投成最小视觉行：非流式行保持一行；模型行用确定性 Markdown 子集拆成
/// 标题/代码/引用/列表等块，每行带稳定样式 token。不是 Markdown 组件等价。
/// </summary>
public static class DesktopTimelineVisualProjection
{
    /// <summary>模型行固定前缀；只有第一行带它。</summary>
    public const string StreamPrefix = "模型：";

    private const string CodeLabel = "代码块";
    private const string WrapLabel = "自动换行";
    private const string UnwrapLabel = "取消自动换行";
    private const string CopyLabel = "复制";
    private const string CopiedLabel = "复制成功";

    /// <summary>取模型行的 Markdown 源；不是模型行返回 null。</summary>
    public static string? StreamSource(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return text.StartsWith(StreamPrefix, StringComparison.Ordinal)
            ? text[StreamPrefix.Length..]
            : null;
    }

    /// <summary>投影一条时间线行；流式行按给定 arm 解析，带会话时代码块走增量高亮。</summary>
    public static IReadOnlyList<DesktopVisualRow> Project(
        DesktopTimelineRow row,
        int timelineIndex,
        MarkdownParseArm arm = MarkdownParseArm.Settled,
        ICodeHighlightTokenizer? tokenizer = null,
        StreamingHighlightSession? streamingSession = null)
    {
        ArgumentNullException.ThrowIfNull(row);

        if (row.Kind != DesktopTimelineRowKind.Stream)
        {
            if (row.Kind == DesktopTimelineRowKind.Result
                && row.Card is ToolResultView.ReadCard read)
            {
                var readLines = read.Lines
                    .Select(line => new ReadBlockLine(line.Number, line.Text))
                    .ToArray();
                var projection = ReadBlockRules.Project(
                    readLines,
                    read.TotalLines,
                    (shown, total) => $"显示 {shown} / {total} 行");
                var text = projection.StatusVisible ? projection.StatusText + "\n" : string.Empty;
                text += string.Join("\n", readLines.Select(line => line.Text));
                return [new DesktopVisualRow(
                    timelineIndex,
                    row.Sequence,
                    row.Kind,
                    DesktopVisualRowKind.Read,
                    text,
                    CopyText: projection.CopyEnabled ? projection.CopyText : null,
                    ReadBlock: projection,
                    ReadLines: readLines)];
            }
            if (row.Kind == DesktopTimelineRowKind.Result
                && row.Card is ToolResultView.WebSearchCard webSearch)
            {
                return [WebSearchVisual(row, timelineIndex, webSearch)];
            }
            if (row.Kind == DesktopTimelineRowKind.Result
                && row.Card is ToolResultView.WebFetchCard webFetch)
            {
                return [WebFetchVisual(row, timelineIndex, webFetch)];
            }
            if (row.Kind == DesktopTimelineRowKind.Result
                && row.Card is ToolResultView.DiffCard diff)
            {
                return [DiffVisual(row, timelineIndex, diff)];
            }
            if (row.Kind == DesktopTimelineRowKind.Result
                && row.Card is ToolResultView.SearchMatchesCard matches)
            {
                var files = matches.Files
                    .Select(file => new Dsh.Infra.SearchFileGroup(
                        file.Path,
                        file.Matches
                            .Select(match => new Dsh.Infra.SearchLineMatch(match.LineNumber, match.Line))
                            .ToArray()))
                    .ToArray();
                return [SearchVisual(
                    row,
                    timelineIndex,
                    SearchBlockData.ForMatches(files),
                    matches.Total,
                    matches.Truncated)];
            }
            if (row.Kind == DesktopTimelineRowKind.Result
                && row.Card is ToolResultView.SearchPathsCard searchPaths)
            {
                return [SearchVisual(
                    row,
                    timelineIndex,
                    SearchBlockData.ForPaths(searchPaths.Paths.ToArray()),
                    searchPaths.Total,
                    searchPaths.Truncated)];
            }
            if (row.Kind == DesktopTimelineRowKind.Result
                && row.Card is ToolResultView.TerminalCard terminal
                && !string.IsNullOrEmpty(terminal.Output))
            {
                IReadOnlyList<IReadOnlyList<AnsiTextSpan>> lines =
                    AnsiLineRules.ParseLines(terminal.Output!);
                // 与 TerminalBlock 一样：末尾换行是终止符，不是额外一行空输出。
                if (lines.Count > 1 && lines[^1].Count == 0) lines = lines.Take(lines.Count - 1).ToArray();
                return lines.Select((spans, index) => new DesktopVisualRow(
                    timelineIndex,
                    row.Sequence,
                    row.Kind,
                    DesktopVisualRowKind.Result,
                    string.Concat(spans.Select(span => span.Text)),
                    CodeBlock: null,
                    AnsiSpans: spans,
                    CopyText: terminal.Output)).ToArray();
            }
            return [FromTimeline(row, timelineIndex)];
        }

        var source = StreamSource(row.Text);
        if (source is null || source.Length == 0)
        {
            return [new DesktopVisualRow(timelineIndex, row.Sequence, row.Kind, DesktopVisualRowKind.Stream, StreamPrefix)];
        }

        var blocks = MarkdownSourceRules.ParseBlocks(source, arm);
        var visuals = new List<DesktopVisualRow>();
        foreach (var block in blocks)
        {
            var node = block.Node;
            var text = node.Type switch
            {
                "thematicBreak" => "───",
                "math" => node.Value ?? string.Empty,
                _ => MarkdownPlainTextProjection.BlockText(node),
            };
            CodeBlockProjection? codeBlock = null;
            IReadOnlyList<IReadOnlyList<HighlightSpan>>? highlightLines = null;
            CodeToolbarView? toolbar = null;
            string? copyText = null;
            if (node.Type == "code")
            {
                var code = node.Value ?? string.Empty;
                codeBlock = CodeBlockRules.Project(code, node.Alt, lineNumbers: true, showHeader: false);
                text = codeBlock.TrimmedCode;
                copyText = codeBlock.TrimmedCode;
                if (streamingSession is not null)
                {
                    highlightLines = streamingSession.Update(text, node.Alt)
                        ?? CodeHighlightRules.ProjectLines(
                            text,
                            node.Alt,
                            tokenizer ?? PlainCodeHighlightTokenizer.Instance);
                }
                else
                {
                    highlightLines = CodeHighlightRules.ProjectLines(
                        text,
                        node.Alt,
                        tokenizer ?? PlainCodeHighlightTokenizer.Instance);
                }
                toolbar = CodeToolbarRules.Project(
                    node.Alt,
                    CodeLabel,
                    title: null,
                    status: null,
                    WrapLabel,
                    UnwrapLabel,
                    CopyLabel,
                    CopiedLabel,
                    wrapped: true,
                    copied: false,
                    onWrap: static () => { },
                    onCopy: static () => { });
            }

            IReadOnlyList<MarkdownInlineRun>? inlineRuns = null;
            if (node.Type is "heading" or "paragraph")
            {
                var runs = MarkdownInlineRunRules.Project(node).ToArray();
                if (runs.Length > 0)
                {
                    if (visuals.Count == 0)
                        runs[0] = runs[0] with { Text = StreamPrefix + runs[0].Text };
                    inlineRuns = runs;
                    text = string.Concat(runs.Select(run => run.Text));
                }
            }

            if (text.Length == 0) continue;
            if (node.Type == "math" && visuals.Count == 0)
                text = StreamPrefix + text;

            visuals.Add(new DesktopVisualRow(
                timelineIndex,
                row.Sequence,
                row.Kind,
                VisualKindOf(node.Type),
                text,
                CodeBlock: codeBlock,
                CopyText: copyText,
                InlineRuns: inlineRuns,
                HighlightLines: highlightLines,
                Toolbar: toolbar));
        }

        if (visuals.Count == 0)
        {
            visuals.Add(new DesktopVisualRow(
                timelineIndex, row.Sequence, row.Kind, DesktopVisualRowKind.Stream, StreamPrefix));
        }

        return visuals;
    }

    /// <summary>投影整条时间线。</summary>
    public static IReadOnlyList<DesktopVisualRow> Project(
        IReadOnlyList<DesktopTimelineRow> rows,
        MarkdownParseArm arm = MarkdownParseArm.Settled,
        ICodeHighlightTokenizer? tokenizer = null,
        StreamingHighlightSession? streamingSession = null)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var visuals = new List<DesktopVisualRow>();
        for (var index = 0; index < rows.Count; index += 1)
        {
            visuals.AddRange(Project(rows[index], index, arm, tokenizer, streamingSession));
        }

        return visuals;
    }

    private static DesktopVisualRow WebSearchVisual(
        DesktopTimelineRow row,
        int timelineIndex,
        ToolResultView.WebSearchCard card)
    {
        var view = WebBlockRules.ProjectSearch(card.Answer, card.Sources.Count, card.Truncated);
        var lines = new List<string>();
        if (view.AnswerVisible) lines.Add(card.Answer!);
        if (view.Empty) lines.Add("未找到结果");
        if (view.SourcesVisible)
        {
            for (var index = 0; index < card.Sources.Count; index += 1)
            {
                var source = card.Sources[index];
                lines.Add($"{WebBlockRules.SourceOrdinal(index)}. {WebLinkRules.LinkLabel(source.Url, source.Title)}");
                if (WebBlockRules.SnippetVisible(source.Snippet)) lines.Add(source.Snippet!);
                if (WebBlockRules.PublishedVisible(source.PublishedAt)) lines.Add(source.PublishedAt!);
            }
        }
        if (view.TruncatedVisible) lines.Add("来源已截断");
        return new DesktopVisualRow(
            timelineIndex,
            row.Sequence,
            row.Kind,
            DesktopVisualRowKind.Web,
            string.Join('\n', lines));
    }

    private static DesktopVisualRow WebFetchVisual(
        DesktopTimelineRow row,
        int timelineIndex,
        ToolResultView.WebFetchCard card)
    {
        var view = WebBlockRules.ProjectFetch("HTTP", card.StatusCode, card.Truncated);
        var lines = new List<string> { WebLinkRules.LinkLabel(card.Url, null), view.StatusText };
        if (view.TruncatedVisible) lines.Add("内容已截断");
        return new DesktopVisualRow(
            timelineIndex,
            row.Sequence,
            row.Kind,
            DesktopVisualRowKind.Web,
            string.Join('\n', lines));
    }

    private const int DiffMaxLines = 16;

    private static DesktopVisualRow DiffVisual(
        DesktopTimelineRow row,
        int timelineIndex,
        ToolResultView.DiffCard card)
    {
        var rows = new List<DiffBlockRow>();
        var added = 0;
        var removed = 0;
        string? previousPath = null;
        foreach (var file in card.Diffs)
        {
            rows.Add(new DiffBlockRow(DiffBlockRules.HeaderKind(file.Path, previousPath), file.Path));
            previousPath = file.Path;
            var comparison = WorkspaceTextComparisonRules.Compare(file.OldText, file.NewText, 500);
            added += comparison.Added;
            removed += comparison.Deleted;
            for (var hunkIndex = 0; hunkIndex < comparison.Hunks.Count; hunkIndex += 1)
            {
                if (hunkIndex > 0) rows.Add(new DiffBlockRow(DiffRowKind.Gap, "⋯"));
                foreach (var line in comparison.Hunks[hunkIndex].Lines)
                {
                    var kind = DiffBlockRules.ClassifyLine(line);
                    rows.Add(new DiffBlockRow(kind, DiffBlockRules.RowText(line)));
                }
            }
        }

        var hidden = DiffBlockRules.Hidden(rows.Count, DiffMaxLines);
        var capped = DiffBlockRules.Capped(hidden, expanded: false);
        var visible = new List<string> { $"+{added} -{removed}" };
        if (capped)
        {
            visible.AddRange(rows.Take(DiffBlockRules.HeadLines(DiffMaxLines)).Select(DiffRowText));
            visible.Add($"… 隐藏 {hidden} 行");
            visible.AddRange(rows.Skip(rows.Count - DiffBlockRules.TailLines(DiffMaxLines)).Select(DiffRowText));
        }
        else
        {
            visible.AddRange(rows.Select(DiffRowText));
        }

        return new DesktopVisualRow(
            timelineIndex,
            row.Sequence,
            row.Kind,
            DesktopVisualRowKind.Diff,
            string.Join('\n', visible),
            CopyText: DiffBlockRules.CopyText(rows));
    }

    private static string DiffRowText(DiffBlockRow row) =>
        DiffBlockRules.CopyPrefix(row.Kind) + row.Text;

    private const int SearchMaxLines = 16;

    private static DesktopVisualRow SearchVisual(
        DesktopTimelineRow row,
        int timelineIndex,
        SearchBlockData data,
        int total,
        bool truncated)
    {
        var allRows = SearchBlockRules.ToRows(data, new HashSet<int>());
        var visible = SearchBlockRules.VisibleSlice(allRows, SearchMaxLines, expanded: false);
        var summary = SearchBlockRules.FormatSummary(
            data,
            total,
            truncated,
            (shown, count, cut) => cut
                ? $"显示 {shown} / 共 {count} 个路径"
                : $"{shown} 个路径",
            (shown, count, files, cut) => cut
                ? $"显示 {shown} / 共 {count} 条匹配 · {files} 个文件"
                : $"{shown} 条匹配 · {files} 个文件");

        var lines = new List<string> { summary };
        lines.AddRange(visible.Head.Select(SearchRowText));
        if (visible.Capped) lines.Add($"… 隐藏 {visible.Hidden} 行");
        if (visible.TailHeader is { } tailHeader) lines.Add(SearchRowText(tailHeader));
        lines.AddRange(visible.Tail.Select(SearchRowText));

        return new DesktopVisualRow(
            timelineIndex,
            row.Sequence,
            row.Kind,
            DesktopVisualRowKind.Search,
            string.Join('\n', lines),
            CopyText: SearchBlockRules.CopyText(data));
    }

    private static string SearchRowText(SearchRow row) => row switch
    {
        SearchPathRow path => path.Path,
        SearchFileRow file => file.Collapsed
            ? $"{file.Path}（{file.Count}，折叠）"
            : $"{file.Path}（{file.Count}）",
        SearchMatchRow match => $"{match.LineNumber}: {match.Line}",
        _ => throw new ArgumentOutOfRangeException(nameof(row)),
    };

    private static DesktopVisualRow FromTimeline(DesktopTimelineRow row, int timelineIndex) =>
        new(timelineIndex, row.Sequence, row.Kind, VisualKindOf(row.Kind), row.Text);

    private static DesktopVisualRowKind VisualKindOf(DesktopTimelineRowKind kind) => kind switch
    {
        DesktopTimelineRowKind.User => DesktopVisualRowKind.User,
        DesktopTimelineRowKind.Step => DesktopVisualRowKind.Step,
        DesktopTimelineRowKind.Stream => DesktopVisualRowKind.Stream,
        DesktopTimelineRowKind.Call => DesktopVisualRowKind.Call,
        DesktopTimelineRowKind.Result => DesktopVisualRowKind.Result,
        DesktopTimelineRowKind.Approval => DesktopVisualRowKind.Approval,
        DesktopTimelineRowKind.ApprovalResult => DesktopVisualRowKind.ApprovalResult,
        DesktopTimelineRowKind.Done => DesktopVisualRowKind.Done,
        DesktopTimelineRowKind.Canceled => DesktopVisualRowKind.Canceled,
        DesktopTimelineRowKind.Failed => DesktopVisualRowKind.Failed,
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    private static DesktopVisualRowKind VisualKindOf(string nodeType) => nodeType switch
    {
        "heading" => DesktopVisualRowKind.Heading,
        "code" => DesktopVisualRowKind.Code,
        "blockquote" => DesktopVisualRowKind.Quote,
        "list" => DesktopVisualRowKind.List,
        "thematicBreak" => DesktopVisualRowKind.Rule,
        "math" => DesktopVisualRowKind.Math,
        _ => DesktopVisualRowKind.Stream,
    };
}
