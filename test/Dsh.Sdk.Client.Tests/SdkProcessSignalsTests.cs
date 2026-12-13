namespace Dsh.Sdk.Client.Tests;

using System.Diagnostics;
using Dsh.Sdk.Client;

/// <summary>
/// §1052 N040 最后一格：上游 <c>child.kill(signal)</c> 的真实 OS 信号语义。
/// </summary>
/// <remarks>
/// Windows 上两个信号名都走 TerminateProcess（Node 的语义），POSIX 上必须把
/// <c>SIGTERM</c>/<c>SIGKILL</c> 解析成 libc <c>kill(2)</c> 的具体信号号并真的发出去。
/// </remarks>
public sealed class SdkProcessSignalsTests
{
    private sealed class RecordingSender : ISdkPosixSignalSender
    {
        public List<(int Pid, string Signal)> Calls { get; } = [];
        public bool Accepted { get; set; } = true;

        public bool Send(int pid, string signal)
        {
            Calls.Add((pid, signal));
            return Accepted;
        }
    }

    [Fact]
    public void SignalNamesResolveToTheExactPosixNumbers()
    {
        Assert.True(SdkSignals.TryResolveNumber("SIGTERM", out var term));
        Assert.Equal(15, term);
        Assert.True(SdkSignals.TryResolveNumber("SIGKILL", out var kill));
        Assert.Equal(9, kill);
        Assert.False(SdkSignals.TryResolveNumber("SIGINT", out var unknown));
        Assert.Equal(0, unknown);
    }

    [Fact]
    public void PosixKillForwardsPidAndTheExactSignalName()
    {
        var sender = new RecordingSender();
        var treeKills = 0;
        var killer = new SdkProcessKiller(4242, sender, () => treeKills++, isWindows: false);

        Assert.True(killer.Kill("SIGTERM"));
        Assert.True(killer.Kill("SIGKILL"));
        Assert.Equal([(4242, "SIGTERM"), (4242, "SIGKILL")], sender.Calls);
        Assert.Equal(0, treeKills);
    }

    [Fact]
    public void PosixKillReportsRefusalWithoutFallingBackToTreeKill()
    {
        var sender = new RecordingSender { Accepted = false };
        var treeKills = 0;
        var killer = new SdkProcessKiller(7, sender, () => treeKills++, isWindows: false);

        Assert.False(killer.Kill("SIGKILL"));
        Assert.Equal([(7, "SIGKILL")], sender.Calls);
        Assert.Equal(0, treeKills);
    }

    [Fact]
    public void WindowsMapsBothSignalsToTheSameForcedTermination()
    {
        var sender = new RecordingSender();
        var treeKills = 0;
        var killer = new SdkProcessKiller(9, sender, () => treeKills++, isWindows: true);

        Assert.True(killer.Kill("SIGTERM"));
        Assert.True(killer.Kill("SIGKILL"));
        Assert.Equal(2, treeKills);
        Assert.Empty(sender.Calls);
    }

    [Fact]
    public void ForcedTerminationFailureIsReportedAsRefused()
    {
        var killer = new SdkProcessKiller(
            1,
            new RecordingSender(),
            () => throw new InvalidOperationException("terminate exploded"),
            isWindows: true);

        Assert.False(killer.Kill("SIGKILL"));
    }

    [Fact]
    public void UnknownSignalIsRefusedBeforeAnyOsCall()
    {
        var sender = new RecordingSender();
        var treeKills = 0;
        var posix = new SdkProcessKiller(1, sender, () => treeKills++, isWindows: false);
        var win = new SdkProcessKiller(1, sender, () => treeKills++, isWindows: true);

        Assert.False(win.Kill("SIGHUP"));
        Assert.Equal(0, treeKills);
        Assert.Empty(sender.Calls);
        // 真发送器也在 P/Invoke 之前拒绝未知名字，不会真的给任何 pid 发 SIGHUP。
        Assert.False(new LibcSdkPosixSignalSender().Send(Environment.ProcessId, "SIGHUP"));
    }

    [Fact]
    public void LibcSenderDeliversTheLiteralSignalToARealChild()
    {
        Assert.SkipWhen(
            OperatingSystem.IsWindows(),
            "POSIX-only: Windows 没有 libc kill，SIGTERM 在 Windows 被映射成 TerminateProcess");

        var dir = Path.Combine(Path.GetTempPath(), "dsh-sig-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var script = Path.Combine(dir, "child.sh");
        var marker = Path.Combine(dir, "marker");
        File.WriteAllText(marker, string.Empty);
        File.WriteAllText(script, """
            #!/bin/sh
            trap 'echo sigterm > "$1"; exit 0' TERM
            while :; do sleep 1; done
            """);

        var start = new ProcessStartInfo("/bin/sh") { UseShellExecute = false };
        start.ArgumentList.Add(script);
        start.ArgumentList.Add(marker);
        using var child = Process.Start(start)
            ?? throw new InvalidOperationException("signal probe child did not start");
        try
        {
            var killer = new SdkProcessKiller(
                child.Id,
                new LibcSdkPosixSignalSender(),
                () => { if (!child.HasExited) child.Kill(entireProcessTree: true); },
                isWindows: false);

            Assert.True(killer.Kill(SdkSignals.Term));
            Assert.True(child.WaitForExit(5000));
            Assert.Contains("sigterm", File.ReadAllText(marker));
        }
        finally
        {
            if (!child.HasExited) child.Kill(entireProcessTree: true);
            Directory.Delete(dir, recursive: true);
        }
    }
}
