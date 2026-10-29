namespace Dsh.Boot.AppBoot.Tests;

using System.Runtime.InteropServices;
using System.Text;
using Dsh.AtomicWrite;

/// <summary>
/// 启动失败诊断的落盘与终端输出（上游 <c>apps/cli/tests/startup-diagnostics.spec.ts</c> 的六条
/// 加上本仓自己的五条）。
/// </summary>
/// <remarks>
/// <para>
/// <b>上游那六条不是一一对应搬过来的，先说清楚哪条变了。</b>
/// </para>
/// <list type="number">
/// <item><description>
/// 上游「默认写 stderr」靠 <c>vi.spyOn(process.stderr, 'write')</c> 拦全局；本仓把去处做成参数，
/// 于是拆成两条：<see cref="PrintsTheSummaryThenTheSavedPath"/> 判**顺序与拼串**，
/// <see cref="DefaultsToStandardError"/> 判**默认去处确实是 stderr**（换掉 <see cref="Console.Error"/>）。
/// 合成一条的后果是"默认值"那一格没人判——而它正是用户唯一会看到的那条路。
/// </description></item>
/// <item><description>
/// 上游「保留原始错误的属性、cause、聚合成员、环与长值」那一大串内容断言**已经由
/// <see cref="JsInspectTests"/> 判过**（同一份七键报告、同一个渲染器）。这里只判
/// "文件里就是那份渲染结果"，不重复抄一遍 30 个 <c>toContain</c>——
/// 抄一遍的代价是同一个形状被两处钉住，改一处就要改两处，而第二处迟早会松。
/// </description></item>
/// <item><description>
/// 权限位、独占创建、同一时刻两处用这几条是**本仓补的**：上游要么靠
/// <c>process.platform !== 'win32'</c> 跳过，要么根本没断言（文件名里的时刻）。
/// </description></item>
/// </list>
/// </remarks>
public sealed class StartupReportingTests : TempRoots
{
    /// <summary>造一个"启动审计失败"，形状照着上游夹具（一条必需插件失败 ＋ 一条待定）。</summary>
    /// <param name="reason">插件失败的原因（任意值，进 <c>outcome.error</c>）。</param>
    /// <param name="message">错误那一句话。</param>
    /// <returns>错误。</returns>
    private static StartupError Error(object? reason, string message = "dsh: startup failed: 1 required plugin did not activate")
    {
        var error = new StartupError(message,
        [
            new StartupEntryDiagnostic("webserver", "./webserver.mjs", Required: true, FiberState: 3, StartupOutcome.Failed(reason)),
            new StartupEntryDiagnostic("waiting", "./waiting.mjs", Required: false, FiberState: 0, StartupOutcome.Pending(["webServer"])),
        ])
        {
            Startup = new StartupDiagnostic("/example/cordis.yml", []),
        };
        return error;
    }

    /// <summary>一个"任意形状的原因"（上游夹具里是个裸对象 <c>{ code, value }</c>）。</summary>
    /// <param name="code">码。</param>
    /// <param name="value">那句话。</param>
    /// <returns>渲染器认得的对象形状。</returns>
    private static Dictionary<string, object?> Reason(string code, string value) =>
        new(StringComparer.Ordinal) { ["code"] = code, ["value"] = value };

    private static StartupDiagnosticContext Context(string home) => new(home, "1.2.3", "web");

    private static StartupReportingSeams FixedClock(DateTimeOffset moment, params Guid[] ids)
    {
        var index = 0;
        return new StartupReportingSeams
        {
            Clock = new TickingTimeProvider(moment),
            NewReportId = () => ids[Math.Min(index++, ids.Length - 1)],
        };
    }

    /// <summary>
    /// 时钟接缝：**第一次**读给固定时刻，之后每读一次走一毫秒。
    /// </summary>
    /// <remarks>
    /// <b>故意不是"永远返回同一个值"。</b> 恒定时钟抓不到"读两次钟"——两次都一样，
    /// 文件名与 <c>timestamp</c> 仍然吻合，用例绿得毫无意义。走一毫秒之后，"多读一次"
    /// 会立刻让文件名里的时刻与报告里的差一格，这才判得动。
    /// </remarks>
    private sealed class TickingTimeProvider(DateTimeOffset moment) : TimeProvider
    {
        private int _reads;

        public override DateTimeOffset GetUtcNow() =>
            _reads++ == 0 ? moment : moment.AddMilliseconds(_reads - 1);
    }

    /// <summary>
    /// 文件系统接缝：转发给真磁盘，可以指定"第几步失败"。
    /// </summary>
    /// <remarks>
    /// <b>不伪造行为，只让某一步失败。</b> 上游那条"目录建不出来"的用例是靠**在 <c>logs</c> 位置
    /// 放一个同名文件**造出来的（真磁盘上 <c>mkdir</c> 会 <c>EEXIST</c>/<c>ENOTDIR</c>），
    /// 本仓照做；这个类只服务另一条——"写盘失败但目录已建好"，那一步在真磁盘上造不出来
    /// （除了磁盘满/只读，而这两者不可控）。
    /// </remarks>
    private sealed class FailingFileSystem(Func<string, Exception?> failOn) : IAtomicFileSystem
    {
        private readonly IAtomicFileSystem _inner = PhysicalFileSystem.Instance;

        public List<string> Calls { get; } = [];

        public bool IsWindows => _inner.IsWindows;

        public int CurrentProcessId => _inner.CurrentProcessId;

        public void CreateDirectory(string path, UnixFileMode? mode)
        {
            Calls.Add("mkdir");
            if (failOn("mkdir") is { } failure) throw failure;
            _inner.CreateDirectory(path, mode);
        }

        public Task WriteNewAsync(string path, ReadOnlyMemory<byte> content, UnixFileMode mode)
        {
            Calls.Add("write");
            if (failOn("write") is { } failure) throw failure;
            return _inner.WriteNewAsync(path, content, mode);
        }

        public Task RenameAsync(string source, string target) => _inner.RenameAsync(source, target);

        public Task DeleteAsync(string path) => _inner.DeleteAsync(path);

        public Task<string?> TryReadTextAsync(string path) => _inner.TryReadTextAsync(path);

        public Task<bool> ExistsAsync(string path) => _inner.ExistsAsync(path);

        public bool ReportsAbsent(int pid) => _inner.ReportsAbsent(pid);

        public Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken) =>
            _inner.DelayAsync(delay, cancellationToken);
    }

    /// <summary>
    /// 顺序与拼串：先那句摘要，再那句"完整诊断在…"，两者之间恰好一个换行。
    /// </summary>
    /// <remarks>
    /// <b>整串相等，不用 <c>Contains</c>。</b> 上游那条用的也是整串相等（<c>toBe</c>）。
    /// 换成 <c>Contains</c> 之后"少一个前导换行"、"两句话调换顺序"、"路径少了最后一个分隔符"
    /// 全都仍然绿——而这三件正是用户看到的差别。这条用例同时把"哪里都没多打一句话"钉住。
    /// </remarks>
    [Fact]
    public async Task PrintsTheSummaryThenTheSavedPath()
    {
        var root = NewRoot();
        var chunks = new List<string>();
        var error = Error("failed");

        await StartupReporting.ReportStartupFailureAsync(
            error,
            Context(root),
            PhysicalFileSystem.Instance,
            text => { chunks.Add(text); return Task.CompletedTask; },
            FixedClock(DateTimeOffset.FromUnixTimeMilliseconds(1_700_000_000_123), Guid.NewGuid()));

        var files = Directory.GetFiles(Path.Combine(root, "logs"));
        var path = Assert.Single(files);
        Assert.Equal($"{error.Message}\n\nFull diagnostics: {path}\n", string.Concat(chunks));

        // 文件里就是那份渲染结果：以警告开头，含七键里的三格与那个错误。
        var report = await File.ReadAllTextAsync(path, Encoding.UTF8);
        Assert.StartsWith(StartupReporting.RawDiagnosticsWarning, report, StringComparison.Ordinal);
        Assert.Contains("timestamp: '2023-11-14T22:13:20.123Z'", report, StringComparison.Ordinal);
        Assert.Contains("dshVersion: '1.2.3'", report, StringComparison.Ordinal);
        Assert.Contains("profile: 'web'", report, StringComparison.Ordinal);
        Assert.Contains("StartupError", report, StringComparison.Ordinal);
        Assert.Contains("webserver", report, StringComparison.Ordinal);

        // 文件名只由"时刻＋编号"组成，且带 .log 后缀（上游 /^startup-[\w.-]+\.log$/u）。
        var name = Path.GetFileName(path);
        Assert.Matches(@"^startup-[\w.-]+\.log$", name);
    }

    /// <summary>
    /// 终端没写完就不许返回（上游「waits for stderr completion before resolving」）。
    /// </summary>
    /// <remarks>
    /// <b>判的是"任务没完成时调用方拿不到结果"。</b> 少了那个 <c>await</c> 之后，本方法会在
    /// **一次都没写完**的情况下就返回——而启动失败之后紧接着就是进程退出，那句话直接丢。
    /// 这个场景在同步 <see cref="TextWriter"/> 上完全看不出来（写就是同步的），
    /// 只有注入一个"要等外部完成"的去处才判得动。
    /// </remarks>
    [Fact]
    public async Task WaitsForTheSinkBeforeReturning()
    {
        var root = NewRoot();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstWrite = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var writes = new List<string>();

        Task Sink(string text)
        {
            writes.Add(text);
            firstWrite.TrySetResult();
            return gate.Task;
        }

        var running = StartupReporting.ReportStartupFailureAsync(
            Error("failed"),
            Context(root),
            PhysicalFileSystem.Instance,
            Sink,
            FixedClock(DateTimeOffset.FromUnixTimeMilliseconds(1_700_000_000_123), Guid.NewGuid()));

        await firstWrite.Task;
        Assert.False(running.IsCompleted);
        Assert.Single(writes);

        gate.SetResult();
        await running;
        Assert.Equal(2, writes.Count);
    }

    /// <summary>
    /// 终端写失败要**上抛**，而且**一个文件都不许建**（上游「rejects when stderr cannot complete the write」）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>三句话各判一件事，缺一句都留一个洞。</b>
    /// </para>
    /// <list type="number">
    /// <item><description>
    /// "抛了"——最弱的那句。它单独什么都不判：下面两种错法都仍然满足它。
    /// </description></item>
    /// <item><description>
    /// "<c>logs</c> 目录不存在"——判的是"① 在写盘之前"。把 ① 挪到 <c>try</c>/<c>catch</c> 之后，
    /// 目录已经建好、文件也写进去了，而调用方照样拿到异常；只有这句会红。
    /// </description></item>
    /// <item><description>
    /// "<b>终端只被调了一次</b>"——判的是"① 在 <c>try</c> 之外"。把 ① 挪进 <c>try</c> 之后，
    /// 异常被 <c>catch</c> 接住、被当成"写盘失败"，于是回落那句再打一次终端（第二次注定也失败），
    /// 异常同样上抛、目录同样没建——**前两句全绿**，只有调用次数从 1 变成 2。
    /// 这正是上游把它放在 <c>try</c> 之前的理由：终端一坏就上抛，不要再试一次注定失败的写。
    /// </description></item>
    /// </list>
    /// </remarks>
    [Fact]
    public async Task PropagatesSinkFailureBeforeTouchingTheDisk()
    {
        var root = NewRoot();
        var attempts = new List<string>();

        var failure = await Assert.ThrowsAsync<IOException>(() => StartupReporting.ReportStartupFailureAsync(
            Error("failed"),
            Context(root),
            PhysicalFileSystem.Instance,
            text =>
            {
                attempts.Add(text);
                throw new IOException("stderr closed");
            },
            FixedClock(DateTimeOffset.FromUnixTimeMilliseconds(1_700_000_000_123), Guid.NewGuid())));

        Assert.Equal("stderr closed", failure.Message);
        Assert.False(Directory.Exists(Path.Combine(root, "logs")));
        Assert.Single(attempts);
    }

    /// <summary>
    /// 目录建不出来时，把**整份报告**打回终端，且不宣称存到了某个路径。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>造法与上游一致：在 <c>logs</c> 这个名字上先放一个文件。</b> 真磁盘上 <c>mkdir</c> 会
    /// 因此失败，而不需要伪造一个 errno。
    /// </para>
    /// <para>
    /// <b><c>DoesNotContain("Full diagnostics: ")</c> 里那个空格是判据。</b> 成功那句话说
    /// <c>Full diagnostics: {路径}</c>，回落这句话说 <c>Full diagnostics:\n{报告}</c>。
    /// 少了空格之后两句话会混成一句，用户会以为"路径就是后面那一大段"。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task PrintsTheWholeReportWhenTheLogDirectoryCannotBeCreated()
    {
        var root = NewRoot();
        await File.WriteAllTextAsync(Path.Combine(root, "logs"), "blocked");

        var chunks = new List<string>();
        await StartupReporting.ReportStartupFailureAsync(
            Error(Reason("CUSTOM", "original details")),
            Context(root),
            PhysicalFileSystem.Instance,
            text => { chunks.Add(text); return Task.CompletedTask; },
            FixedClock(DateTimeOffset.FromUnixTimeMilliseconds(1_700_000_000_123), Guid.NewGuid()));

        var output = string.Concat(chunks);
        Assert.Contains("dsh: startup failed:", output, StringComparison.Ordinal);

        // 回落那一段**以换行开头**：摘要那行说完才另起一段，否则两句话会粘成一行。
        Assert.Equal(2, chunks.Count);
        Assert.StartsWith("\ndsh: warning: could not write startup diagnostics: ", chunks[1], StringComparison.Ordinal);

        // 失败原因必须**压在一行里**：`\n` 之后紧接着就是报告的抬头。
        // 换成 `Exception.ToString()`（形状是"类型: 消息\n   在 Foo()\n   …"）之后，这一格变成栈帧，
        // 而"启动失败、正在看最后几行输出"的人会先看到十几行调用栈，看不到报告在哪。
        var lines = chunks[1].Split('\n');
        Assert.Equal("", lines[0]);
        Assert.Equal("Full diagnostics:", lines[2]);

        Assert.Contains("Full diagnostics:\n", output, StringComparison.Ordinal);
        Assert.Contains("original details", output, StringComparison.Ordinal);
        Assert.Contains("CUSTOM", output, StringComparison.Ordinal);
        Assert.DoesNotContain("Full diagnostics: ", output, StringComparison.Ordinal);
        Assert.Equal("blocked", await File.ReadAllTextAsync(Path.Combine(root, "logs")));
    }

    /// <summary>
    /// 两个并发失败留下两份互不覆盖的报告（上游「creates distinct files…」）。
    /// </summary>
    /// <remarks>
    /// <b>判据是"每份原因各出现一次"。</b> 只数"两个文件"不够：两个文件里都写第二次的内容也满足
    /// 数量断言。上游那条也是这么判的（<c>filter(...).toHaveLength(1)</c>），照抄。
    /// </remarks>
    [Fact]
    public async Task GivesConcurrentFailuresDistinctFiles()
    {
        var root = NewRoot();
        Task Sink(string _) => Task.CompletedTask;

        await Task.WhenAll(
            StartupReporting.ReportStartupFailureAsync(
                Error("first"), Context(root), PhysicalFileSystem.Instance, Sink),
            StartupReporting.ReportStartupFailureAsync(
                Error("second"), Context(root), PhysicalFileSystem.Instance, Sink));

        var files = Directory.GetFiles(Path.Combine(root, "logs"));
        Assert.Equal(2, files.Length);
        var reports = await Task.WhenAll(files.Select(file => File.ReadAllTextAsync(file, Encoding.UTF8)));
        Assert.Single(reports, report => report.Contains("error: 'first'", StringComparison.Ordinal));
        Assert.Single(reports, report => report.Contains("error: 'second'", StringComparison.Ordinal));
    }

    /// <summary>
    /// 同一个编号再写一次**不许覆盖**已有的报告，而是走回落。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>这条判的是 <c>flag: 'wx'</c>。</b> 上游没有这条用例（<c>randomUUID()</c> 让它无法构造），
    /// 但"独占创建"是这套协议的地基：用 <see cref="FileMode.Create"/> 之后，同一毫秒内的两次失败
    /// 会**静默丢掉前一份**，而前一份恰恰是更接近根因的那份（第一次失败通常是主因）。
    /// </para>
    /// <para>
    /// <b>编号与时刻都钉死，路径才会撞。</b> 只钉一个不会撞：文件名里两者都参与。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task RefusesToOverwriteAnExistingReport()
    {
        var root = NewRoot();
        var moment = DateTimeOffset.FromUnixTimeMilliseconds(1_700_000_000_123);
        var id = Guid.Parse("11111111-1111-1111-1111-111111111111");
        Task Sink(string _) => Task.CompletedTask;

        await StartupReporting.ReportStartupFailureAsync(
            Error("first"), Context(root), PhysicalFileSystem.Instance, Sink, FixedClock(moment, id));

        var chunks = new List<string>();
        await StartupReporting.ReportStartupFailureAsync(
            Error("second"),
            Context(root),
            PhysicalFileSystem.Instance,
            text => { chunks.Add(text); return Task.CompletedTask; },
            FixedClock(moment, id));

        var file = Assert.Single(Directory.GetFiles(Path.Combine(root, "logs")));
        var report = await File.ReadAllTextAsync(file, Encoding.UTF8);
        Assert.Contains("error: 'first'", report, StringComparison.Ordinal);
        Assert.DoesNotContain("error: 'second'", report, StringComparison.Ordinal);

        // 撞名那一次走的是回落：整份报告打回终端，且不说"存到了哪里"。
        var output = string.Concat(chunks);
        Assert.Contains("dsh: warning: could not write startup diagnostics: ", output, StringComparison.Ordinal);
        Assert.Contains("error: 'second'", output, StringComparison.Ordinal);
        Assert.DoesNotContain("Full diagnostics: ", output, StringComparison.Ordinal);
    }

    /// <summary>
    /// 文件名里的时刻与报告里 <c>timestamp</c> 是**同一个值**。
    /// </summary>
    /// <remarks>
    /// <b>两次读钟的错法是"看起来完全正常"的那一类。</b> 差几毫秒，报告仍然能读，文件名仍然合法，
    /// 只有"拿文件名里的时刻去对报告里的时刻"才会发现不是一件事。固定时钟之后这条才判得动——
    /// 真时钟下即使实现读两次，两次的值也几乎总相等，用例会绿得毫无意义。
    /// </remarks>
    [Fact]
    public async Task NamesTheFileAfterTheSameInstantItReports()
    {
        var root = NewRoot();
        var moment = DateTimeOffset.FromUnixTimeMilliseconds(1_700_000_000_123);

        await StartupReporting.ReportStartupFailureAsync(
            Error("failed"),
            Context(root),
            PhysicalFileSystem.Instance,
            _ => Task.CompletedTask,
            FixedClock(moment, Guid.Parse("22222222-2222-2222-2222-222222222222")));

        var file = Assert.Single(Directory.GetFiles(Path.Combine(root, "logs")));
        var name = Path.GetFileName(file);

        // 上游 `now.replaceAll(':', '-')`：ISO 串里只有两个冒号，其余字符原样。
        Assert.StartsWith("startup-2023-11-14T22-13-20.123Z-", name, StringComparison.Ordinal);
        Assert.EndsWith("-22222222-2222-2222-2222-222222222222.log", name, StringComparison.Ordinal);

        var report = await File.ReadAllTextAsync(file, Encoding.UTF8);
        Assert.Contains("timestamp: '2023-11-14T22:13:20.123Z'", report, StringComparison.Ordinal);
    }

    /// <summary>
    /// 报告与目录只有属主能读写（上游 <c>0o600</c> / <c>0o700</c>）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Windows 上这两句什么都不判，而且刻意不写成 <c>Skip</c>。</b> 与 <c>WriteFileAtomicTests</c>
    /// 同口径：<c>UnixFileMode</c> 在 Windows 上没有对应物，写成 <c>Skip</c> 只是把"这一格没判"
    /// 换个名字记进跳过列里。真正补上这一格的是
    /// <see cref="PassesOwnerOnlyModesToTheFileSystem"/>——它不看结果、只看**交下去的是什么**，
    /// 于是在 Windows 上也判得动。
    /// </para>
    /// <para>
    /// <b>两条缺一条都留洞。</b> 只有这条 ⇒ Windows 上跑全量时删掉那两个常量不会红；
    /// 只有那条 ⇒ "模式传对了但内核没照做"（某个平台忽略 <c>UnixCreateMode</c>）看不出来。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task RestrictsReportPermissionsToTheOwner()
    {
        var root = NewRoot();
        await StartupReporting.ReportStartupFailureAsync(
            Error("failed"),
            Context(root),
            PhysicalFileSystem.Instance,
            _ => Task.CompletedTask,
            FixedClock(DateTimeOffset.FromUnixTimeMilliseconds(1_700_000_000_123), Guid.NewGuid()));

        var file = Assert.Single(Directory.GetFiles(Path.Combine(root, "logs")));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(
                UnixFileMode.UserRead | UnixFileMode.UserWrite,
                File.GetUnixFileMode(file));
            Assert.Equal(
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute,
                File.GetUnixFileMode(Path.GetDirectoryName(file)!));
        }
    }

    /// <summary>
    /// 打给用户看的路径是**归一**过的（`..` 已经被折掉）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b><c>Path.Join</c> 与 <c>Path.GetFullPath</c> 的差别只在"用户看到的那个串"上。</b>
    /// 目录本身两者都能建出来（<c>..</c> 由内核解析），文件也落在同一处——所以"文件写对了"
    /// 这条判据完全看不出差别。用户的差别是：复制那条路径去别的工具里，带 <c>..</c> 的那条
    /// 在换过工作目录之后指向别处。
    /// </para>
    /// <para>
    /// <b>用带 <c>..</c> 的 home 造，不动 <see cref="Directory.SetCurrentDirectory(string)"/>。</b>
    /// 换当前目录是全局状态、会与别的用例互相串；而 <c>..</c> 在任何机器上都能造出来。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task CollapsesDotSegmentsBeforePrintingThePath()
    {
        var root = NewRoot();
        var chunks = new List<string>();
        var detoured = Path.Combine(root, "nested", "..");

        await StartupReporting.ReportStartupFailureAsync(
            Error("failed"),
            new StartupDiagnosticContext(detoured, "1.2.3", "web"),
            PhysicalFileSystem.Instance,
            text => { chunks.Add(text); return Task.CompletedTask; },
            FixedClock(DateTimeOffset.FromUnixTimeMilliseconds(1_700_000_000_123), Guid.NewGuid()));

        var file = Assert.Single(Directory.GetFiles(Path.Combine(root, "logs")));
        Assert.Equal($"\nFull diagnostics: {file}\n", chunks[^1]);
        Assert.DoesNotContain("..", chunks[^1], StringComparison.Ordinal);
    }

    /// <summary>
    /// 两个模式位真的**交给了文件系统接缝**（与权限位那条互补，在 Windows 上也判得动）。
    /// </summary>
    /// <remarks>
    /// <b>为什么不能只有 <see cref="RestrictsReportPermissionsToTheOwner"/>。</b> 那条在 Windows 上
    /// 跳过，于是"删掉 <c>0o600</c>、只传 <c>0o644</c>"这类改动在 Windows 跑全量时一条都不红。
    /// 这条不看结果，只看**传进去的是什么**——它是那条用例在 Windows 上的替身，两条一起才闭合。
    /// </remarks>
    [Fact]
    public async Task PassesOwnerOnlyModesToTheFileSystem()
    {
        var root = NewRoot();
        var modes = new List<UnixFileMode?>();
        var files = new ModeRecordingFileSystem(PhysicalFileSystem.Instance, modes);

        await StartupReporting.ReportStartupFailureAsync(
            Error("failed"),
            Context(root),
            files,
            _ => Task.CompletedTask,
            FixedClock(DateTimeOffset.FromUnixTimeMilliseconds(1_700_000_000_123), Guid.NewGuid()));

        Assert.Equal(
            new UnixFileMode?[]
            {
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute,
                UnixFileMode.UserRead | UnixFileMode.UserWrite,
            },
            modes);
    }

    /// <summary>只记 <c>mode</c> 的接缝；其余转发。</summary>
    private sealed class ModeRecordingFileSystem(IAtomicFileSystem inner, List<UnixFileMode?> modes) : IAtomicFileSystem
    {
        public bool IsWindows => inner.IsWindows;

        public int CurrentProcessId => inner.CurrentProcessId;

        public void CreateDirectory(string path, UnixFileMode? mode)
        {
            modes.Add(mode);
            inner.CreateDirectory(path, mode);
        }

        public Task WriteNewAsync(string path, ReadOnlyMemory<byte> content, UnixFileMode mode)
        {
            modes.Add(mode);
            return inner.WriteNewAsync(path, content, mode);
        }

        public Task RenameAsync(string source, string target) => inner.RenameAsync(source, target);

        public Task DeleteAsync(string path) => inner.DeleteAsync(path);

        public Task<string?> TryReadTextAsync(string path) => inner.TryReadTextAsync(path);

        public Task<bool> ExistsAsync(string path) => inner.ExistsAsync(path);

        public bool ReportsAbsent(int pid) => inner.ReportsAbsent(pid);

        public Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken) =>
            inner.DelayAsync(delay, cancellationToken);
    }

    /// <summary>
    /// 报告里的三个环境事实取自**真东西**（不是接缝给的常量）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>期望值来自 BCL，不来自本仓的翻译函数。</b> 拿 <c>StartupReporting.PlatformName(...)</c>
    /// 去对报告里的平台名，等于让实现给自己判卷——改错了两边一起错。这里写的是字面量：
    /// Windows 上必须是 <c>win32</c>，x64 上必须是 <c>x64</c>。
    /// </para>
    /// <para>
    /// <b>运行时版本对 <see cref="Environment.Version"/>。</b> 上游也是这么判的
    /// （<c>toContain(process.version)</c>）：它唯一能抓到的是"这一格是空的或写死的"。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task ReadsTheRealRuntimeFacts()
    {
        var root = NewRoot();
        await StartupReporting.ReportStartupFailureAsync(
            Error("failed"),
            Context(root),
            PhysicalFileSystem.Instance,
            _ => Task.CompletedTask,
            FixedClock(DateTimeOffset.FromUnixTimeMilliseconds(1_700_000_000_123), Guid.NewGuid()));

        var file = Assert.Single(Directory.GetFiles(Path.Combine(root, "logs")));
        var report = await File.ReadAllTextAsync(file, Encoding.UTF8);

        Assert.Contains($"nodeVersion: '{Environment.Version}'", report, StringComparison.Ordinal);
        Assert.Contains(
            OperatingSystem.IsWindows() ? "platform: 'win32'" : OperatingSystem.IsMacOS() ? "platform: 'darwin'" : "platform: 'linux'",
            report,
            StringComparison.Ordinal);
        if (RuntimeInformation.ProcessArchitecture == Architecture.X64)
        {
            Assert.Contains("arch: 'x64'", report, StringComparison.Ordinal);
        }
        else if (RuntimeInformation.ProcessArchitecture == Architecture.Arm64)
        {
            Assert.Contains("arch: 'arm64'", report, StringComparison.Ordinal);
        }

        // 不带 `v` 前缀：Node 的 `v22.22.2` 与本仓的裸版本号是两种写法，这一格不许混。
        Assert.DoesNotContain($"nodeVersion: 'v{Environment.Version}'", report, StringComparison.Ordinal);
    }

    /// <summary>
    /// 三条平台分支各走一遍（上游那条三元式在真机上只有一条走得到）。
    /// </summary>
    /// <remarks>
    /// <b>删掉 <c>darwin</c> 那一格，本机（Windows）上的任何用例都不会变红</b>——
    /// 除非判定本身是参数化的。这就是把 <c>OperatingSystem.IsWindows()</c> 提到参数上的理由。
    /// </remarks>
    [Fact]
    public void NamesTheThreePlatformsTheWayNodeDoes()
    {
        Assert.Equal("win32", StartupReporting.PlatformName(isWindows: true, isMacOs: false));
        Assert.Equal("darwin", StartupReporting.PlatformName(isWindows: false, isMacOs: true));
        Assert.Equal("linux", StartupReporting.PlatformName(isWindows: false, isMacOs: false));

        // Windows 与 macOS 同时为真是不可能的组合；本仓取 Windows 优先（与三元式的短路顺序一致）。
        Assert.Equal("win32", StartupReporting.PlatformName(isWindows: true, isMacOs: true));
    }

    /// <summary>
    /// 每一个 .NET 架构都翻成 Node 词汇里的那个词（十一条里九条有对应，两条走回落）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>四格容易想当然，这里是它们为什么不是枚举名的小写：</b>
    /// </para>
    /// <list type="bullet">
    /// <item><description><c>X86</c> → <c>ia32</c>：Node 从 v0.5 起就叫这个，从没叫过 <c>x86</c>；</description></item>
    /// <item><description><c>LoongArch64</c> → <c>loong64</c>：Node 的写法砍掉了 <c>arch</c>；</description></item>
    /// <item><description><c>Ppc64le</c> → <c>ppc64</c>：Node 不区分大小端；</description></item>
    /// <item><description><c>Armv6</c> → <c>arm</c>：Node 不区分 ARM 版本。</description></item>
    /// </list>
    /// <para>
    /// <b>回落那两格也判。</b> <c>Wasm</c> 与 <c>Mips64</c> 在 Node 侧没有对照物（一个 Node 二进制
    /// 编译不到它们上），所以取值本身不构成差异；但"回落仍然给一个串、不抛"是形状契约——
    /// 抛出去会让整个报告写不出来，而报告写不出来的代价远大于这一格难看。
    /// </para>
    /// </remarks>
    [Fact]
    public void TranslatesEveryArchitectureIntoNodeVocabulary()
    {
        (Architecture Architecture, string NodeName)[] table =
        [
            (Architecture.X86, "ia32"),
            (Architecture.X64, "x64"),
            (Architecture.Arm, "arm"),
            (Architecture.Armv6, "arm"),
            (Architecture.Arm64, "arm64"),
            (Architecture.S390x, "s390x"),
            (Architecture.LoongArch64, "loong64"),
            (Architecture.Ppc64le, "ppc64"),
            (Architecture.RiscV64, "riscv64"),
        ];

        foreach (var (architecture, nodeName) in table)
        {
            Assert.Equal(nodeName, StartupReporting.ArchName(architecture));
        }

        // 回落：Node 词汇表里没有对应项的两种，仍给一个串。
        Assert.Equal("wasm", StartupReporting.ArchName(Architecture.Wasm));
    }
}

/// <summary>换掉全局 <see cref="Console.Error"/> 的那几条单独一组，禁并行。</summary>
/// <remarks>
/// <b>为什么不许与别的用例并行。</b> 这一条判的是"默认去处确实是 stderr"，判法只能是
/// <see cref="Console.SetError"/> 之后看那段文本有没有到那里。同进程里别的用例也在写 stdout/stderr，
/// 并行跑会互相串，而串了之后的症状是"偶尔红、重跑就绿"——那比没有这条用例更糟。
/// 与 <c>Dsh.Boot.Cmdline.Tests</c> 的处理同口径（那边换的是三个进程流）。
/// </remarks>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class StandardErrorCollection
{
    /// <summary>组名。</summary>
    public const string Name = "startup-reporting-stderr";
}

/// <summary>默认终端去处（上游「prints the summary and saved path to stderr by default」）。</summary>
[Collection(StandardErrorCollection.Name)]
public sealed class StartupReportingStderrTests : TempRoots
{
    /// <summary>
    /// 不注入 <c>write</c> 时，两句话都落到 stderr。
    /// </summary>
    /// <remarks>
    /// <b>这是用户唯一真的会看到的那条路。</b> 其余用例全都注入了去处，于是"默认值是什么"没人判——
    /// 把默认改成 <see cref="Console.Out"/>、或者干脆不写，别处一条都红不了。而启动失败之后
    /// 进程立刻退出，这半句话要是写错地方，用户就只剩一个退出码。
    /// </remarks>
    [Fact]
    public async Task WritesSummaryAndPathToStandardErrorByDefault()
    {
        var root = NewRoot();
        var error = new StartupError(
            "dsh: startup failed: 1 required plugin did not activate",
            [new StartupEntryDiagnostic("webserver", "./webserver.mjs", Required: true, FiberState: 3, StartupOutcome.Failed("failed"))]);

        var original = Console.Error;
        var captured = new StringWriter();
        try
        {
            Console.SetError(captured);
            await StartupReporting.ReportStartupFailureAsync(
                error,
                new StartupDiagnosticContext(root, "1.2.3", "web"),
                PhysicalFileSystem.Instance,
                seams: new StartupReportingSeams
                {
                    Clock = new FixedMoment(DateTimeOffset.FromUnixTimeMilliseconds(1_700_000_000_123)),
                });
        }
        finally
        {
            Console.SetError(original);
        }

        var output = captured.ToString();
        Assert.StartsWith($"{error.Message}\n", output, StringComparison.Ordinal);
        Assert.Contains($"\nFull diagnostics: {Path.Combine(root, "logs")}", output, StringComparison.Ordinal);
    }

    private sealed class FixedMoment(DateTimeOffset moment) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => moment;
    }
}
