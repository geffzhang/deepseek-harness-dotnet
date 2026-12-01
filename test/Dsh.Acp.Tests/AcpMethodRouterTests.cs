namespace Dsh.Acp.Tests;

/// <summary>
/// 方法面路由：注册为 request / notification 的分派，未注册的 fail loud。
/// </summary>
public sealed class AcpMethodRouterTests
{
    [Fact]
    public void T200EveryRegisteredRequestIsClassifiedAsRequest()
    {
        foreach (var method in AcpMethodSurface.ServerRequests)
        {
            Assert.Equal(AcpMessageKind.Request, AcpMethodRouter.Classify(method));
        }
    }

    [Fact]
    public void T201CancelIsClassifiedAsNotification()
    {
        Assert.Equal(AcpMessageKind.Notification, AcpMethodRouter.Classify("session/cancel"));
    }

    [Fact]
    public void T202AnUnregisteredMethodIsMethodNotFound()
    {
        var rejection = Assert.Throws<AcpRequestException>(() => AcpMethodRouter.Classify("session/fork"));

        Assert.Equal(-32601, rejection.Code);
        Assert.Equal("method not found: session/fork", rejection.Message);
    }

    [Fact]
    public void T203AClientNotificationCannotBeRoutedAsAServerMethod()
    {
        foreach (var method in AcpMethodSurface.ClientNotifications)
        {
            var rejection = Assert.Throws<AcpRequestException>(() => AcpMethodRouter.Classify(method));
            Assert.Equal(-32601, rejection.Code);
        }
    }
}
