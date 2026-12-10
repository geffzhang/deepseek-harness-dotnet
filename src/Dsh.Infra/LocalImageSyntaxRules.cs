namespace Dsh.Infra;

using System.Text.RegularExpressions;

/// <summary>裸空格本地图片段落的识别结果；alt 与 url 都是上游原文。</summary>
public sealed record LocalImageEntry(string Alt, string Url);

/// <summary>
/// 独立的、未转义的图片段落识别；树遍历与渲染由宿主负责。
/// 只提升「本地路径 + 含空格 + 已知图片类别」这一种情形。
/// </summary>
public static partial class LocalImageSyntaxRules
{
    /// <summary>与上游 recoverLocalImages 逐字一致：绝对/相对/盘符本地路径，禁括号与引号。</summary>
    private const string Pattern = @"^!\[([^\]\n]*)\]\(((?:\/(?!\/)|\.{1,2}\/|[a-z]:[\\/])[^\n<>()[\]""']+\.[a-z\d]+)\)$";

    [GeneratedRegex(Pattern, RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex ImageParagraph();

    /// <summary>上游 image 类别；判据逐项钉，不把 pdf / 视频 / 代码混进来。</summary>
    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        "png", "jpg", "jpeg", "gif", "svg", "webp", "avif", "bmp", "ico", "tif", "tiff", "heic", "heif",
    };

    /// <summary>
    /// 判断一个单子节点的文本是否被 recoverLocalImages 提升为图片。
    /// </summary>
    /// <param name="text">段落里唯一 text 节点的值。</param>
    /// <param name="sourceSlice">同一节点在原始 source 上的切片；不等说明是转义/合成示例，拒绝。</param>
    /// <param name="isImagePath">共享分类器的图片判定；由调用方注入，避免复制整张 FileTypeIcon 表。</param>
    public static LocalImageEntry? Recover(
        string text,
        string sourceSlice,
        Func<string, bool>? isImagePath = null)
    {
        if (!string.Equals(text, sourceSlice, StringComparison.Ordinal)) return null;

        var match = ImageParagraph().Match(text);
        if (!match.Success) return null;

        var url = match.Groups[2].Value;
        if (!url.Contains(' ', StringComparison.Ordinal)) return null;
        if (!(isImagePath ?? IsImageByExtension)(url)) return null;

        return new LocalImageEntry(match.Groups[1].Value, url);
    }

    /// <summary>默认分类只按最后一段后缀判；大小写不敏感，两种路径分隔符都认。</summary>
    public static bool IsImageByExtension(string path)
    {
        var name = path[(Math.Max(path.LastIndexOf('/'), path.LastIndexOf('\\')) + 1)..];
        var dot = name.LastIndexOf('.');
        if (dot < 0) return false;
        return ImageExtensions.Contains(name[(dot + 1)..]);
    }
}
