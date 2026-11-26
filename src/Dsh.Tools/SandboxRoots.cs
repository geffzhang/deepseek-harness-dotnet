namespace Dsh.Tools;

using Dsh.Sandbox;

/// <summary>
/// 沙箱可写根的**转发壳**（上游 <c>sandbox/src/roots.ts</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>规则本体住在 L4 的 <see cref="SandboxWritableRoots"/>。</b> §667 之前它在本类里，
/// 而 <c>Dsh.Fs.Sandbox</c>（文件栅栏）在本层**之下**——它引不到这里，于是 §665 顺手抄了一份，
/// 两条规则各推一遍。"<c>workspace-write</c> ＝ 工作区根 ＋ 平台临时区"这句话只能有一个家：
/// 抄出来的第二份一旦漂移，就会出现"文件栅栏允许写 <c>/tmp</c> 而进程沙箱不允许"这类
/// 不对称，而它只在跨两个子系统时才显形。
/// </para>
/// <para>
/// <b>留着这个壳，是为了不动调用点与判据。</b> 它们测的是语义（模式、规范化、去重），
/// 不是"实现在哪个命名空间"；换壳不换语义，判据继续有效。
/// </para>
/// </remarks>
public static class SandboxRoots
{
    /// <summary>把一条被授予的根解析成执行层真正比较的路径。</summary>
    /// <param name="path">配置里或平台报出来的根。</param>
    /// <returns>规范化后的路径；解析失败时原样返回拼写。</returns>
    public static string CanonicalPath(string path) => SandboxWritableRoots.CanonicalPath(path);

    /// <summary>算出这次策略允许写入的根（去重、已归一）。</summary>
    /// <param name="policy">这一次调用的执行策略。</param>
    /// <returns>可写根；非 <c>workspace-write</c> 模式为空。</returns>
    public static IReadOnlyList<string> WritableRoots(SandboxExecutionPolicy policy) =>
        SandboxWritableRoots.WritableRoots(policy);
}
