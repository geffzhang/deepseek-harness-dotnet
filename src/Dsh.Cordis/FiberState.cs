namespace Dsh.Cordis;

/// <summary>插件运行时（fiber）的生命周期状态。</summary>
/// <remarks>
/// <para>
/// <b>数值与上游逐位一致</b>（<c>PENDING=0</c> … <c>UNLOADING=5</c>）。看起来无所谓，
/// 但状态值会进 <c>internal/status</c> 事件、会出现在日志与诊断里；
/// 一旦有人按数值比较或落盘，顺序就不是实现细节了。抄过来比将来对齐便宜。
/// </para>
/// <para>
/// 六个状态的含义：<see cref="Pending"/> 等依赖就绪；<see cref="Loading"/> 插件体正在跑；
/// <see cref="Active"/> 已加载并提供服务；<see cref="Failed"/> 插件体或配置抛了；
/// <see cref="Disposed"/> 已移除且不可再启动；<see cref="Unloading"/> 正在跑清理。
/// </para>
/// </remarks>
public enum FiberState
{
    /// <summary>等待必需服务就绪。</summary>
    Pending = 0,

    /// <summary>插件体正在执行。</summary>
    Loading = 1,

    /// <summary>已加载，正在提供服务。</summary>
    Active = 2,

    /// <summary>插件体或配置校验失败。</summary>
    Failed = 3,

    /// <summary>已销毁，不能再启动。</summary>
    Disposed = 4,

    /// <summary>正在执行清理。</summary>
    Unloading = 5,
}
