namespace Dsh.Acp.Tests;

using System.Text.Json.Nodes;

/// <summary>
/// 处理器注册与分派（上游 <c>index.ts:383-394</c> 的注册点）。
/// </summary>
public sealed class AcpHandlerTableTests
{
    [Fact]
    public async Task T204EveryRegisteredRequestCanDispatchItsHandler()
    {
        var table = new AcpHandlerTable();
        var seen = new List<string>();
        foreach (var method in AcpMethodSurface.ServerRequests)
        {
            table.OnRequest(method, (_, _) =>
            {
                seen.Add(method);
                return Task.FromResult<JsonNode?>(new JsonObject { ["handled"] = method });
            });
        }

        foreach (var method in AcpMethodSurface.ServerRequests)
        {
            var result = await table.DispatchAsync(method, []);
            Assert.Equal(method, result!["handled"]!.GetValue<string>());
        }

        Assert.Equal(AcpMethodSurface.ServerRequests, seen);
    }

    [Fact]
    public async Task T205ANotificationRunsItsHandlerAndReturnsNoResponse()
    {
        var table = new AcpHandlerTable();
        JsonObject? received = null;
        table.OnNotification("session/cancel", parameters => received = parameters);

        var result = await table.DispatchAsync("session/cancel", new JsonObject { ["reason"] = "user" });

        Assert.Null(result);
        Assert.Equal("user", received!["reason"]!.GetValue<string>());
    }

    [Fact]
    public void T206HandlersCannotBeRegisteredOnTheWrongMethodKind()
    {
        var table = new AcpHandlerTable();

        Assert.Throws<AcpRequestException>(() =>
            table.OnRequest("session/cancel", (_, _) => Task.FromResult<JsonNode?>(null)));
        Assert.Throws<AcpRequestException>(() =>
            table.OnNotification("session/prompt", _ => { }));
    }

    [Fact]
    public async Task T207ARegisteredMethodWithoutAHandlerFailsLoud()
    {
        var table = new AcpHandlerTable();

        var rejection = await Assert.ThrowsAsync<AcpRequestException>(
            () => table.DispatchAsync("initialize", []));

        Assert.Equal(-32601, rejection.Code);
    }
}
