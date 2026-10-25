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
            while (!Volatile.Read(ref stop))
            {
                ctx.Provide("key-" + index.ToString(System.Globalization.CultureInfo.InvariantCulture), index);
                index++;
            }
        });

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
