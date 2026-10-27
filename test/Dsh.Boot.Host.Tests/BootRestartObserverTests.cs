namespace Dsh.Boot.Host.Tests;

using Dsh.Boot.AppBoot;
using Dsh.Cordis;

/// <summary>
/// 那个"接住重启任务"的回调（上游 <c>boot</c> 里那条 <c>ctx.on('internal/update', …)</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>为什么它单独有一组判据。</b> 它的活只有一件：改配置会重启 fiber，重启是个没人等的任务，
/// 失败了会静默消失——而"框架内部的失败不能静默消失"是这一层的纪律。可它在整条启动路径上
/// <b>很难造</b>（要先让某次重启真的失败），所以 <c>Boot.RestartObserver</c> 被抽成一个
/// 可以单独喂输入的委托。没有这一层，那段代码就是"写了但判不到"。
/// </para>
/// <para>
/// <b>判三种结局，不只判一种。</b> 只判"faulted 被记"的话，把 <c>OnlyOnFaulted</c> 去掉
/// （于是成功也记一条错误日志）照样绿；只判"成功不记"则反过来。
/// </para>
/// </remarks>
public sealed class BootRestartObserverTests
{
    [Fact]
    public void ReportsAFaultedRestartThroughTheLogger()
    {
        var errors = new List<LogEntry>();
        var logger = LoggerWith(errors);
        var observer = Boot.RestartObserver(logger);

        var failure = new InvalidOperationException("restart failed");
        observer([null, false, (Func<object?>)(() => Task.FromException(failure))]);

        // 记的是那个失败本身，不是 AggregateException 外壳——诊断里它要能指到出事的插件。
        Assert.Contains(
            errors,
            entry => ReferenceEquals(entry.Error, failure)
                || (entry.Error is AggregateException aggregate
                    && aggregate.InnerExceptions.Any(inner => ReferenceEquals(inner, failure))));
    }

    [Fact]
    public void SaysNothingAboutASuccessfulRestart()
    {
        var errors = new List<LogEntry>();
        var observer = Boot.RestartObserver(LoggerWith(errors));

        observer([null, false, (Func<object?>)(static () => Task.CompletedTask)]);

        Assert.Empty(errors);
    }

    [Fact]
    public void SaysNothingAboutACancelledRestart()
    {
        // ⚠️ `ContinueWith` 会把"已取消"折进 `IsCompleted`，而 `OnlyOnFaulted` 不触发它。
        // 若哪天有人把条件放宽成 `NotOnRanToCompletion`，取消也会被记成错误。
        var errors = new List<LogEntry>();
        var observer = Boot.RestartObserver(LoggerWith(errors));

        observer([null, false, (Func<object?>)Cancel]);

        Assert.Empty(errors);

        static Task Cancel()
        {
            var source = new CancellationTokenSource();
            source.Cancel();
            return Task.FromCanceled(source.Token);
        }
    }

    [Fact]
    public void LeavesTheWaterfallAlone()
    {
        // 返回 null 表示"不否决"：它只是旁观，后面 Loader 的写回钩子必须照旧跑。
        var observer = Boot.RestartObserver(LoggerWith([]));
        var called = 0;

        var result = observer([null, false, (Func<object?>)(() =>
        {
            called++;
            return Task.CompletedTask;
        })]);

        Assert.Null(result);
        Assert.Equal(1, called);
    }

    private static LoggerService LoggerWith(List<LogEntry> errors)
    {
        var logger = new Context().Logger;
        logger.AddSink(new CollectingSink(errors));
        return logger;
    }

    private sealed class CollectingSink(List<LogEntry> entries) : ILogSink
    {
        public void Write(LogEntry entry) => entries.Add(entry);
    }
}
