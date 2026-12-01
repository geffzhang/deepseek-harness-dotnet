namespace Dsh.Acp.Tests;

/// <summary>整桥注册完整性与方法面闭合（上游 <c>index.ts:383-394</c>）。</summary>
public sealed class AcpBridgeRegistrationTests
{
    private static AcpHandlerTable RegisteredTable()
    {
        var table = new AcpHandlerTable();
        AcpBridgeHandlers.Register(table, new AcpSessionRegistry());
        return table;
    }

    [Fact]
    public void T271EveryServerRequestHasAHandler()
    {
        var table = RegisteredTable();

        Assert.All(AcpMethodSurface.ServerRequests, method => Assert.True(
            table.ContainsRequest(method), $"missing request handler: {method}"));
    }

    [Fact]
    public void T272EveryServerNotificationHasAHandler()
    {
        var table = RegisteredTable();

        Assert.All(AcpMethodSurface.ServerNotifications, method => Assert.True(
            table.ContainsNotification(method), $"missing notification handler: {method}"));
    }

    [Fact]
    public void T273NoPrivateMethodIsRegistered()
    {
        var table = RegisteredTable();

        Assert.False(table.ContainsRequest("session/fork"));
        Assert.False(table.ContainsNotification("session/fork"));
        Assert.False(AcpMethodSurface.IsServerRequest("session/fork"));
        Assert.False(AcpMethodSurface.IsServerNotification("session/fork"));
    }

    [Fact]
    public void T274ResponseMethodsAreNotRegisteredAsInboundHandlers()
    {
        var table = RegisteredTable();

        Assert.False(table.ContainsRequest("initialize_response"));
        Assert.False(table.ContainsNotification("initialize_response"));
        Assert.False(AcpMethodSurface.IsServerRequest("initialize_response"));
    }
}
