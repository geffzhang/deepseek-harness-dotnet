namespace Dsh.Infra;

/// <summary>Cordis FiberState 的运行时镜像（上游用跨包 const enum）。</summary>
public enum CordisFiberState
{
    Pending = 0,
    Loading = 1,
    Active = 2,
    Failed = 3,
    Disposed = 4,
    Unloading = 5,
}

/// <summary>plugin-inventory 对 Fiber 状态的完整公开投影。</summary>
public static class PluginFiberPhase
{
    /// <summary>已 disposed 的 fiber 在清单里没有 phase；其余状态逐字投影。</summary>
    public static string? Map(CordisFiberState state) => state switch
    {
        CordisFiberState.Pending => "pending",
        CordisFiberState.Loading => "loading",
        CordisFiberState.Active => "active",
        CordisFiberState.Failed => "failed",
        CordisFiberState.Disposed => null,
        CordisFiberState.Unloading => "unloading",
        _ => throw new ArgumentOutOfRangeException(nameof(state), state, "unknown Cordis fiber state"),
    };
}
