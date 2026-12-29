namespace Dsh.Sandbox;

using Dsh.Session;

/// <summary>
/// 沙箱**可写根**的推导（上游 <c>sandbox/src/roots.ts</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>这是「模式」到「一张允许名单」的那一步。</b> <c>workspace-write</c> 的含义就是
/// 「工作区根 ＋ 平台临时区」，而这句话只能有一个家——否则 Seatbelt 档案与进程内文件栅栏
/// 各自推一遍，「写工具写不了 <c>/tmp</c> 而 bash 能」这种不对称就会悄无声息地出现。
/// </para>
/// <para>
/// <b>为什么必须规范化。</b> 执行层真正比较的是**解析后**的路径：<c>/tmp</c> 在 darwin 上
/// 就是 <c>/private/tmp</c>，一个按字面拼写给出的授权**谁也匹配不上**。
/// </para>
/// </remarks>
public static class SandboxWritableRoots
{
    /// <summary>把一条被授予的根解析成执行层真正比较的路径。</summary>
    /// <param name="path">配置里或平台报出来的根。</param>
    /// <returns>
    /// 规范化后的路径；解析失败时退回已词法归一的绝对路径（一个不存在的根在它存在之前
    /// 匹配不了任何东西，这是保守的结果——凭空造一个后备值等于授予一条调用方从未指名的路径）。
    /// </returns>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 形状差：本仓无「跨平台 <c>realpathSync.native</c>」的等价物。</b>
    /// .NET 的 <see cref="FileInfo.ResolveLinkTarget(bool)"/> 只解一层、且对不存在的路径抛异常；
    /// Node 的 <c>realpathSync.native</c> 走的是**逐段查表**直到遇到不存在的分量为止。
    /// 本仓用 <see cref="Path.GetFullPath(string)"/>（折叠 <c>.</c>／<c>..</c>）再加一次
    /// 链接解析——判据只钉「解析失败时原样返回」，那是这条语义**唯一可跨平台观测**的那一半。
    /// </para>
    /// <para>
    /// <b>为什么失败时返回原样而不是抛。</b> 上游原话：一个缺失的根在它存在之前匹配不了任何东西，
    /// 那是保守的结果；编一个后备值会授予一条调用方从未指名的路径。
    /// </para>
    /// </remarks>
    public static string CanonicalPath(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        string full;
        try
        {
            full = Path.GetFullPath(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // 连词法归一都做不到（如非法字符）：原样返回拼写，不编后备值。
            return path;
        }

        try
        {
            // 逐层解开符号链接（ResolveLinkTarget 只解一层，所以要循环）。
            for (var depth = 0; depth < 32; depth++)
            {
                var target = new FileInfo(full).ResolveLinkTarget(returnFinalTarget: false);
                if (target is null)
                {
                    target = new DirectoryInfo(full).ResolveLinkTarget(returnFinalTarget: false);
                }

                if (target?.FullName is not { } next || string.Equals(next, full, StringComparison.Ordinal))
                {
                    break;
                }

                full = Path.GetFullPath(next);
            }

            return full;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // ⚠️ 链接解析失败（Windows 上 /tmp 解析成盘符根 \tmp 且尚不存在时常见）：
            // 退回词法归一的绝对路径而不是原始 "/tmp" 拼写——允许名单的每条根都必须是绝对路径，
            // 否则包含判定会出现「看起来相同但串不同」的假否定；不存在的根仍匹配不了任何东西。
            return full;
        }
    }

    /// <summary>
    /// 一次受限执行**可以写**的那些根——某个模式作为「规范化的、去重的允许名单」的含义。
    /// </summary>
    /// <param name="policy">要从中推导允许名单的文件影响策略。</param>
    /// <returns>规范化的可写根；<c>read-only</c> 下恰好为空。</returns>
    /// <remarks>
    /// <b><c>read-only</c> 什么都不授予；<c>workspace-write</c> 授予策略的工作区根、宿主
    /// <c>/tmp</c>、以及每用户的平台临时目录</b>（<c>tmpdir()</c>——那才是 mkstemp 一族工具
    /// 真正用的临时区；漏掉它等于拒绝了这个模式自己承诺的东西）。
    /// </remarks>
    public static IReadOnlyList<string> WritableRoots(SandboxExecutionPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);

        if (policy.Mode != SandboxMode.WorkspaceWrite)
        {
            return [];
        }

        // 去重发生在规范化**之后**（/tmp 与 os.tmpdir() 可能指向同一个地方）。
        var roots = new List<string>(3);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var candidate in new[] { policy.WorkspaceRoot, "/tmp", Path.GetTempPath() })
        {
            var canonical = CanonicalPath(candidate);
            if (seen.Add(canonical))
            {
                roots.Add(canonical);
            }
        }

        return roots;
    }
}
