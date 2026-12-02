namespace Dsh.Session.Persistence.Jsonl.Tests;

using System.Diagnostics;
using Dsh.Session;

/// <summary>
/// 真·两进程：另一个进程用**产品自己的服务**持着写锁，本进程被排除；它崩溃之后立即可接管。
/// </summary>
/// <remarks>
/// <para>
/// <b>这是上游 <c>lease.two-process.e2e.ts</c> 的对等物，不是它的近似。</b>
/// 上游的 holder 是"打包后的产品 + 普通 Node"，本仓的 holder 是
/// <c>test/Dsh.TestSupport.LeaseHolder</c>——同样跑产品（`JsonlSessionService` 建会话、
/// 追加、flush），不是拿 PowerShell 假扮一把信号量。
/// </para>
/// <para>
/// <b>为什么假扮不够。</b> <see cref="JsonlLeaseCrossProcessTests"/> 的 holder 直接持命名信号量，
/// 它证明的是"Windows 那条实现用的是信号量"这个**细节**；产品哪天把锁挪到别的机制上，
/// 那条用例仍然绿。这里的判据落在**服务面**：`OpenAsync(Write)` 在另一个进程持有时必须
/// 抛 <see cref="SessionAlreadyOwnedException"/>，而 `OpenAsync(Read)` 不受影响。
/// </para>
/// <para>
/// <b>"杀掉之后立刻拿到"是这条用例的核心。</b> holder 从不调用释放，被 <c>Kill()</c>
/// （Windows 是 `TerminateProcess`，POSIX 是 `SIGKILL`）之后内核随进程回收句柄/`flock`。
/// 于是"能接管"只能来自内核，不能来自我们写的任何清理代码——这正是区分
/// "锁挂在进程上"与"锁挂在我们自己的记账上"的唯一观测面。
/// </para>
/// <para>
/// <b>① 与 ④ 互为对照，这是"① 不是空过"的唯一证据。</b> 只看 ①，任何原因造成的
/// `SessionAlreadyOwnedException`（哪怕是我们自己进程里没清干净的记账）都能让它绿。
/// ④ 走的是**同一条**代码路径、同样的调用形态，结论却相反——于是 ① 的拒绝只能归因到
/// "另一个进程此刻持有"。同理，②与④合起来才排除"路径写错了，什么都没读出来"。
/// </para>
/// <para>
/// <b>不断言"多快"。</b> 上游的措辞是 "no waiting period"，观测量是"能不能接管"。
/// 给它加一个毫秒上限会把这个用例变成机器负载的测量：慢一点的 CI 上红，而产品毫无变化。
/// </para>
/// <para>
/// <b>holder 里那句 flush 目前**不承重**，这一点是实测出来的、不是推的。</b>
/// 变异：把 `FlushAsync` 从 holder 里去掉，这条用例**照样全绿**——这个后端的 append
/// 落定就会物化，`[0, 1]` 读得到。仍然留着它的理由是契约而不是现状：
/// <see cref="ISessionHandle.AppendAsync"/> 明确允许"后端在 Append 背后缓冲或攒批物理写"，
/// 那时跨进程可见性只能由 <see cref="ISessionHandle.FlushAsync"/> 承诺，
/// 而这条用例会在**产品没有任何回归**的情况下变红。换言之，去掉 flush 等于把判据
/// 挂在一个可以合法改变的实现细节上。
/// </para>
/// </remarks>
public sealed class JsonlTwoProcessServiceTests
{
    private const string Session = "two-process-lease";

    private static SessionHeader Header(string id) => new()
    {
        Id = new SessionId(id),
        CreatedAt = 1_000,
        Cwd = "/work",
        IsSeeded = false,
    };

    private static JsonlSessionService Service(string root) =>
        new(JsonlPhysicalFileSystem.Instance, root, JsonlCompression.None, new CatalogGenerationFormatAdapter());

    [Fact]
    public async Task ALiveHolderExcludesWriteAccessAndItsCrashReleasesImmediately()
    {
        using var root = GenerationTempRoot.Create();

        await using var holder = LeaseHolderProcess.Start(root.Path, Session);
        // **等它自己说"我持住了"**：Sleep 猜时间会把这个用例变成偶发红。
        await holder.WaitUntilHoldingAsync();

        var service = Service(root.Path);

        // ① 活着的持有者排他：写打开被拒。
        await Assert.ThrowsAsync<SessionAlreadyOwnedException>(
            () => service.OpenAsync(new SessionId(Session), SessionAccess.Write));

        // ② 读不受影响，且看得见 holder 写下的两条事件。
        await using (var reader = await service.OpenAsync(new SessionId(Session), SessionAccess.Read))
        {
            var stored = await reader.ReadAsync();
            Assert.Equal([0L, 1L], stored.Events.Select(@event => @event.Seq.Value));
        }

        // ③ holder 仍然活着——否则 ① 的拒绝可能只是"它已经退出了"。
        Assert.False(holder.HasExited);

        // ④ 崩溃（不是释放）：内核随进程回收写锁，本进程立即可接管。
        holder.Kill();
        await holder.WaitForExitAsync();

        await using var taken = await service.OpenAsync(new SessionId(Session), SessionAccess.Write);
        await taken.AppendAsync(
        [
            new TurnStartEvent(2) { Seq = new SessionSeq(2), Time = 3 },
        ]);

        var reread = await taken.ReadAsync();
        Assert.Equal([0L, 1L, 2L], reread.Events.Select(@event => @event.Seq.Value));
    }

    /// <summary>按路径拉起持锁夹具，并把"它说了 holding"变成可等待的条件。</summary>
    /// <remarks>
    /// <b>定位方式：从测试自己的输出目录向上找 `Dsh.slnx`。</b> 不用相对路径拼
    /// `..\..\..\`——那串点的个数随测试输出目录的深度变化，改一次目录结构就静默指向别处。
    /// 配置（Debug/Release）从本程序集所在的路径里取，于是 `dotnet test -c Release` 也能找到同一个配置的夹具。
    /// </remarks>
    private sealed class LeaseHolderProcess : IAsyncDisposable
    {
        private readonly Process _process;

        private LeaseHolderProcess(Process process) => _process = process;

        public bool HasExited => _process.HasExited;

        public static LeaseHolderProcess Start(string root, string session)
        {
            var start = new ProcessStartInfo(HolderPath())
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            start.ArgumentList.Add(root);
            start.ArgumentList.Add(session);

            var process = Process.Start(start)
                ?? throw new InvalidOperationException("lease holder did not start");
            return new LeaseHolderProcess(process);
        }

        public async Task WaitUntilHoldingAsync()
        {
            var ready = _process.StandardOutput.ReadLineAsync();
            string? line;
            try
            {
                line = await ready.WaitAsync(TimeSpan.FromSeconds(30));
            }
            catch (TimeoutException)
            {
                Kill();
                throw new InvalidOperationException(
                    "lease holder did not report readiness within 30s: "
                    + await _process.StandardError.ReadToEndAsync());
            }

            if (line != "holding")
            {
                var error = await _process.StandardError.ReadToEndAsync();
                Kill();
                throw new InvalidOperationException($"lease holder reported [{line}]: {error}");
            }
        }

        public void Kill()
        {
            if (!_process.HasExited)
            {
                _process.Kill(entireProcessTree: true);
            }
        }

        public Task WaitForExitAsync() => _process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30));

        public async ValueTask DisposeAsync()
        {
            Kill();
            try
            {
                await _process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30));
            }
            catch (TimeoutException)
            {
                // 拆不掉不该让用例的结论变成"红在清理上"：下面 Dispose 仍会释放本进程的资源。
            }

            _process.Dispose();
        }

        /// <summary>夹具可执行文件的路径。</summary>
        /// <returns>绝对路径。</returns>
        /// <exception cref="InvalidOperationException">找不到仓库根或夹具还没构建。</exception>
        private static string HolderPath()
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Dsh.slnx")))
            {
                directory = directory.Parent;
            }

            if (directory is null)
            {
                throw new InvalidOperationException(
                    $"could not find Dsh.slnx above {AppContext.BaseDirectory}");
            }

            var configuration = AppContext.BaseDirectory.Contains(
                $"{Path.DirectorySeparatorChar}Release{Path.DirectorySeparatorChar}",
                StringComparison.Ordinal)
                ? "Release"
                : "Debug";

            var targetFramework = new DirectoryInfo(
                AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar)).Name;
            var output = Path.Combine(
                directory.FullName,
                "test",
                "Dsh.TestSupport.LeaseHolder",
                "bin",
                configuration,
                targetFramework);

            var executable = Path.Combine(output, "Dsh.TestSupport.LeaseHolder.exe");
            if (File.Exists(executable))
            {
                return executable;
            }

            var plain = Path.Combine(output, "Dsh.TestSupport.LeaseHolder");
            if (File.Exists(plain))
            {
                return plain;
            }

            throw new InvalidOperationException(
                $"lease holder is not built for {configuration}: expected it under {output}. "
                + "Build the solution first (dotnet build Dsh.slnx).");
        }
    }
}
