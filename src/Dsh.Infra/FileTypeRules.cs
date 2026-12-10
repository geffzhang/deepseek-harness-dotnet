namespace Dsh.Infra;

/// <summary>
/// 上游 FileTypeIcon 的路径扩展名与传统文件总分类纯规则。
/// 不含 React 渲染、SVG 字形与 CSS 颜色。
/// </summary>
public static class FileTypeRules
{
    private static readonly Dictionary<string, string> NameTypes = new(StringComparer.Ordinal)
    {
        ["changelog"] = "markdown",
        ["contributing"] = "markdown",
        ["readme"] = "markdown",
    };

    private static readonly Dictionary<string, string> ExtensionTypes = new(StringComparer.Ordinal)
    {
        ["scss"] = "code",
        ["sass"] = "code",
        ["less"] = "code",
        ["vue"] = "code",
        ["svelte"] = "code",
        ["astro"] = "code",
        ["bat"] = "code",
        ["cmd"] = "code",
        ["csv"] = "excel",
        ["tsv"] = "excel",
        ["html"] = "html",
        ["htm"] = "html",
        ["png"] = "image",
        ["jpg"] = "image",
        ["jpeg"] = "image",
        ["gif"] = "image",
        ["svg"] = "image",
        ["webp"] = "image",
        ["avif"] = "image",
        ["bmp"] = "image",
        ["ico"] = "image",
        ["tif"] = "image",
        ["tiff"] = "image",
        ["heic"] = "image",
        ["heif"] = "image",
        ["md"] = "markdown",
        ["mdx"] = "markdown",
        ["markdown"] = "markdown",
        ["pdf"] = "pdf",
        ["ppt"] = "ppt",
        ["pptx"] = "ppt",
        ["key"] = "ppt",
        ["mp4"] = "video",
        ["mov"] = "video",
        ["m4v"] = "video",
        ["webm"] = "video",
        ["mkv"] = "video",
        ["avi"] = "video",
        ["mpg"] = "video",
        ["mpeg"] = "video",
        ["doc"] = "word",
        ["docx"] = "word",
        ["rtf"] = "word",
        ["odt"] = "word",
        ["pages"] = "word",
        ["xls"] = "excel",
        ["xlsx"] = "excel",
        ["xlsm"] = "excel",
        ["xlsb"] = "excel",
        ["xlt"] = "excel",
        ["xltx"] = "excel",
        ["xltm"] = "excel",
        ["ods"] = "excel",
        ["ots"] = "excel",
        ["fods"] = "excel",
        ["numbers"] = "excel",
    };

    /// <summary>取 basename 最后一个点之后的字符，保留原大小写；无点或尾点返回空串。</summary>
    public static string FileExtension(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var name = Basename(path);
        var dot = name.LastIndexOf('.');
        return dot < 0 ? string.Empty : name[(dot + 1)..];
    }

    /// <summary>
    /// 先走代码文件分类，再走精确名与扩展名的传统分类，未知落 other。
    /// </summary>
    public static string ClassifyFileType(string path, IReadOnlyDictionary<string, string?>? projectFiles = null)
    {
        ArgumentNullException.ThrowIfNull(path);
        var name = Basename(path).ToLowerInvariant();
        var extension = FileExtension(name).ToLowerInvariant();
        return CodeFileTypes.Classify(name, extension, projectFiles)
            ?? NameTypes.GetValueOrDefault(name)
            ?? ExtensionTypes.GetValueOrDefault(extension)
            ?? "other";
    }

    private static string Basename(string path)
    {
        var cut = Math.Max(path.LastIndexOf('/'), path.LastIndexOf('\\')) + 1;
        return path[cut..];
    }
}
