namespace Dsh.Boot.AppBoot;

using System.Collections;
using System.Globalization;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

/// <summary>失败时要接上的两条进程事件（上游 <c>FailLoudEvent</c>）。</summary>
public enum FailLoudEvent
{
    /// <summary>没有人接的异步失败（上游 <c>unhandledRejection</c>）。</summary>
    UnhandledRejection,

    /// <summary>逃出一切 <c>try</c> 的异常（上游 <c>uncaughtException</c>）。</summary>
    UncaughtException,
}

/// <summary>
/// 这个函数要碰的进程面（上游 <c>FailLoudProcess</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>做成可注入的四个动作，而不是直接读 <see cref="AppDomain"/>。</b> 上游那个接口是被测试
/// 假扮的（<c>fakeProc()</c> 记下 <c>written</c> 与 <c>exits</c>），本仓照抄这个形状：
/// 判据能问"写了几行、写了什么、退出码是几、退出发生在释放之前还是之后"，这些都只有在
/// 假扮的进程面上才看得见——真进程上是 <c>exit(1)</c> 之后什么都没有。
/// </para>
/// <para>
/// <b>*nix 与 Windows 上没有"未处理的 promise 拒绝"这个事件。</b> 最接近的是
/// <see cref="TaskScheduler.UnobservedTaskException"/>，它在**任务被终结器收走**时才触发，
/// 而不是拒绝发生的那一刻；<see cref="AppDomain.UnhandledException"/> 也明确写着"进程即将终止、
/// 不保证还能做什么"。两处载体差都登记在 <c>C195</c>，行为取向不变：两条都当致命。
/// </para>
/// <para>
/// <b>"摘掉"按委托**相等**判，不是按引用。</b> 上游 <c>off</c> 走的是 JS 的
/// <c>===</c>，而 JS 里闭包是稳定对象、同一个函数永远全等；C# 里把方法组或本地函数转成
/// 委托**每次都是新实例**，按引用判会让 <c>uninstall()</c> 静默地什么都不摘
/// （第一版就是这样：用例当场红了）。<see cref="Delegate.Equals(object?)"/> 比的是
/// "同一个方法 ＋ 同一个 target"，正是这里要的意思。
/// </para>
/// </remarks>
public sealed class FailLoudProcess
{
    /// <summary>挂上一个处理函数。</summary>
    public required Action<FailLoudEvent, Action<object?>> On { get; init; }

    /// <summary>摘掉一个处理函数（按<b>委托相等</b>判，见类型注释）。</summary>
    public required Action<FailLoudEvent, Action<object?>> Off { get; init; }

    /// <summary>往 stderr 写一段文本；调用方自己带换行。</summary>
    public required Action<string> WriteStderr { get; init; }

    /// <summary>终止进程。调用方把它当作本次运行的终点（上游 <c>process.exit</c>）。</summary>
    public required Action<int> Exit { get; init; }

    /// <summary>接真进程的那一份。</summary>
    /// <returns>每次调用都新建：摘函数要能找回自己包出来的那个委托。</returns>
    /// <remarks>
    /// <b>不做成共享单例是因为 <c>Off</c> 需要配对的包装委托。</b> <see cref="AppDomain.UnhandledException"/>
    /// 与 <see cref="TaskScheduler.UnobservedTaskException"/> 都不接受裸的 <see cref="Action{T}"/>，
    /// 得包一层 <see cref="EventHandler{TEventArgs}"/>；而"摘掉"只认那个包装后的实例。
    /// 把包装表放在一份实例的闭包里，"挂上—摘掉"就天然成对，不会串到另一次安装上。
    /// </remarks>
    public static FailLoudProcess CreateSystem()
    {
        var wrappers = new List<(Action<object?> Handler, Delegate Wrapper)>();

        return new FailLoudProcess
        {
            On = (eventName, handler) =>
            {
                switch (eventName)
                {
                    case FailLoudEvent.UncaughtException:
                    {
                        void Wrapper(object? sender, UnhandledExceptionEventArgs args) => handler(args.ExceptionObject);
                        wrappers.Add((handler, (UnhandledExceptionEventHandler)Wrapper));
                        AppDomain.CurrentDomain.UnhandledException += Wrapper;
                        break;
                    }

                    case FailLoudEvent.UnhandledRejection:
                    {
                        void Wrapper(object? sender, UnobservedTaskExceptionEventArgs args) => handler(args.Exception);
                        wrappers.Add((handler, (EventHandler<UnobservedTaskExceptionEventArgs>)Wrapper));
                        TaskScheduler.UnobservedTaskException += Wrapper;
                        break;
                    }

                    default:
                        throw new ArgumentOutOfRangeException(nameof(eventName), eventName, "unknown fail-loud event");
                }
            },

            Off = (eventName, handler) =>
            {
                var index = wrappers.FindIndex(entry => Equals(entry.Handler, handler));
                if (index < 0) return;

                var (_, wrapper) = wrappers[index];
                wrappers.RemoveAt(index);
                switch (eventName)
                {
                    case FailLoudEvent.UncaughtException:
                        AppDomain.CurrentDomain.UnhandledException -= (UnhandledExceptionEventHandler)wrapper;
                        break;

                    case FailLoudEvent.UnhandledRejection:
                        TaskScheduler.UnobservedTaskException -= (EventHandler<UnobservedTaskExceptionEventArgs>)wrapper;
                        break;

                    default:
                        throw new ArgumentOutOfRangeException(nameof(eventName), eventName, "unknown fail-loud event");
                }
            },

            WriteStderr = static text => Console.Error.Write(text),
            // 上游写 `proc.exit(1)`：这一个函数里没有别的退出码。
            Exit = static code => Environment.Exit(code),
        };
    }
}

/// <summary>
/// 把"没接住的失败"变成一行诊断 ＋ <c>exit(1)</c>（上游 <c>installFailLoud</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>它在任何一次失败之后都不把控制权还给失败的那处。</b> 只有抛出的地方知道哪些状态是完整的；
/// 一个恰好在更新到一半时抛掉的监听器（流的 <c>'data'</c> 回调、写了一半的注册表）如果被放回去继续跑，
/// 留下的是**静默错误的结果**。所以两条路都只做一件事：写一行、释放、退出。
/// </para>
/// <para>
/// <b>诊断打印在释放之前。</b> 否则一个挂住或者自己抛掉的拆除动作会把真正的原因吞掉。
/// 而处理函数在释放期间**保持挂着**——摘掉它会让第二个并发失败变成"没人接"，进程在拆到一半时被杀，
/// 那正好是这套机制要避免的局面；于是用一道闩保证"第一个失败才是被报告的那个"。
/// </para>
/// <para>
/// <b>启动审计期间那一半由 <see cref="AssembledActivationRejections"/> 承担（§366 / <c>C196</c>）。</b>
/// 上游有一张 <c>assembledActivationRejections</c> 影子表：`auditStartupEntries` 把已经折进
/// 启动诊断的拒绝按引用登记（计数，因为同一原因可被多条 entry 共用），处理函数看到就跳过，
/// 审计结束后放行。本仓 <see cref="StartupAudit.AuditAsync"/> 用一段 <c>using</c> 租约表达
/// 同一个窗口；<c>onRejection</c> 命中即返回，且**不消耗** <c>exiting</c> 闩——窗口结束后
/// 同一个原因仍要能致命。
/// ⚠️ **§366 时效标注**：旧版这里写「本仓的 <c>auditStartupEntries</c> 还没移植」
/// 「当前行为是：每一个拒绝都致命」。<see cref="StartupAudit"/> 早已落地
/// （<c>StartupAuditTests</c> 20 次执行），那两句是 §164 时点的快照、按 §337 保留作历史，
/// 上面已按实测更正。旧版坚持「不写一个总是空表的接缝」仍然对：现在的生产者是
/// <see cref="StartupAudit.AuditAsync"/> 的真实失败原因，不是一道永远为假的闸门。
/// </para>
/// </remarks>
public static class FailLoud
{
    /// <summary>
    /// 释放钩子最多等多久（上游 <c>FAIL_LOUD_RELEASE_TIMEOUT_MS</c>）。
    /// </summary>
    /// <remarks>
    /// <b>一个卡住的拆除动作只能推迟致命退出，不能取消它。</b> 上游那个定时器<b>保持引用</b>，
    /// 免得不 settle 的 disposer 让事件循环空下来、Node 于是以 0 退出——那会把一次崩溃变成一次
    /// "运行完成"。本仓的等价物是"无论如何走到 <c>Exit(1)</c>"，不依赖运行时是否会自己退出。
    /// </remarks>
    public const int ReleaseTimeoutMs = 2_000;

    /// <summary>加载期失败的诊断标签（上游注释：Web profile 的 e2e 会匹配它，别改字）。</summary>
    public const string LoadFailureLabel = "fatal load failure";

    /// <summary>未捕获异常的诊断标签。</summary>
    public const string UncaughtLabel = "fatal uncaught exception";

    /// <summary>挂上两条处理函数。</summary>
    /// <param name="binName">诊断前缀。</param>
    /// <param name="proc">要挂上去的进程面；省略则接真进程。</param>
    /// <param name="release">退出前要等一次的拆除动作（终端持有者用来把终端还回去）。</param>
    /// <returns>摘掉两条处理函数的动作。</returns>
    /// <remarks>
    /// <b>处理函数在释放期间不摘。</b> 见类型注释；摘掉是调用方（<c>uninstall</c>）的事，
    /// 而且只有它会在"失败"之外的时刻被调用。
    /// </remarks>
    public static Action Install(string binName, FailLoudProcess? proc = null, Func<Task>? release = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(binName);

        var target = proc ?? FailLoudProcess.CreateSystem();
        var exiting = 0;

        void Report(object? error, string label)
        {
            // 一次释放已经在飞的时候，后来的失败（包括拆除自己抛的）一律吞掉：
            // 既不要在真原因上面再报一个，也不要让进程在终端回来之前就死。
            if (Interlocked.Exchange(ref exiting, 1) == 1) return;

            target.WriteStderr($"{binName}: {label}: {FailLoudDiagnostic.DescribeOrAdmit(error)}\n");
            if (release is null)
            {
                target.Exit(1);
                return;
            }

            _ = ExitAfterReleaseAsync(target, release);
        }

        Action<object?> onRejection = error =>
        {
            // ⚠️ §366 / `C196`：启动审计已经把这个原因折进它自己的诊断了，
            // 再报一次就是"同一次启动失败报两遍"。按引用命中即跳过，
            // 且**不消耗 `exiting` 闩**——窗口结束后同一个原因仍要能致命。
            if (AssembledActivationRejections.Contains(error))
            {
                return;
            }

            Report(error, LoadFailureLabel);
        };

        Action<object?> onException = error => Report(error, UncaughtLabel);

        target.On(FailLoudEvent.UnhandledRejection, onRejection);
        target.On(FailLoudEvent.UncaughtException, onException);

        return () =>
        {
            target.Off(FailLoudEvent.UnhandledRejection, onRejection);
            target.Off(FailLoudEvent.UncaughtException, onException);
        };
    }

    /// <summary>等释放钩子（最多 <see cref="ReleaseTimeoutMs"/>），然后无条件退出 1。</summary>
    /// <param name="target">进程面。</param>
    /// <param name="release">释放钩子。</param>
    /// <returns>不会失败的任务。</returns>
    /// <remarks>
    /// <b>释放钩子自己的异常必须被收掉。</b> 它失败意味着"终端没还回去"，而即将发生的
    /// <c>Exit(1)</c> 才是真正的结局；让它的异常冒出去只会多一条没人看的噪声，或者（在
    /// <c>UnhandledException</c> 这一支上）把进程打死在诊断之前。
    /// </remarks>
    private static async Task ExitAfterReleaseAsync(FailLoudProcess target, Func<Task> release)
    {
        var running = RunReleaseAsync(release);
        await Task.WhenAny(running, Task.Delay(ReleaseTimeoutMs)).ConfigureAwait(false);

        // ⚠️ 超时那一支**不能再 await 它**：它恰恰是那个永远不完成的。第一版写成
        // `running = ObserveOnly(running); await running;`，等于把超时又等回去了，
        // 症状是"释放挂住 ⇒ 进程也挂住"，正好把这条机制要防的事做出来。
        if (running.IsCompleted)
            await running.ConfigureAwait(false);
        else
            ObserveOnly(running);

        target.Exit(1);
    }

    /// <summary>跑一遍释放钩子，把它抛出来的东西收成"完成"。</summary>
    /// <param name="release">释放钩子。</param>
    /// <returns>永远不会失败的任务。</returns>
    private static async Task RunReleaseAsync(Func<Task> release)
    {
        try
        {
            var task = release();
            if (task is not null) await task.ConfigureAwait(false);
        }
        catch
        {
            // 见 ExitAfterReleaseAsync 的注释：这里的失败不影响结局。
        }
    }

    /// <summary>把一个可能永远不完成的释放任务挂上"观察异常"的尾巴，不改变它的完成状态。</summary>
    /// <param name="running">原来的任务。</param>
    /// <remarks>
    /// 超时之后不再等它，但仍然要观察它的异常：否则一个稍后失败的释放任务会以
    /// <c>UnobservedTaskException</c> 的身份重新冒出来——而那个事件正被自己挂着。
    /// </remarks>
    private static void ObserveOnly(Task running)
    {
        _ = running.ContinueWith(
            static task => _ = task.Exception,
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }
}

/// <summary>
/// 把失败值写成一行诊断（上游 <c>util.inspect(err, { depth: 4, maxArrayLength: 50 })</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>上游打印的不是 <c>err.stack</c>。</b> <c>node:fs</c> 的错误的 <c>code</c>、<c>syscall</c>、
/// <c>path</c> 以及 <c>cause</c> 链都是**可枚举属性**，<c>stack</c> 那一行里一个都没有，
/// 而它们恰是崩溃报告最需要的东西。处理函数一装上，Node 就不再自己打任何东西，
/// 于是这一行是那次失败的**唯一记录**。
/// </para>
/// <para>
/// <b>只做我们真的会打印的三种形状，其余显式承认。</b> 一个"尽力而为"的 inspect 会把
/// "值的形状对不对"变成猜——而这一层是崩溃报告，猜错了没人能发现。所以子集之外的形状
/// 由 <see cref="DescribeOrAdmit"/> 写成一行"这一层描述不了"的说明，**并照常退出 1**：
/// 丢掉诊断可以，丢掉退出不行。这与上游的差别登记在 <c>C195</c>。
/// </para>
/// </remarks>
public static class FailLoudDiagnostic
{
    /// <summary>描述一个失败值；描述不了就如实说明，而不是猜。</summary>
    /// <param name="error">失败值。</param>
    /// <returns>一行（可能含换行）的诊断。</returns>
    public static string DescribeOrAdmit(object? error)
    {
        try
        {
            return Describe(error);
        }
        catch (NotSupportedException)
        {
            // 不写"尽力而为"的降级：这条消息本身就是"我不知道这是什么"。
            return $"<undiagnosable value of type {error?.GetType().FullName ?? "null"}: this layer does not describe it>";
        }
    }

    /// <summary>描述一个失败值。</summary>
    /// <param name="error">失败值。</param>
    /// <returns>与 <c>util.inspect</c> 同形的文本。</returns>
    /// <exception cref="NotSupportedException">这个形状不在本层的子集里。</exception>
    public static string Describe(object? error)
    {
        switch (error)
        {
            case null:
                return "null";

            case string text:
                return Quote(text);

            case Exception exception:
                return DescribeException(exception);

            case bool flag:
                return flag ? "true" : "false";

            case int or long or short or byte or sbyte or ushort or uint or ulong:
                return Convert.ToString(error, CultureInfo.InvariantCulture)!;

            case double number:
                return FormatDouble(number);

            case float number:
                return FormatDouble(number);

            case decimal number:
                return number.ToString(CultureInfo.InvariantCulture);

            case IEnumerable<KeyValuePair<string, object?>> map:
                return DescribeMap(map);

            case IEnumerable sequence:
                return DescribeSequence(sequence);

            default:
                throw new NotSupportedException(
                    $"fail-loud diagnostic cannot describe a {error.GetType().FullName}");
        }
    }

    /// <summary>描述一个异常：类型与消息、栈、可枚举属性、原因链。</summary>
    /// <param name="error">异常。</param>
    /// <returns>诊断文本。</returns>
    /// <remarks>
    /// <b>四段的顺序与上游一致：</b> 头（<c>Error: message</c>）→ 栈 → 属性 → <c>[cause]</c>。
    /// 其中"属性"在 C# 里的载体是 <see cref="Exception.Data"/>（它本来就是给诊断用的那个袋子），
    /// 而"原因链"的载体是 <see cref="Exception.InnerException"/>。
    /// </remarks>
    private static string DescribeException(Exception error)
    {
        var text = new StringBuilder();
        text.Append(error.GetType().Name).Append(": ").Append(error.Message);

        // 上游那条用例把 `stack` 删掉之后期望回落到消息——而 C# 的 `StackTrace`
        // 本来就只有"抛过"之后才有值，所以这一支是常态而不是特例。
        if (!string.IsNullOrEmpty(error.StackTrace))
        {
            text.Append('\n').Append(error.StackTrace);
        }

        if (error.Data.Count > 0)
        {
            var pairs = new List<KeyValuePair<string, object?>>(error.Data.Count);
            foreach (DictionaryEntry entry in error.Data)
            {
                pairs.Add(new KeyValuePair<string, object?>(Convert.ToString(entry.Key, CultureInfo.InvariantCulture) ?? "", entry.Value));
            }

            text.Append('\n').Append(DescribeMap(pairs));
        }

        if (error.InnerException is not null)
        {
            text.Append("\n[cause]: ").Append(DescribeException(error.InnerException));
        }

        return text.ToString();
    }

    /// <summary>描述一个一层映射。</summary>
    /// <param name="map">键值对。</param>
    /// <returns><c>{ k: v, … }</c>。</returns>
    private static string DescribeMap(IEnumerable<KeyValuePair<string, object?>> map)
    {
        var parts = new List<string>();
        foreach (var (key, value) in map) parts.Add($"{key}: {Describe(value)}");
        return parts.Count == 0 ? "{}" : "{ " + string.Join(", ", parts) + " }";
    }

    /// <summary>描述一个一层序列。</summary>
    /// <param name="sequence">元素。</param>
    /// <returns><c>[ a, b ]</c>。</returns>
    private static string DescribeSequence(IEnumerable sequence)
    {
        var parts = new List<string>();
        foreach (var item in sequence) parts.Add(Describe(item));
        return parts.Count == 0 ? "[]" : "[ " + string.Join(", ", parts) + " ]";
    }

    /// <summary>按 JS 的样子写一个双精度数（整数不带小数点，NaN / 无穷各有写法）。</summary>
    /// <param name="number">数值。</param>
    /// <returns>文本。</returns>
    private static string FormatDouble(double number) => number switch
    {
        double.NaN => "NaN",
        double.PositiveInfinity => "Infinity",
        double.NegativeInfinity => "-Infinity",
        _ when number == Math.Floor(number) && Math.Abs(number) < 1e21 => ((long)number).ToString(CultureInfo.InvariantCulture),
        _ => number.ToString("R", CultureInfo.InvariantCulture),
    };

    /// <summary>按 <c>util.inspect</c> 的单引号规矩写一个字符串。</summary>
    /// <param name="text">原串。</param>
    /// <returns>带引号的文本。</returns>
    /// <remarks>
    /// <b>单引号而不是双引号</b>：上游那条用例断言 <c>syscall: 'open'</c>，引号是判据的一部分。
    /// 非 ASCII 字符原样留着（Node 也是），控制字符写成 <c>\uXXXX</c>。
    /// </remarks>
    private static string Quote(string text)
    {
        var quoted = new StringBuilder(text.Length + 2);
        quoted.Append('\'');
        foreach (var character in text)
        {
            switch (character)
            {
                case '\\': quoted.Append("\\\\"); break;
                case '\'': quoted.Append("\\'"); break;
                case '\n': quoted.Append("\\n"); break;
                case '\r': quoted.Append("\\r"); break;
                case '\t': quoted.Append("\\t"); break;
                default:
                    if (char.IsControl(character))
                        quoted.Append("\\u").Append(((int)character).ToString("x4", CultureInfo.InvariantCulture));
                    else
                        quoted.Append(character);
                    break;
            }
        }

        quoted.Append('\'');
        return quoted.ToString();
    }
}
