namespace Dsh.Boot.AppBoot;

/// <summary>Node <c>path.basename</c> 的等价物。</summary>
/// <remarks>
/// <b>不能直接用 <see cref="Path.GetFileName(string)"/>：</b> 它对**带尾部分隔符**的路径返回空串
/// （<c>GetFileName("C:/a/b/")</c> 是 <c>""</c>），而 Node 先削掉尾部分隔符再取最后一段
/// （<c>basename("C:/a/b/")</c> 是 <c>"b"</c>）。profile 目录名与 bundle 名都从这里出，
/// 差一个空串就会写出 <c>dsh-profile-</c> 这种清单。
/// </remarks>
internal static class ProfileNames
{
    /// <summary>路径的最后一段；根路径或空路径为空串。</summary>
    /// <param name="path">路径。</param>
    /// <returns>最后一段。</returns>
    internal static string BaseName(string path)
    {
        if (path.Length == 0) return string.Empty;

        var root = Path.GetPathRoot(path) ?? string.Empty;
        var trimmed = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        // 削完只剩根（`/`、`C:\`）：Node 的 basename 给空串。
        if (trimmed.Length <= root.Length) return string.Empty;

        return Path.GetFileName(trimmed);
    }
}
