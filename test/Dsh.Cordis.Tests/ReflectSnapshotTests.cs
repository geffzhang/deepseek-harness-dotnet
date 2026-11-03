namespace Dsh.Cordis.Tests;

/// <summary>服务表的**快照**语义：拆除期遍历不会被并发注册撕裂（`C145`）。</summary>
/// <remarks>
/// <para>
/// <b>为什么判"快照"而不是判"不出错"。</b> 原缺口是"销毁期遍历服务表是竞态的"。换用
/// <c>ConcurrentDictionary</c> 之后，那个异常**在构造上不可能再发生**——也就无法用"复现"去证明它没了。
/// 能确定性判的是**它的替代保证**：<see cref="ReflectService.SnapshotStore"/> 返回一份拷贝，
/// 调用之后的注册/移除都不会改变已经拿到的那份。
/// </para>
/// <para>
/// 这条断了的地方很具体：把实现从"拷贝"改成"直接返回 <c>_store.Values</c>"，第一条立刻红。
/// </para>
/// </remarks>
public sealed class ReflectSnapshotTests
{
    [Fact]
    public void SnapshotIsACopyThatLaterWritesCannotChange()
    {
        var ctx = new Context();
        ctx.Provide("first", "1");

        var first = ctx.Reflect.SnapshotStore();
        Assert.Single(first);

        // 快照之后的写入不得渗进已取走的那份。
        ctx.Provide("second", "2");

        // **关键**：再取一次快照。若实现复用同一个列表（"活视图"），第二次调用会把第一份也改掉——
        // 我第一版只查"provide 之后第一份没变"，那查不出这种情况（provide 不碰那个列表）。
        var second = ctx.Reflect.SnapshotStore();
        Assert.Equal(2, second.Count);
        Assert.Single(first);
    }

    [Fact]
    public async Task EnumeratingWhileOtherFibersRegisterDoesNotThrow()
    {
        var ctx = new Context();
        var stop = false;
        var failure = (Exception?)null;

        var writer = Task.Run(() =>
        {
            var index = 0;

            // **写侧要有界（§228）。** 这条判据原本让写侧一直注册到 `stop` 为止，而读侧每轮都要拷一份
            // 整表：写侧吞吐与读侧进度是赛跑关系，机器一忙写侧就跑在前面，表长到几十万之后
            // 2000 轮 × 整表拷贝变成 O(n²) ⇒ **整份挂住、连汇总行都没有**（实测 24 次里挂 3 次，
            // 挂住时的托管栈就停在这里）。判的是"并发注册时遍历不炸"，与"注册多少条"无关。
            while (!Volatile.Read(ref stop) && index < 20_000)
            {
                ctx.Provide("key-" + index.ToString(System.Globalization.CultureInfo.InvariantCulture), index);
                index++;
            }
        });

        // **先等写侧真的开写（有界）。** 读侧只要 2000 轮（几十毫秒），线程池排得慢一点写侧一次都
        // 还没跑，`stop` 就已经置上了 ⇒ 表是空的、并发根本没发生，末尾那条 `Count > 0` 就红。
        // 判"并发下遍历不炸"的前提是**确实在并发**，所以这一等是判据的一部分。
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (ctx.Reflect.SnapshotStore().Count == 0)
        {
            if (DateTime.UtcNow > deadline)
            {
                Assert.Fail("写侧 5 秒内一次都没注册：这条判据的前提（并发）没有成立");
            }

            await Task.Delay(1);
        }

        try
        {
            for (var round = 0; round < 2000; round++)
            {
                // 拆除期的形态：取一份快照，然后整份走完。
                foreach (var service in ctx.Reflect.SnapshotStore())
                {
                    _ = service.Value;
                }
            }
        }
        catch (Exception error)
        {
            failure = error;
        }
        finally
        {
            Volatile.Write(ref stop, true);
            await writer;
        }

        Assert.Null(failure);
        Assert.True(ctx.Reflect.SnapshotStore().Count > 0);
    }
}
