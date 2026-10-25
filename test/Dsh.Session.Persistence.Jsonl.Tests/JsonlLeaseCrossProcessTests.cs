namespace Dsh.Session.Persistence.Jsonl.Tests;

using System.Diagnostics;
using Dsh.Session;

/// <summary>
/// 跨进程独占：真的起第二个进程去持锁（上游 <c>lease.two-process.e2e.ts</c> 的最小等价物）。
/// </summary>
/// <remarks>
/// <para>
/// <b>为什么必须跨进程。</b> `C165` 把锁身份从"描述符 `fstat` 对路径 `stat`"退成"路径对路径"，
/// 而"删掉锁文件不会让持有者失去锁"这条**只能在真跨进程时验证**：同一进程里删文件再打开，
/// 走的是同一份共享状态，测出来的绿是假的。
/// </para>
/// <para>
/// <b>子进程为什么用 PowerShell。</b> 本仓还没有"起子进程并和它通信"的测试基建
/// （见 <c>B3.1h2s</c>），而这件事的最小形态只需要"另一个进程用 <c>FileShare.None</c> 打开同一个文件"。
/// PowerShell 一行就够，不必为此新建一个控制台工程。代价：Windows 限定，非 Windows 上一律跳过——
/// 跳过要**说出来**，不能静默通过。
/// </para>
/// </remarks>
public sealed class JsonlLeaseCrossProcessTests
{
    /// <summary>子进程：持有**同一把命名内核信号量**、打印 held、然后边持锁边写心跳。</summary>
    /// <remarks>
    /// <b>必须持信号量，不是持文件。</b> Windows 那条路用的是命名内核信号量
    /// （`WaitForSingleObject`），源码原话是「Windows 那条路根本没有锁文件」——
    /// 让子进程去持 `session.lock` 的文件句柄，测的是一个在 Windows 上不存在的机制
    /// （上一版就是这么错的，于是本进程照样取到了租约）。
    /// 名字用 <see cref="JsonlWriteLease.SemaphoreName"/> 算，保证与被测代码是同一把。
    /// </remarks>
    private static Process StartHolder(string semaphoreName, string beatPath)
    {
        var script =
            "$s=[System.Threading.Semaphore]::new(1,1,'" + semaphoreName.Replace("'", "''") + "');"
            + "if(-not $s.WaitOne(0)){Write-Output 'busy';exit 2};"
            + "Write-Output 'held';"
            + "for($i=1;$i -le 100;$i++){[IO.File]::WriteAllText('" + beatPath.Replace("'", "''") + "',\"$i\");"
            + "Start-Sleep -Milliseconds 200}";
        var start = new ProcessStartInfo("powershell", ["-NoProfile", "-NonInteractive", "-Command", script])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        var process = Process.Start(start) ?? throw new InvalidOperationException("holder did not start");
        // **等它自己说"我持住了"**：靠 `Sleep` 猜时间会变成一个偶发用例。
        var ready = Task.Run(() => process.StandardOutput.ReadLine());
        string? line;
        try
        {
            line = ready.WaitAsync(TimeSpan.FromSeconds(20)).GetAwaiter().GetResult();
        }
        catch (TimeoutException)
        {
            process.Kill(true);
            throw new InvalidOperationException("holder did not report readiness");
        }

        if (line != "held")
        {
            var error = process.StandardError.ReadToEnd();
            process.Kill(true);
            throw new InvalidOperationException($"holder reported [{line}]: {error}");
        }

        return process;
    }

    /// <summary>等心跳序号推进到至少两次，返回读到的最新序号。</summary>
    private static async Task<int> WaitForHeartbeatAsync(string beatPath, int minimum = 2)
    {
        var deadline = Environment.TickCount64 + 15_000;
        var seen = 0;
        while (Environment.TickCount64 < deadline)
        {
            if (File.Exists(beatPath) && int.TryParse(File.ReadAllText(beatPath).Trim(), out var beat))
            {
                seen = Math.Max(seen, beat);
                if (seen >= minimum)
                {
                    return seen;
                }
            }

            await Task.Delay(50);
        }

        return seen;
    }

    [Fact]
    public async Task ASecondProcessCannotAcquireALeaseAnotherProcessHolds()
    {
        using var root = GenerationTempRoot.Create();
        var dir = Path.Combine(root.Path, "cross-process");
        _ = Directory.CreateDirectory(dir);
        var lockPath = Path.Combine(dir, "session.lock");
        var beatPath = Path.Combine(dir, "holder.beat");
        await File.WriteAllBytesAsync(lockPath, []);
        var id = new SessionId("s");
        // **名字必须由被测代码算**：手写一个"看起来一样"的名字，测出来的绿是假的。
        var semaphoreName = JsonlWriteLease.SemaphoreName(lockPath);

        using var holder = StartHolder(semaphoreName, beatPath);
        try
        {
            // **先让子进程自证"此刻仍持有着"**：心跳在推进 = 那个进程还活着并在持锁。
            var beat = await WaitForHeartbeatAsync(beatPath);
            var alive = !holder.HasExited;

            // ① **另一个进程**持着这把锁，本进程拿不到。
            // 争用映射到 `SessionAlreadyOwnedException`（底层是 Windows 的共享冲突，`C165`）。
            SessionAlreadyOwnedException? conflict = null;
            try
            {
                await using var unexpected = await JsonlWriteLease.AcquireAsync(dir, id);
                Assert.Fail(
                    $"从另一个进程持有（alive={alive}, beat={beat}）时本进程仍取到了租约——"
                    + "若 alive=True 且 beat>=2，则排他性不足（产品问题）；否则是我的持有方式无效");
            }
            catch (SessionAlreadyOwnedException error)
            {
                conflict = error;
            }

            Assert.NotNull(conflict);
            // 心跳还在推进：说明整个过程中持有者都活着（"取到锁"不是靠"它已经退出了"）。
            Assert.True(alive);
            Assert.True(beat >= 2);

            // ② **"删掉锁文件不会让持有者失去锁"在 Windows 上没有可观测物。**
            //    Windows 那条路用的是命名信号量，压根没有锁文件可删——`session.lock` 在这里只是一个
            //    普通文件，没有任何进程持有它，所以 `File.Delete` 会成功。上一版把这条当断言，
            //    结果测的是"删一个没人持有的文件"，与判据无关。这条判据**只在 POSIX 上有意义**（`C165`）。
        }
        finally
        {
            if (!holder.HasExited)
            {
                holder.Kill(true);
                _ = holder.WaitForExit(5_000);
            }
        }

        // ③ 持有者退出之后，锁必须能拿到（否则前面那次失败可能只是"路径写错了"）。
        await using var released = await JsonlWriteLease.AcquireAsync(dir, id);
        Assert.NotNull(released);
    }
}
