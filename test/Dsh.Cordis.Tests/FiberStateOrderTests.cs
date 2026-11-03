namespace Dsh.Cordis.Tests;

using Dsh.Cordis;

/// <summary>
/// 中途态必须先写下去，迁移体才许动手（§228，`C337`）。
/// </summary>
/// <remarks>
/// <para>
/// 起迁移的四处（`SetEpoch`、`ReloadAsync` 的收尾、`UnloadAsync` 的收尾、`TeardownAsync` 的显式卸载）
/// 旧写法是 <c>Inertia = XxxAsync(); return Loading;</c>：迁移体的第一次 <c>await Task.Yield()</c>
/// 只把方法体推到线程池，**不保证它晚于外层的两次写**。池子里有闲置线程时，迁移体会整段跑完
/// （收尾把 `Active`／`Failed` 写下去），外层的 `State = Loading` 随后才落地 ⇒ **终态被盖回中途态**。
/// </para>
/// <para>
/// 现场（§228 基线）：`Dsh.Cordis.Tests` 连跑 **20 次红 1 次**，红的正是
/// <c>FiberEffectTests.Fiber_WhenPluginBodyThrows_ShouldEndInFailedStateAndSurfaceTheError</c>
/// （期望 `Failed`、实际 `Unloading`）。单次操作撞上的概率很低，所以这一条把同一个动作重复
/// 400 遍：**每一遍都检查日志里的先后顺序**，撞上就是一条 `[FAIL]`。
/// </para>
/// <para>
/// 判的是"**事件在日志里的位置**"，不是最终状态：上游那条只在撞上时才红，而顺序判据钉的是
/// "中途态先于插件体"这个**因果**——它才是这次修复真正建立的东西。
/// </para>
/// </remarks>
public sealed class FiberStateOrderTests
{
    private const int Rounds = 400;

    [Fact]
    public async Task TheMidStateIsWrittenBeforeThePluginBodyRuns()
    {
        var ctx = new Context();
        var log = new List<string>();
        var gate = new object();

        _ = ctx.On("internal/status", args =>
        {
            var fiber = (Fiber)args[0]!;
            if (fiber.Runtime is null
                || !string.Equals(fiber.Runtime.Name, "ordered", StringComparison.Ordinal))
            {
                return null;
            }

            lock (gate)
            {
                log.Add("status:" + fiber.State);
            }

            return null;
        });

        var plugin = new Plugin(
            (_, _) =>
            {
                lock (gate)
                {
                    log.Add("body");
                }

                return Effect.None.Instance;
            },
            name: "ordered");

        for (var round = 0; round < Rounds; round++)
        {
            lock (gate)
            {
                log.Clear();
            }

            var fiber = ctx.Plugin(plugin);
            await fiber.AwaitAsync();

            // **必须拍快照再断**：状态事件可能来自别的线程（上一轮的收尾、`internal/status` 的
            // 观察者），直接在 `List` 上 `IndexOf`/枚举会撞 `Collection was modified`
            // ——本仓第二次踩这个坑（§225 的 `echoCalls` 是第一次）。
            List<string> snapshot;
            lock (gate)
            {
                snapshot = [.. log];
            }

            // 先确认这一遍真的走完了那条路，否则"顺序对"可能只是"什么都没发生"。
            Assert.Contains("body", snapshot);
            Assert.Contains("status:" + FiberState.Loading, snapshot);

            var mid = snapshot.IndexOf("status:" + FiberState.Loading);
            var body = snapshot.IndexOf("body");
            Assert.True(
                mid < body,
                $"第 {round} 轮：插件体先于中途态落地 ⇒ 终态会被盖回中途态。日志：{string.Join(' ', snapshot)}");
        }
    }
}
