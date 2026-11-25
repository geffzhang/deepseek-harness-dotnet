namespace Dsh.Cli;

using Dsh.Cordis;
using Dsh.LaunchEnvironment;

/// <summary>
/// <c>dsh</c> 的进程入口（上游 <c>apps/cli/src/bin.ts</c> 末尾的 <c>import.meta.main</c> 分支）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 这是本仓第一个真正可执行的 CLI 入口。</b> <c>Dsh.Cli</c> 的零件从 §137 起就在长
/// （<c>ProcessShutdown</c>／<c>ProfileBoot</c>／<c>RunDumpConfig</c>／<c>InstallAnchorSource</c>），
/// 但此前 <c>src</c> 全仓只有 <c>Dsh.Corpus</c> 一个 <c>Main</c> —— 那是语料工具，不是产品入口。
/// </para>
/// <para>
/// <b>⚠️ 进程入口本身不含逻辑。</b> 它只做三件事：修掉 stdout 的 UTF-8 BOM、
/// 造一份进程层环境快照、把 argv 交给 <see cref="DshCli.RunAsync"/> 并把返回值交给进程。
/// 判据全部打在 <see cref="DshCli.RunAsync"/> 上（可注入接缝），
/// 若在这里写判定，就没有一条判据能跑到一个真 <c>Main</c>。
/// </para>
/// <para>
/// <b>⚠️ BOM 必须在任何输出之前关掉。</b> <c>dsh --dump-config</c> 的全部契约就是那份 YAML 的字节；
/// 一个 UTF-8 BOM 会让对拍从第一个字节就失败，而且是很 late 才发现的那种。
/// </para>
/// </remarks>
public static class Program
{
    /// <summary>进程入口。</summary>
    /// <param name="args">Node 二进制与脚本名之后的参数。</param>
    /// <returns><see cref="DshCli.RunAsync"/> 给出的退出码。</returns>
    public static async Task<int> Main(string[] args)
    {
        ConsoleEncoding.Apply();

        // ⚠️ 环境快照只取进程层：与 InstallAnchorSource 同一个理由（.env 谁都能写，
        //    不该让它决定"这次启动属于哪份 dsh 安装"）。真正分层加载属于 profile 启动那一片。
        var ctx = new Context();
        try
        {
            var environment = LaunchEnvironment.Of(ctx);
            return await DshCli.RunAsync(
                args,
                new DshCliOptions(RuntimeVersion, environment)).ConfigureAwait(false);
        }
        finally
        {
            await ctx.Fiber.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>本仓对上游 <c>getDshRuntimeVersion()</c> 的固定取值。</summary>
    /// <remarks>
    /// 与 <c>Dsh.Sdk</c> 握手返回的 <c>serverInfo.version</c> 同一个字面量 ——
    /// 两个地方报出不同版本会让客户端以为自己在跟另一份运行时说话。
    /// </remarks>
    private const string RuntimeVersion = "0.0.1";
}
