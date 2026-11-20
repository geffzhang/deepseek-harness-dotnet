namespace Dsh.Tools;

/// <summary>
/// 私有 runner 入口的三形态解析（上游 <c>subprocess-local/src/runner-launch.ts</c> 的
/// <c>spawnRunnerInvocation</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 本片落<strong>分支选择</strong>，值由调用方提供。</b> 上游要
/// <c>process.execPath</c> 与 <c>import.meta.resolve(...)</c>——那是 Node 运行时与模块解析器。
/// 本仓实测过两条路都不通：<c>Microsoft.JavaScript.LibNode</c> 只给 C++ <c>node::Start</c>
/// （零 unsafe 下 P/Invoke 不可行）；<c>Microsoft.JavaScript.NodeApi</c> 能跑起嵌入 Node，
/// 但 <c>process.execPath</c> 返回的是 <strong><c>dotnet.exe</c></strong>（宿主进程），
/// 拿它去 spawn 起的是另一个 .NET 进程而不是 Node——**语义层面不可用**。
/// </para>
/// <para>
/// <b>所以四个事实都由装配层提供。</b> <see cref="RunnerEntryFacts"/> 里的
/// <c>ExecPath</c>／<c>SelfEntry</c>／<c>BuiltEntry</c>／<c>TsxEntry</c> 是「这台机器上这些
/// 东西在哪」，只有部署环境答得出（它知道自己装了什么）。本类只答「给定这些事实，该用哪一支、
/// 产物什么形状」——那是纯逻辑，与运行时无关。
/// </para>
/// <para>
/// <b>⚠️ 一处必须忠实的不对称。</b> 构建产物那一支走
/// <c>fileURLToPath(import.meta.resolve(...))</c>（换成路径）；而源码那一支的 <c>tsx/esm</c>
/// 只做 <c>import.meta.resolve(...)</c>、<strong>不转路径</strong>——它保持 file URL 交给
/// <c>--import</c>（Node 的 <c>--import</c> 接受 URL，也接受路径，但上游传的是 URL）。
/// 两边「看着该一样」，实际不一样；把它俩统一会导致 <c>--import</c> 收到一个 Windows 路径
/// 而 Node 在 ESM loader 里按 URL 解析它。
/// </para>
/// </remarks>
public static class RunnerInvocationResolution
{
    /// <summary>源码形态要用的 Node 参数（<c>--import</c> 装载 tsx 的 ESM 钩子）。</summary>
    public const string ImportFlag = "--import";

    /// <summary>
    /// 选出生效的那一支并造出调用。
    /// </summary>
    /// <param name="facts">四条运行时事实。</param>
    /// <returns>可执行文件 ＋ 参数。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="facts"/> 为 <see langword="null"/>。</exception>
    public static RunnerInvocation Resolve(RunnerEntryFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);

        // ① 打包形态：libnode／单文件打包时进程里有个 `pkg` 标记，
        //    那时 runner 核心已经在可执行文件里，不再需要单独入口。
        if (facts.Packaged)
        {
            return new RunnerInvocation(facts.ExecPath, []);
        }

        // ② 构建产物形态：当前模块不是 .ts（是编出来的 .js）⇒ 用同包导出的 runner 子路径。
        if (!facts.SelfEntryIsTypeScript)
        {
            return new RunnerInvocation(facts.ExecPath, [facts.BuiltEntry]);
        }

        // ③ 源码形态：先让 Node 用 tsx 的 ESM 钩子，再跑 bin.ts。
        //    ⚠️ TsxEntry 保持 file URL（上游没有对它做 fileURLToPath）。
        return new RunnerInvocation(
            facts.ExecPath,
            [ImportFlag, facts.TsxEntry, facts.SelfEntry]);
    }
}

/// <summary>
/// 解析 runner 入口所需的四条事实（上游从 <c>process</c>／<c>import.meta</c> 现读，本仓由装配层给）。
/// </summary>
/// <param name="ExecPath">Node 解释器的可执行文件路径（上游 <c>process.execPath</c>）。</param>
/// <param name="Packaged">是否处在单文件打包形态（上游 <c>'pkg' in process</c>）。</param>
/// <param name="SelfEntryIsTypeScript">当前模块入口是不是 <c>.ts</c>（上游 <c>extname(fileURLToPath(import.meta.url)) === '.ts'</c> 的反面判断源）。</param>
/// <param name="SelfEntry">源码形态的 bin 入口路径（上游 <c>fileURLToPath(new URL('./bin.ts', import.meta.url))</c> 的结果，已是路径）。</param>
/// <param name="BuiltEntry">构建产物形态的 runner 入口路径（上游 <c>fileURLToPath(import.meta.resolve(...))</c> 的结果，已是路径）。</param>
/// <param name="TsxEntry">tsx 的 ESM 入口（上游 <c>import.meta.resolve('tsx/esm')</c> 的结果，**保持 file URL**）。</param>
public sealed record RunnerEntryFacts(
    string ExecPath,
    bool Packaged,
    bool SelfEntryIsTypeScript,
    string SelfEntry,
    string BuiltEntry,
    string TsxEntry);
