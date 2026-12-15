namespace Dsh.Desktop.Host.Tests;

using System.Text.Json;
using Dsh.AgentLoop;
using Dsh.Ai;
using Dsh.Cordis;
using Dsh.RemoteAccess;
using Dsh.Rpc;
using Dsh.Rpc.Host;
using Dsh.Sdk;
using Dsh.Session;
using Dsh.Session.Persistence;
using Dsh.TestSupport.Fixtures;

public sealed class DesktopSubagentPromptTests
{
    private const string Png = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jRZkAAAAASUVORK5CYII=";

    [Theory]
    [InlineData("", "UTC", "gateway/bad-request")]
    [InlineData("parent", "Nowhere/Nowhere", "subagent/invalid-time-zone")]
    [InlineData("offline", "Asia/Shanghai", "subagent/parent-unavailable")]
    public async Task RealRpcRejectsBeforeDelivery(string parent, string zone, string expected)
    {
        using var fixture = FileSystemFixture.Create("desktop-prompt");
        var boot = await DesktopHost.StartAsync(fixture.Root, fixture.PathOf("config.json"));
        try
        {
            await using var peer = Peer.Create(boot.Context, new PeerId("peer"), PrincipalKind.Owner);
            var request = JsonSerializer.SerializeToElement(new
            {
                parentSessionId = parent, childSessionId = "child", mode = "continuable", delivery = "queue",
                requestId = "req-1", clientTimeZone = zone, content = new[] { new { type = "text", text = "continue" } },
            });
            var error = await Assert.ThrowsAsync<RemoteInvocationException>(() => Invoke(peer, request));
            Assert.Equal(expected, error.Code);
            var details = JsonElement.Parse(RemoteErrorEnvelope.Of(error).Render()).GetProperty("details");
            if (parent.Length == 0)
            {
                var issue = Assert.Single(details.GetProperty("issues").EnumerateArray());
                Assert.Equal("too_small", issue.GetProperty("code").GetString());
                Assert.Equal("parentSessionId", issue.GetProperty("path")[0].GetString());
            }
            else if (expected == "subagent/invalid-time-zone") Assert.Equal(zone, details.GetProperty("value").GetString());
            else Assert.Equal(parent, details.GetProperty("parentSessionId").GetString());
        }
        finally { await boot.Context.Fiber.DisposeAsync(); }
    }

    private static Task<RemoteEncodedResult> Invoke(Peer peer, JsonElement request, CancellationToken token = default) =>
        SubagentPromptRemote.DispatchAsync(peer, "subagents/prompt", new Dictionary<string, JsonElement> { ["request"] = request }, token);

    [Theory]
    [InlineData("owner", null)]
    [InlineData("guest", null)]
    [InlineData("invalid-base64", "subagent/attachment-invalid")]
    [InlineData("text-model", "subagent/attachment-invalid")]
    [InlineData("desktop-adapter", "subagent/attachment-invalid")]
    [InlineData("ungranted", "remote-access/denied")]
    [InlineData("reference", "gateway/bad-request")]
    [InlineData("cancel", "gateway/cancelled")]
    [InlineData("wrong-parent", "subagent/unauthorized")]
    [InlineData("no-descriptor", "subagent/not-resumable")]
    [InlineData("too-many", "subagent/attachment-invalid")]
    [InlineData("missing-store", "gateway/internal")]
    [InlineData("draining", "subagent/delivery-unavailable")]
    [InlineData("bad-mode", "gateway/bad-request")]
    [InlineData("bad-delivery", "gateway/bad-request")]
    [InlineData("bad-id", "gateway/bad-request")]
    public async Task ColdChildLogMatchesRpcOutcome(string scenario, string? failure)
    {
        using var fixture = FileSystemFixture.Create("prompt-log");
        var access = new RemoteAccessDecider();
        if (scenario == "guest")
            access.Register(new() { PrincipalKind = PrincipalKind.Guest, Bindings = () => [new() {
                Role = new() { Name = "prompt", ResourceKind = "global", Actions = ["subagents/prompt"] },
                Resource = RemoteAccessResource.Global,
            }] });
        var boot = await DesktopHost.StartAsync(fixture.Root, fixture.PathOf("config.json"), new()
        {
            RemoteAccess = access,
            PersistenceRoot = fixture.PathOf("sessions"), LlmAdapters = [new("mock", scenario == "desktop-adapter"
                ? new OpenAiCompatibleLlmAdapter("http://127.0.0.1:1", "mock", "test") : new Adapter(scenario == "text-model"))],
        });
        var ctx = boot.Context;
        try
        {
            await using var peer = scenario is "guest" or "ungranted" ? Peer.CreateGuest(ctx, new("peer"), new GuestPrincipal("trusted"))
                : Peer.Create(ctx, new("peer"), PrincipalKind.Owner);
            var parent = await ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!.CreateAsync(ctx, new() { SessionId = new("parent") });
            var store = ctx.Get<SessionPersistence>(SessionPersistence.ServiceName)!;
            var child = new SessionId("child");
            await SeedChildAsync(store, child, scenario == "wrong-parent" ? new("other") : parent.Agent.Id,
                fixture.Root, scenario != "no-descriptor");
            var content = new List<object> { new { type = "text", text = "start" } };
            if (scenario is "guest" or "invalid-base64" or "text-model" or "desktop-adapter" or "too-many" or "missing-store")
                for (int i = 0; i < (scenario == "too-many" ? 21 : 2); i++)
                    content.Add(new { type = "image", mediaType = "image/png", name = $"{i}.png",
                        data = i == 1 && scenario == "invalid-base64" ? "bad!" : Png });
            if (scenario == "reference") content.Add(new { type = "image", attachment = new { attachmentId = "forged" } });
            content.Add(new { type = "text", text = "end" });
            if (scenario is "missing-store" or "owner") ctx.SetService(SdkDirectoryImageStore.ServiceName, null);
            if (scenario == "draining")
                await ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!.DrainDescendantsAsync([parent.Agent]);
            var request = JsonSerializer.SerializeToElement(new { requestId = "request-1", clientTimeZone = "Asia/Chongqing",
                principal = new { kind = "guest", guest = "forged" }, parentSessionId = "parent",
                childSessionId = scenario == "bad-id" ? (object)17 : "child",
                mode = scenario == "bad-mode" ? "one-shot" : "continuable",
                delivery = scenario switch { "guest" => "steer", "bad-delivery" => "auto", _ => "queue" }, content });
            var sending = Invoke(peer, request, new CancellationToken(scenario == "cancel"));
            string? receipt = null;
            if (failure is null)
            {
                var result = JsonElement.Parse((await sending).ValueJson);
                Assert.Equal("messageId", Assert.Single(result.EnumerateObject()).Name);
                receipt = result.GetProperty("messageId").GetString();
                Assert.NotEqual("request-1", receipt);
            }
            else
            {
                var error = await Assert.ThrowsAsync<RemoteInvocationException>(() => sending);
                Assert.Equal(failure, error.Code);
                if (scenario == "missing-store") Assert.Equal("subagent prompt failed", error.Message);
                if (scenario == "bad-id") Assert.Equal("invalid_type", error.Details!["issues"]![0]!["code"]!.GetValue<string>());
                if (scenario is "bad-mode" or "bad-delivery") Assert.Equal("invalid_value", error.Details!["issues"]![0]!["code"]!.GetValue<string>());
                if (failure == "subagent/attachment-invalid")
                {
                    var (reason, message) = scenario switch
                    {
                        "text-model" or "desktop-adapter" => ("MODEL_DOES_NOT_SUPPORT_IMAGES", "Model \"mock\" does not support image input."),
                        "too-many" => ("TOO_MANY_IMAGES", "Image batch exceeds the configured image-count limit."),
                        _ => ("INVALID_IMAGE_BASE64", "Image upload is not canonical base64."),
                    };
                    Assert.True(JsonElement.DeepEquals(JsonSerializer.SerializeToElement(new { code = failure, message, details = new { reason } }),
                        JsonElement.Parse(RemoteErrorEnvelope.Of(error).Render())));
                }
            }
            await ctx.Get<ISubagentWaiter>(SubagentWaiter.ServiceName)!.WaitForChildrenAsync(parent.Agent).WaitAsync(TimeSpan.FromSeconds(10));
            await parent.Dispose();
            var log = await store.OpenAsync(child, SessionAccess.Read);
            try
            {
                var insertions = (await log.ReadAsync()).Events.OfType<AgentInboxSplicedEvent>().Where(e => e.Inserted.Count > 0);
                if (failure is not null)
                {
                    Assert.Empty(insertions);
                    if (scenario is "too-many" or "invalid-base64")
                        Assert.Empty(Directory.GetFiles(Path.Combine(fixture.Root, ".sdk", "images")));
                    return;
                }
                var splice = Assert.Single(insertions);
                Assert.Equal(scenario == "guest" ? InboxTarget.NextStep : InboxTarget.NextTurn, splice.Target);
                var message = Assert.Single(splice.Inserted);
                Assert.Equal(message.Id.Value, receipt);
                var source = Assert.IsType<BrowserPromptSource>(message.Source);
                Assert.Equal("request-1", source.RpcId);
                Assert.Equal("Asia/Shanghai", source.ClientTimeZone);
                Assert.Equal("start", Assert.IsType<TextBlock>(message.Content[0]).Text);
                Assert.Equal("end", Assert.IsType<TextBlock>(message.Content[^1]).Text);
                if (scenario == "guest")
                {
                    Assert.Equal("trusted", source.Principal!.Value.GetProperty("guest").GetString());
                    Assert.Equal(4, message.Content.Count);
                    for (int i = 0; i < 2; i++)
                    {
                        var image = Assert.IsType<ImageBlock>(message.Content[i + 1]).Attachment;
                        Assert.Equal($"{i}.png", image.Name);
                        Assert.StartsWith("sha256:", image.AttachmentId.Value);
                        var path = Path.Combine(fixture.Root, ".sdk", "images", image.AttachmentId.Value[7..] + ".png");
                        Assert.Equal(Convert.FromBase64String(Png), await File.ReadAllBytesAsync(path));
                    }
                }
                else { Assert.Null(source.Principal); Assert.Equal(2, message.Content.Count); }
            }
            finally { await log.CloseAsync(); }
        }
        finally { await ctx.Fiber.DisposeAsync(); }
    }

    /// <summary>
    /// 内联的 <c>BrowserZones</c> 别名表经真 RPC 解析成规范名（<c>§1065</c>：嵌入资源改编译期常量的行为等价判据）。
    /// </summary>
    /// <remarks>
    /// 这几组别名故意跨表头、表中、表尾取样：<c>Europe/Kyiv→Europe/Kiev</c> 是改名（本仓钉旧名），
    /// <c>America/Argentina/ComodRivadavia→America/Catamarca</c> 验证多段 alias 落到短规范名，
    /// <c>Etc/GMT+1</c> 验证带符号的名字仍是合法身份。任一行丢失或写错都会在这里红，
    /// 而不再依赖"某个随机测试恰好用了那个时区"。
    /// </remarks>
    [Theory]
    [InlineData("Europe/Kyiv", "Europe/Kiev")]
    [InlineData("America/Argentina/ComodRivadavia", "America/Catamarca")]
    [InlineData("Africa/Timbuktu", "Africa/Bamako")]
    [InlineData("Etc/GMT+1", "Etc/GMT+1")]
    [InlineData("UTC", "UTC")]
    public async Task InlinedZoneAliasesResolveThroughRealRpc(string alias, string canonical)
    {
        using var fixture = FileSystemFixture.Create("zone-alias");
        var boot = await DesktopHost.StartAsync(fixture.Root, fixture.PathOf("config.json"), new()
        {
            PersistenceRoot = fixture.PathOf("sessions"),
            LlmAdapters = [new("mock", new Adapter(false))],
        });
        var ctx = boot.Context;
        try
        {
            await using var peer = Peer.Create(ctx, new PeerId("peer"), PrincipalKind.Owner);
            var parent = await ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!.CreateAsync(ctx, new() { SessionId = new("parent") });
            var store = ctx.Get<SessionPersistence>(SessionPersistence.ServiceName)!;
            var child = new SessionId("child");
            await SeedChildAsync(store, child, parent.Agent.Id, fixture.Root, true);
            var request = JsonSerializer.SerializeToElement(new
            {
                requestId = "zone-req", clientTimeZone = alias, parentSessionId = "parent", childSessionId = "child",
                mode = "continuable", delivery = "queue", content = new[] { new { type = "text", text = "continue" } },
            });
            var result = JsonElement.Parse((await Invoke(peer, request)).ValueJson);
            Assert.Equal("messageId", Assert.Single(result.EnumerateObject()).Name);
            await ctx.Get<ISubagentWaiter>(SubagentWaiter.ServiceName)!.WaitForChildrenAsync(parent.Agent).WaitAsync(TimeSpan.FromSeconds(10));
            await parent.Dispose();
            var log = await store.OpenAsync(child, SessionAccess.Read);
            try
            {
                var splice = Assert.Single((await log.ReadAsync()).Events.OfType<AgentInboxSplicedEvent>(), e => e.Inserted.Count > 0);
                Assert.Equal(canonical, Assert.IsType<BrowserPromptSource>(Assert.Single(splice.Inserted).Source).ClientTimeZone);
            }
            finally { await log.CloseAsync(); }
        }
        finally { await ctx.Fiber.DisposeAsync(); }
    }

    private static async Task SeedChildAsync(SessionPersistence store, SessionId child, SessionId parent, string root, bool continuable)
    {
        var seed = await store.CreateAsync(new SessionHeader
        {
            Id = child, ParentSession = parent, CreatedAt = 1, IsSeeded = false, Cwd = root,
        }, new(0));
        try
        {
            if (continuable)
                await seed.AppendAsync([new UnknownSessionEvent(SubagentDescriptors.EventType, new Dictionary<string, object?>
                {
                    ["version"] = 3, ["mode"] = "continuable", ["label"] = "work", ["provider"] = "local",
                    ["agentProvider"] = "mock", ["agentModel"] = "mock",
                }) { Seq = new(0), Time = 1 }]);
            else await seed.AppendAsync([new SessionEndSeedEvent(Inherited: false) { Seq = new(0), Time = 1 }]);
        }
        finally { await seed.CloseAsync(); }
    }

    [Theory]
    [InlineData("DRAINING", "subagent/delivery-unavailable", "subagent follow-up is temporarily unavailable")]
    [InlineData("ACTIVATION_CLOSING", "subagent/delivery-unavailable", "subagent follow-up is temporarily unavailable")]
    [InlineData("ACTIVATION_LIMIT_REACHED", "subagent/delivery-unavailable", "subagent follow-up is temporarily unavailable")]
    [InlineData("CONTINUATION_UNAVAILABLE", "subagent/delivery-unavailable", "subagent follow-up is temporarily unavailable")]
    [InlineData("PERSISTENCE_UNAVAILABLE", "subagent/delivery-unavailable", "subagent follow-up is temporarily unavailable")]
    [InlineData("NOT_RESUMABLE", "subagent/not-resumable", "subagent cannot be resumed")]
    [InlineData("UNAUTHORIZED", "subagent/unauthorized", "subagent does not belong to this parent")]
    [InlineData("CANCELLED", "gateway/cancelled", "subagent prompt was cancelled")]
    [InlineData("NOT_RESUMABLE", "gateway/cancelled", "subagent prompt was cancelled", true)]
    [InlineData("NO_PROVIDER", "gateway/internal", "subagent prompt failed")]
    [InlineData("INPUT_CLOSED", "gateway/internal", "subagent prompt failed")]
    [InlineData("NOT_CONTINUABLE", "gateway/internal", "subagent prompt failed")]
    public async Task AdmissionRefusalsHaveStableWireEnvelopes(string reason, string code, string message, bool cancel = false)
    {
        using var fixture = FileSystemFixture.Create("prompt-refusal");
        using var cts = new CancellationTokenSource();
        var cause = new SubagentError("private provider diagnostic", reason);
        var boot = await DesktopHost.StartAsync(fixture.Root, fixture.PathOf("config.json"), new()
        {
            PersistenceRoot = fixture.PathOf("sessions"),
            LlmAdapters = [new("mock", new Adapter(false, () =>
            {
                if (cancel) cts.Cancel();
                throw cause;
            }))],
        });
        var ctx = boot.Context;
        try
        {
            await using var peer = Peer.Create(ctx, new("peer"), PrincipalKind.Owner);
            var parent = await ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!.CreateAsync(ctx, new() { SessionId = new("parent") });
            var store = ctx.Get<SessionPersistence>(SessionPersistence.ServiceName)!;
            var child = new SessionId("child");
            await SeedChildAsync(store, child, parent.Agent.Id, fixture.Root, true);
            var request = JsonSerializer.SerializeToElement(new { requestId = "req", parentSessionId = parent.Agent.Id.Value,
                childSessionId = child.Value, mode = "continuable", delivery = "queue",
                content = new[] { new { type = "image", data = Png, mediaType = "image/png" } } });
            var error = await Assert.ThrowsAsync<RemoteInvocationException>(() => Invoke(peer, request, cts.Token));
            Assert.Same(cause, error.InnerException);
            var details = new Dictionary<string, string>();
            if (code.StartsWith("subagent/", StringComparison.Ordinal)) details.Add("childSessionId", child.Value);
            Assert.True(JsonElement.DeepEquals(JsonSerializer.SerializeToElement(new { code, message, details }),
                JsonElement.Parse(RemoteErrorEnvelope.Of(error).Render())));
            await parent.Dispose();
            var log = await store.OpenAsync(child, SessionAccess.Read);
            try { Assert.Empty((await log.ReadAsync()).Events.OfType<AgentInboxSplicedEvent>().SelectMany(e => e.Inserted)); }
            finally { await log.CloseAsync(); }
        }
        finally { await ctx.Fiber.DisposeAsync(); }
    }

    private sealed class Adapter(bool textOnly, Action? onResolve = null) : LlmAdapter
    {
        public override Task<LlmResolvedModelInfo> ResolveModelAsync(string provider, string model,
            CancellationToken signal = default)
        {
            onResolve?.Invoke();
            return Task.FromResult(new LlmResolvedModelInfo
            { Provider = provider, Id = model, Name = model, InputModalities = textOnly ? [ModelModality.Text] : [ModelModality.Text, ModelModality.Image] });
        }

        public override async IAsyncEnumerable<StreamChunk> StreamAsync(GenerateOptions options)
        {
            await Task.Yield();
            yield return new FinishChunk(StopFinish.Instance);
        }
    }
}
