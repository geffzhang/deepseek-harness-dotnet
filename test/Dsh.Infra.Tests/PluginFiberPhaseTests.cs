namespace Dsh.Infra.Tests;

public sealed class PluginFiberPhaseTests
{
    [Fact]
    public void T461MapsSetupStatesVerbatim()
    {
        Assert.Equal("pending", PluginFiberPhase.Map(CordisFiberState.Pending));
        Assert.Equal("loading", PluginFiberPhase.Map(CordisFiberState.Loading));
        Assert.Equal("active", PluginFiberPhase.Map(CordisFiberState.Active));
    }

    [Fact]
    public void T462MapsFailureAndUnloadingVerbatim()
    {
        Assert.Equal("failed", PluginFiberPhase.Map(CordisFiberState.Failed));
        Assert.Equal("unloading", PluginFiberPhase.Map(CordisFiberState.Unloading));
    }

    [Fact]
    public void T463DisposedHasNoPublicPhase()
    {
        Assert.Null(PluginFiberPhase.Map(CordisFiberState.Disposed));
    }

    [Fact]
    public void T464UnknownStateIsRejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => PluginFiberPhase.Map((CordisFiberState)99));
    }
}
