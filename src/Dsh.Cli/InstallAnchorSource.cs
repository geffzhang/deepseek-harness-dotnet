namespace Dsh.Cli;

using Dsh.LaunchEnvironment;

/// <summary>
/// 宿主**显式**给出的安装锚点（<c>C193</c> 路径②：把锚点变成配置，而不是推断）。
/// </summary>
/// <remarks>
/// <para>
/// <b>上游那个常量为什么不能直接照抄。</b> 上游写
/// <c>INSTALL_ANCHOR = fileURLToPath(new URL('../package.json', import.meta.url))</c>：
/// 它可靠是因为发行物里 <c>apps/cli/{src,lib}/profile-boot.js</c> 与
/// <c>apps/cli/package.json</c> 的相对位置是**打包布局的一部分**。.NET 侧既没有
/// <c>import.meta.url</c>，也没有定下来的发布布局；用程序集基目录往上退两级是猜，
/// 而这个值决定 bundle 从哪份安装里解析 —— 猜错的表现是
/// 「插件全部跳过」，不是报错。C193 的两条路里，用户选的是②「由宿主显式传入」，
/// 所以这里**一个字符都不推断**：只从启动参数表与进程环境里取现成的值。
/// </para>
/// <para>
/// <b>只认进程层，和遥测开关同一个理由。</b> <c>DSH_INSTALL_ANCHOR</c> 决定的是
/// 「这次启动属于哪份 dsh 安装」，项目目录里的 <c>.env</c> 谁都能写。若用
/// <see cref="LaunchEnvironmentSnapshot.Get(string)"/>，一个仓库里的文件就能把
/// 所有人的插件解析到另一份安装去，而且不报任何错。所以走
/// <c>GetFrom(..., [Process])</c> 并把层钉成 <see cref="LaunchEnvironmentSource.Process"/>，
/// 而不是会看见文件层的 <c>Get(...)</c>。
/// </para>
/// <para>
/// <b>原样返回，不归一、不补全、不查存在。</b> 这里不调 <c>Path.GetFullPath</c>、
/// 不拼文件名、也不碰程序集基目录。路径好坏由下游的
/// <c>ProfileLoader</c>／<c>ProfileResolution</c> 如实报告；在这一层「帮它猜一个」
/// 会把「宿主传错了」悄悄变成「解析到了另一个目录」。
/// </para>
/// <para>
/// <b><c>--install-anchor</c> 的 argv 解析不在这里。</b> 启动器把那个旗标读出来之后
/// 填进 <see cref="RunProfileOptions.InstallAnchor"/>，本类型是它之后的那一道收口：
/// 参数优先、进程环境变量次之、两者都没有就 fail-loud。B4 的 <c>apps/cli</c> 宿主层
/// （上游 <c>bin.ts</c> 的对应物）尚未移植，旗标解析留给那一层；本片不写空壳假装接上。
/// </para>
/// </remarks>
public static class InstallAnchorSource
{
    /// <summary>宿主旗标名（诊断文案与未来 B4 参数解析共用这一个字面量）。</summary>
    public const string FlagName = "--install-anchor";

    /// <summary>进程环境变量名；<c>.env</c> 文件层不给这个值。</summary>
    public const string VariableName = "DSH_INSTALL_ANCHOR";

    /// <summary>两个显式来源都没给时给用户看的那一句（含两个来源、并说明不推断）。</summary>
    public const string MissingMessage =
        "dsh: install anchor is required; pass --install-anchor <path> or set DSH_INSTALL_ANCHOR; "
        + "it is never inferred from the executable directory";

    private static readonly LaunchEnvironmentSource[] ProcessOnly = [LaunchEnvironmentSource.Process];

    /// <summary>取本次启动的安装锚点：显式参数优先，其次进程层环境变量。</summary>
    /// <param name="fromHost">宿主解析出来的旗标值；可为空。</param>
    /// <param name="environment">这次启动冻结的环境快照。</param>
    /// <returns>宿主原样给出的那个路径。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="environment"/> 为空。</exception>
    /// <exception cref="InvalidOperationException">两个来源都没给、或给的是空白。</exception>
    public static string Resolve(string? fromHost, LaunchEnvironmentSnapshot environment)
    {
        ArgumentNullException.ThrowIfNull(environment);

        if (!string.IsNullOrWhiteSpace(fromHost))
        {
            return fromHost;
        }

        if (environment.GetFrom(VariableName, ProcessOnly) is { } entry
            && !string.IsNullOrWhiteSpace(entry.Value))
        {
            return entry.Value;
        }

        throw new InvalidOperationException(MissingMessage);
    }
}
