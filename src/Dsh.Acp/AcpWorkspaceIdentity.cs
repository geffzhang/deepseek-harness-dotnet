namespace Dsh.Acp;

/// <summary>
/// <c>session/resume</c> 工作目录校验用的路径等价比较。
/// </summary>
/// <remarks>
/// <para>
/// 上游 <c>index.ts:531-540</c> 的语义是：**存在的目录按物理身份比，解析不出来时按词法比**。
/// 两边同时 <c>realpath</c>；任一失败就退回 <c>resolve</c>。这不是“先规范化字符串再说”：
/// <c>packages/..</c> 与仓库根在词法上不同却是同一个目录，反过来两个拼写相同的路径
/// 也可能经由软链接落到不同目录。
/// </para>
/// <para>
/// 真正的文件系统解析由调用方注入，本类不假装 <see cref="Path.GetFullPath"/> 是
/// <c>realpath</c>；默认词法函数只用于回退。
/// </para>
/// </remarks>
public static class AcpWorkspaceIdentity
{
    /// <summary>
    /// 比较两个工作目录是否指向同一个位置。
    /// </summary>
    /// <param name="storedCwd">日志里记下的目录；缺了就直接不相等。</param>
    /// <param name="requestedCwd">这次请求带来的目录。</param>
    /// <param name="realPath">物理路径解析；解析失败应抛异常。</param>
    /// <param name="resolve">词法解析；缺省用 <see cref="Path.GetFullPath"/>。</param>
    public static bool SameDirectory(
        string? storedCwd,
        string requestedCwd,
        Func<string, string> realPath,
        Func<string, string>? resolve = null)
    {
        ArgumentNullException.ThrowIfNull(requestedCwd);
        ArgumentNullException.ThrowIfNull(realPath);

        if (storedCwd is null)
        {
            return false;
        }

        resolve ??= Path.GetFullPath;
        try
        {
            var realStored = realPath(storedCwd);
            var realRequested = realPath(requestedCwd);
            return string.Equals(realStored, realRequested, StringComparison.Ordinal);
        }
        catch (Exception)
        {
            // 上游吞掉所有 realpath 失败，只用 resolve 的等价性兜底。
            return string.Equals(resolve(storedCwd), resolve(requestedCwd), StringComparison.Ordinal);
        }
    }
}
