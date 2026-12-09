namespace Dsh.Infra.Tests;

public sealed class CompositionGuardTests
{
    [Fact]
    public void T785BlocksEveryEventWhileComposing()
    {
        var guard = new CompositionGuard();
        guard.Start();
        Assert.True(guard.Guards());
        Assert.True(guard.Guards());
    }

    [Fact]
    public void T786ConsumesTheLateClosingKeydownOnce()
    {
        var guard = new CompositionGuard();
        guard.Start();
        guard.End();
        Assert.True(guard.Guards());
        Assert.False(guard.Guards());
    }

    [Fact]
    public void T787ReleaseClearsTheLateClosingKeydown()
    {
        var guard = new CompositionGuard();
        guard.End();
        guard.Release();
        Assert.False(guard.Guards());
    }

    [Fact]
    public void T788HonorsEngineFlagsButBlurDropsLocalState()
    {
        var guard = new CompositionGuard();
        Assert.True(guard.Guards(isComposing: true));
        Assert.True(guard.Guards(keyCode: 229));
        Assert.False(guard.Guards());

        guard.Start();
        guard.Blur();
        Assert.False(guard.Guards());

        guard.End();
        guard.Blur();
        Assert.False(guard.Guards());
    }
}
