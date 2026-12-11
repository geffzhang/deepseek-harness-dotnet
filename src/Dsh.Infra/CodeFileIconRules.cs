namespace Dsh.Infra;

/// <summary>CodeFileIcon 的 token 替换与结构投影；不含 SVG 资源表与 React useId。</summary>
public sealed record CodeFileIconProjection(
    string InstanceId,
    string InlineArtwork,
    int Width,
    int Height,
    string ViewBox,
    string? ClassName,
    bool AriaHidden,
    bool HasUnresolvedToken);

/// <summary>
/// 上游 CodeFileIcon 的实例 id 与 artwork token 替换纯规则。
/// 只投影 size/viewBox/aria/className、useId 冒号清洗与全局 token 替换；
/// 不复制 CODE_FILE_ARTWORK 的 SVG 内容，也不实现 React useId/DOM 插入。
/// </summary>
public static class CodeFileIconRules
{
    public const string IdToken = "__DSH_CODE_ICON_INSTANCE__";
    public const string InstanceIdPrefix = "dsh-code-icon-";
    public const int DefaultSize = 20;
    public const string ViewBox = FileTypeIconRules.CodeArtworkViewBox;

    /// <summary>把 useId 返回值中的冒号全部剔除，再加每实例前缀。</summary>
    public static string InstanceId(string rawId)
    {
        ArgumentNullException.ThrowIfNull(rawId);
        return $"{InstanceIdPrefix}{rawId.Replace(":", string.Empty)}";
    }

    /// <summary>把 artwork 里所有实例 token 替换成该实例的 id。</summary>
    public static string InlineArtwork(string artwork, string instanceId)
    {
        ArgumentNullException.ThrowIfNull(artwork);
        ArgumentNullException.ThrowIfNull(instanceId);
        return artwork.Replace(IdToken, instanceId);
    }

    /// <summary>artwork 中是否仍残留未替换的实例 token。</summary>
    public static bool HasUnresolvedToken(string artwork)
    {
        ArgumentNullException.ThrowIfNull(artwork);
        return artwork.Contains(IdToken, StringComparison.Ordinal);
    }

    /// <summary>把上游 props 与调用方提供的 artwork 投影成可判据结构。</summary>
    public static CodeFileIconProjection Project(
        string artwork,
        string rawId,
        int size = DefaultSize,
        string? className = null)
    {
        var instanceId = InstanceId(rawId);
        var inline = InlineArtwork(artwork, instanceId);
        return new CodeFileIconProjection(
            instanceId,
            inline,
            size,
            size,
            ViewBox,
            className,
            true,
            HasUnresolvedToken(inline));
    }
}
