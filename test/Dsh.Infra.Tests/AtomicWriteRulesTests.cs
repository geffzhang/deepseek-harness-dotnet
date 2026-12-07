namespace Dsh.Infra.Tests;

public sealed class AtomicWriteRulesTests
{
    [Fact]
    public void T509WindowsRenameRetriesAreBoundedAndBackedOff()
    {
        Assert.True(AtomicWriteRules.IsTransientWindowsRenameError(true, "EACCES"));
        Assert.True(AtomicWriteRules.IsTransientWindowsRenameError(true, "EBUSY"));
        Assert.True(AtomicWriteRules.IsTransientWindowsRenameError(true, "EPERM"));
        Assert.False(AtomicWriteRules.IsTransientWindowsRenameError(true, "ENOENT"));
        Assert.False(AtomicWriteRules.IsTransientWindowsRenameError(false, "EBUSY"));

        Assert.Equal([20, 40, 80, 160, 200, 200, 200, 200], AtomicWriteRules.RenameRetryDelays());
        Assert.Equal(8, AtomicWriteRules.RenameRetryLimit);
        Assert.Equal(2000, AtomicWriteRules.DefaultLockWaitMs);
    }

    [Fact]
    public void T510LockContentionNeedsEexistOrVerifiedEperm()
    {
        Assert.True(AtomicWriteRules.IsLockContention("EEXIST", false));
        Assert.True(AtomicWriteRules.IsLockContention("EPERM", true));
        Assert.False(AtomicWriteRules.IsLockContention("EPERM", false));
        Assert.False(AtomicWriteRules.IsLockContention("ENOENT", true));
        Assert.False(AtomicWriteRules.IsLockContention(null, true));
    }

    [Fact]
    public void T511DeadHolderNeedsAWellFormedPidAndEsrchProbe()
    {
        Assert.True(AtomicWriteRules.HolderExited("4242\n", 7, _ => "ESRCH"));
        Assert.False(AtomicWriteRules.HolderExited("4242\n", 7, _ => "EPERM"));
        Assert.False(AtomicWriteRules.HolderExited("4242\n", 7, _ => null));
        Assert.False(AtomicWriteRules.HolderExited("7\n", 7, _ => "ESRCH"));
        Assert.False(AtomicWriteRules.HolderExited("0\n", 7, _ => "ESRCH"));
        Assert.False(AtomicWriteRules.HolderExited("2147483648\n", 7, _ => "ESRCH"));
        Assert.False(AtomicWriteRules.HolderExited("4242", 7, _ => "ESRCH"));
        Assert.False(AtomicWriteRules.HolderExited("42x2\n", 7, _ => "ESRCH"));
    }

    [Fact]
    public void T512TempSiblingStaysNextToTheTarget()
    {
        Assert.Equal("settings.json.0123456789ab.tmp",
            AtomicWriteRules.TempName("settings.json", "0123456789ab"));
    }
}
