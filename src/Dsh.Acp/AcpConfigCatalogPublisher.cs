namespace Dsh.Acp;

using System.Text.Json.Nodes;

/// <summary>
/// 适配器拓扑变化后，按当前会话的完整配置选项发布一次
/// <c>session/update / config_option_update</c>。
/// </summary>
/// <remarks>
/// 发现过程本身就是后台工作：Notify 不等待工厂，也不把发现失败抛给调用方；
/// 单轮发现带超时，避免挂死的 provider 永久占着后台任务。
/// </remarks>
public sealed class AcpConfigCatalogPublisher(
    Func<string, Task<IReadOnlyList<AcpConfigOption>>> factory,
    Action<string, JsonObject> sink,
    TimeSpan? discoveryTimeout = null)
{
    private readonly TimeSpan _timeout = discoveryTimeout ?? TimeSpan.FromSeconds(2);

    /// <summary>触发一次后台发布；立即返回。</summary>
    public void Notify(string sessionId) => _ = PublishAsync(sessionId);

    /// <summary>执行一轮发现并发布；用于同步验收后台发布的结果。</summary>
    public async Task PublishAsync(string sessionId)
    {
        ArgumentNullException.ThrowIfNull(sessionId);
        try
        {
            using var timeout = new CancellationTokenSource(_timeout);
            var options = await factory(sessionId).WaitAsync(timeout.Token).ConfigureAwait(false);
            sink(sessionId, new JsonObject
            {
                ["sessionUpdate"] = "config_option_update",
                ["configOptions"] = AcpConfigOptionWire.ToJsonArray(options),
            });
        }
        catch (Exception)
        {
            // 拓扑发现是旁支工作：失败或超时都不能影响主流程。
        }
    }
}
