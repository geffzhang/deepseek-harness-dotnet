namespace Dsh.Infra;

/// <summary>FileTypeIcon 最终选择的字形族；不含 SVG path 数据。</summary>
public enum FileGlyphKind
{
    CodeArtwork,
    Code,
    Spreadsheet,
    Folder,
    Html,
    Image,
    Markdown,
    Other,
    Pdf,
    Presentation,
    Video,
    Word,
}

/// <summary>FileTypeIcon 的路径/种类选择与结构投影。</summary>
public sealed record FileTypeIconProjection(
    string ResolvedType,
    FileGlyphKind Glyph,
    int Width,
    int Height,
    string ViewBox,
    IReadOnlyList<string> ClassTokens,
    bool HasMark,
    string? MarkTransform,
    string? FoldFill,
    bool AriaHidden);

/// <summary>
/// 上游 FileTypeIcon 的选择与结构投影纯规则。
/// 复用 FileTypeRules/CodeFileTypes 的分类结果，只落 path/kind 二选一、
/// code artwork 与传统字形分支、默认尺寸、class token、mark transform 与 muted fold；
/// 不含 React、DOM、SVG path 数据与 CSS 规则实现。
/// </summary>
public static class FileTypeIconRules
{
    public const int DefaultSize = 28;
    public const string IconClass = "icon";
    public const string TraditionalViewBox = "0 0 28 28";
    public const string CodeArtworkViewBox = "0 0 20 20";
    public const string StandardMarkTransform = "translate(14 16) scale(1.12) translate(-14 -16)";
    public const string LargeMarkTransform = "translate(14 16) scale(1.22) translate(-14 -16)";
    public const string FolderMarkTransform = "translate(14 13.0693) scale(1.12) translate(-14 -13.0693)";
    public const string DefaultFoldFill = "var(--dsw-static-neutral-00)";
    public const string MutedFoldFill = "var(--dsw-static-neutral-400)";

    /// <summary>按上游 props.path 分支：先分类路径，再投影字形结构。</summary>
    public static FileTypeIconProjection ProjectPath(
        string path,
        int size = DefaultSize,
        string? className = null,
        IReadOnlyDictionary<string, string?>? context = null)
    {
        ArgumentNullException.ThrowIfNull(path);
        return ProjectResolved(FileTypeRules.ClassifyFileType(path, context), size, className);
    }

    /// <summary>按上游 props.kind 分支：调用方已解析类型，直接投影字形结构。</summary>
    public static FileTypeIconProjection ProjectKind(
        string kind,
        int size = DefaultSize,
        string? className = null)
    {
        ArgumentNullException.ThrowIfNull(kind);
        return ProjectResolved(kind, size, className);
    }

    private static FileTypeIconProjection ProjectResolved(
        string resolvedType,
        int size,
        string? className)
    {
        var codeArtwork = CodeFileTypes.IsCodeFileType(resolvedType);
        var glyph = codeArtwork ? FileGlyphKind.CodeArtwork : TraditionalGlyph(resolvedType);
        var tokens = ClassTokens(resolvedType, className, codeArtwork);
        var hasMark = glyph is not (FileGlyphKind.CodeArtwork or FileGlyphKind.Other);
        return new FileTypeIconProjection(
            resolvedType,
            glyph,
            size,
            size,
            codeArtwork ? CodeArtworkViewBox : TraditionalViewBox,
            tokens,
            hasMark,
            hasMark ? MarkTransformFor(glyph) : null,
            FoldFillFor(glyph),
            true);
    }

    private static IReadOnlyList<string> ClassTokens(
        string resolvedType,
        string? className,
        bool codeArtwork)
    {
        var tokens = new List<string>(3);
        if (!codeArtwork)
        {
            tokens.Add(IconClass);
            tokens.Add(resolvedType);
        }

        if (!string.IsNullOrEmpty(className)) tokens.Add(className);
        return tokens;
    }

    private static FileGlyphKind TraditionalGlyph(string type) => type switch
    {
        "code" => FileGlyphKind.Code,
        "excel" => FileGlyphKind.Spreadsheet,
        "folder" => FileGlyphKind.Folder,
        "html" => FileGlyphKind.Html,
        "image" => FileGlyphKind.Image,
        "markdown" => FileGlyphKind.Markdown,
        "other" => FileGlyphKind.Other,
        "pdf" => FileGlyphKind.Pdf,
        "ppt" => FileGlyphKind.Presentation,
        "video" => FileGlyphKind.Video,
        "word" => FileGlyphKind.Word,
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "unsupported traditional file type"),
    };

    private static string? MarkTransformFor(FileGlyphKind glyph) => glyph switch
    {
        FileGlyphKind.Folder => FolderMarkTransform,
        FileGlyphKind.Html or FileGlyphKind.Image or FileGlyphKind.Video => StandardMarkTransform,
        FileGlyphKind.Markdown or FileGlyphKind.Pdf or FileGlyphKind.Presentation or FileGlyphKind.Word
            => LargeMarkTransform,
        _ => null,
    };

    private static string? FoldFillFor(FileGlyphKind glyph) => glyph switch
    {
        FileGlyphKind.CodeArtwork => null,
        FileGlyphKind.Other => MutedFoldFill,
        _ => DefaultFoldFill,
    };
}
