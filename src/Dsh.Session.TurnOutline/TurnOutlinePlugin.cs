namespace Dsh.Session.TurnOutline;

using Dsh.Cordis;
using Dsh.Session.Projection;

/// <summary>
/// <c>session-turn-outline</c> 的 cordis 插件（上游 <c>src/index.ts</c>：
/// <c>name = 'session-turn-outline'</c>、<c>inject = ['sessionProjections']</c>、<c>apply</c> 只登记单元）。
/// </summary>
/// <remarks>
/// <para>
/// <b>注册是一次挂在插件自己 fiber 上的 effect。</b> 卸载插件（HMR）时键跟着从快照里消失，
/// 客户端不会继续读到一个"能力已经不存在"的值（<c>C233</c> 的同款理由；漏掉 caller 这一格
/// 时 <see cref="SessionProjectionRegistry.Register"/> 会挂到注册表自己的 fiber 上、键永远留着）。
/// </para>
/// <para>
/// <b>没有 <c>sessionProjections</c> 时 fiber 停在 pending。</b> 上游 <c>inject</c> 的语义：
/// 注册表是插件存在的全部理由，本仓用插件声明的注入表表达同一件事。
/// </para>
/// <para>
/// <b>形状差（上游 <c>loader-composition.spec.ts</c>）</b>：上游那条"函数插件没有默认导出、
/// Loader 不丢命名空间"的判据是 TS 模块系统的事，本仓没有对应的导出面。
/// </para>
/// </remarks>
public static class TurnOutlinePlugin
{
    /// <summary>插件名（上游 <c>name: 'session-turn-outline'</c>）。</summary>
    public const string PluginName = "session-turn-outline";

    /// <summary>注册表缺席时的加载期拒绝文案（防御性；注入了注册表的 fiber 不会走到）。</summary>
    public const string MissingProjectionsMessage =
        "session-turn-outline requires the sessionProjections service; load SessionProjectionRegistry first";

    /// <summary>作为 cordis 插件加载：把 <c>turnOutline</c> 单元注册到 <c>sessionProjections</c>。</summary>
    public static readonly Plugin Plugin = new(
        static (ctx, _) =>
        {
            var projections = ctx.Get<SessionProjectionRegistry>(SessionProjectionRegistry.ServiceName)
                ?? throw new InvalidOperationException(MissingProjectionsMessage);

            _ = projections.Register(TurnOutlineProjectionUnit.Instance, ctx);
            return Effect.None.Instance;
        },
        PluginName,
        new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            [SessionProjectionRegistry.ServiceName] = null,
        });
}
