namespace Dsh.Boot.AppBoot;

using Dsh.Cordis;

/// <summary>
/// 本次 profile 进程共享的包查询服务（上游
/// <c>packages/boot/app-boot/src/profile-resolution/service.ts</c> 的
/// <c>PluginPackages extends Service</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ §370 / <c>C220</c>：本仓只落「把 compose 算出的包表挂成服务」这一支。</b>
/// 上游这个服务还有 <c>packageOf</c>／<c>replace</c>／<c>refresh</c> 三个能力，
/// 它们依赖 <c>plugin.ts</c> 的运行时包加载器与 worker resolution（<c>C229</c>），
/// 本仓没有移植 ⇒ 不写空壳方法假装等价，<c>C220</c> 因此保持 <c>gap</c>。
/// 挂成服务这一半有上游的独立判据：
/// <c>profile-resolution-service.spec.ts:105</c> 的「exposes the installed one」。
/// </para>
/// <para>
/// <b><see cref="Resolution"/> 可空是上游的形状</b>：<c>PluginPackagesConfig.resolution?</c>
/// 省略时「让 Node 自己解析包」，服务本身仍然挂得上；上游同一条 spec 把
/// 「absent resolution」与「installed one」两档并排判。本仓照此不把
/// <see cref="Resolution"/> 写成必填，也不在它为空时拒绝挂载。
/// </para>
/// </remarks>
public sealed class PluginPackages
{
    /// <summary>服务名（上游 <c>super(ctx, 'pluginPackages')</c> 的字面量）。</summary>
    public const string ServiceName = "pluginPackages";

    /// <summary>挂载进来的完整包表；<see langword="null"/> 表示没装运行时解析。</summary>
    public ProfileRuntimeResolution? Resolution { get; }

    /// <summary>按名字把自己挂进宿主上下文。</summary>
    /// <param name="ctx">宿主上下文。</param>
    /// <param name="resolution">compose 阶段算好的包表；可为 <see langword="null"/>。</param>
    /// <exception cref="ArgumentNullException"><paramref name="ctx"/> 为 <see langword="null"/>。</exception>
    public PluginPackages(Context ctx, ProfileRuntimeResolution? resolution)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        Resolution = resolution;
        ctx.Provide(ServiceName, this);
    }
}
