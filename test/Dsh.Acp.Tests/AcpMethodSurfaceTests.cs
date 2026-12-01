namespace Dsh.Acp.Tests;

/// <summary>
/// ACP 方法面（上游 <c>index.ts:383-394</c>、SDK 1.4.0 的 methods 常量）。
/// </summary>
public sealed class AcpMethodSurfaceTests
{
    [Fact]
    public void T196TheBridgeRegistersExactlyEightRequestsInOrder()
    {
        Assert.Equal(
            [
                "initialize",
                "authenticate",
                "session/new",
                "session/list",
                "session/resume",
                "session/close",
                "session/set_config_option",
                "session/prompt",
            ],
            AcpMethodSurface.ServerRequests);
    }

    [Fact]
    public void T197CancelIsANotificationNotARequest()
    {
        Assert.Equal(["session/cancel"], AcpMethodSurface.ServerNotifications);
        Assert.True(AcpMethodSurface.IsServerNotification("session/cancel"));
        Assert.False(AcpMethodSurface.IsServerRequest("session/cancel"));
        Assert.True(AcpMethodSurface.IsServerRequest("session/prompt"));
    }

    [Fact]
    public void T198ClientNotificationsAreOnlyUpdateAndPermission()
    {
        Assert.Equal(["session/update", "session/request_permission"], AcpMethodSurface.ClientNotifications);
    }

    [Fact]
    public void T199UnregisteredSdkMethodsAreNotAdvertised()
    {
        string[] unregistered =
        [
            "providers/list",
            "session/fork",
            "session/delete",
            "mcp/message",
            "session/load",
        ];

        foreach (var method in unregistered)
        {
            Assert.False(AcpMethodSurface.IsServerRequest(method));
            Assert.False(AcpMethodSurface.IsServerNotification(method));
        }
    }
}
