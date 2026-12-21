namespace Dsh.Acp.Tests;

using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Dsh.AgentLoop;
using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Sdk.Protocol;
using Dsh.SystemPrompt;
using Dsh.Session;

// 命名空间与类名冲突消歧。
using SessionEntity = Dsh.Session.Session;

/// <summary>
/// 生产装配端到端判据：把此前零生产消费者的三个孤岛接到真实路径后，
/// 判据终于能跑到"真的读回字节 / 真的串行投影 / 真的排空 drainer"上。
/// </summary>
/// <remarks>
/// <para>
/// C068：真实目录图片读回（<see cref="AcpDirectoryImageStore"/>）按 durable 引用读回字节、
/// 验 sha256、复算 PNG header 逐字段比对；<see cref="AcpAssistantContent.AssistantBlockToAcpAsync"/>
/// 走它产出 image wire —— <see cref="ImageAttachmentRef"/> 由此有了第二个真实消费者。
/// </para>
/// <para>
/// 装配：<see cref="AcpOutputTail"/> 逐块投影真 <see cref="AssistantMessageEvent"/>，
/// image 块真实读回；串行尾在卸载前排空；<c>descendantDrainer</c> 按 owned session 取回真
/// <see cref="IAgent"/> 再排空。
/// </para>
/// </remarks>
public sealed class AcpProductionBridgeTests
{
    // ---- 真 PNG 夹具：合法 1x1 PNG，IHDR 宽高与摘要都由字节算出 ----
    private static byte[] MakePng(int width, int height)
    {
        var bytes = new byte[24 + 12];
        byte[] signature = [137, 80, 78, 71, 13, 10, 26, 10];
        signature.CopyTo(bytes, 0);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(8, 4), 13);
        Encoding.ASCII.GetBytes("IHDR").CopyTo(bytes, 12);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(16, 4), (uint)width);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(20, 4), (uint)height);
        // CRC 对 readImage 不走校验（只核 IHDR 宽高 + 摘要），留零不影响被判字段。
        return bytes;
    }

    private static (string Root, ImageAttachmentRef Ref) WriteImage(byte[] png, int width, int height)
    {
        var root = Path.Combine(Path.GetTempPath(), "acp-img-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var digest = Convert.ToHexStringLower(SHA256.HashData(png));
        File.WriteAllBytes(Path.Combine(root, digest + ".png"), png);
        var reference = new ImageAttachmentRef(
            new AttachmentId("sha256:" + digest), ImageMediaType.Png, png.LongLength, width, height);
        return (root, reference);
    }

    private static AssistantMessageEvent AssistantEvent(params ContentBlock[] content) =>
        new(
            1, 1,
            new AssistantMessage(new MessageId("m-1"), content, new ModelMessageSource("mock", "mock")),
            [], null)
        {
            SurfaceOp = SurfaceOp.Append,
        };

    // ---- C068 真实读回 ----

    [Fact]
    public async Task RealImageStoreReadsBackVerifiedBytesAndProjectsToImageWire()
    {
        var png = MakePng(1, 1);
        var (root, reference) = WriteImage(png, 1, 1);
        try
        {
            var store = new AcpDirectoryImageStore(root);
            var services = new AcpDeliveryServices(true, store.ReadImage);
            var block = new ImageBlock(reference);

            var projected = await AcpAssistantContent.AssistantBlockToAcpAsync(block, services);

            var image = Assert.IsType<AcpImagePromptBlock>(projected);
            Assert.Equal(Convert.ToBase64String(png), image.Data);
            Assert.Equal("image/png", image.MimeType);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData(AcpAttachmentReadFailureKind.NotFound)]
    [InlineData(AcpAttachmentReadFailureKind.Corrupt)]
    [InlineData(AcpAttachmentReadFailureKind.InvalidReference)]
    public async Task RealImageStoreRejectsMissingCorruptAndMalformedRef(AcpAttachmentReadFailureKind kind)
    {
        var png = MakePng(1, 1);
        var (root, reference) = WriteImage(png, 1, 1);
        try
        {
            ImageAttachmentRef target = kind switch
            {
                AcpAttachmentReadFailureKind.NotFound =>
                    reference with { AttachmentId = new AttachmentId("sha256:" + new string('0', 64)) },
                AcpAttachmentReadFailureKind.InvalidReference =>
                    reference with { AttachmentId = new AttachmentId("not-a-digest") },
                _ => reference with { Width = 2 }, // 摘要对但 metadata 不符 → Corrupt
            };
            var store = new AcpDirectoryImageStore(root);

            // 真实读回失败被投影层包成 internal 内容错误，因果链保留在 InnerException。
            var error = await Assert.ThrowsAsync<AcpContentException>(
                () => AcpAssistantContent.AssistantBlockToAcpAsync(
                    new ImageBlock(target), new AcpDeliveryServices(true, store.ReadImage)).AsTask());

            Assert.Equal(AcpContentFailureKind.Internal, error.Kind);
            var readError = Assert.IsType<AcpAttachmentReadException>(error.InnerException);
            Assert.Equal(kind, readError.Kind);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    // ---- 装配：输出尾逐块投影，image 真实读回 ----

    [Fact]
    public async Task OutputTailProjectsTextAndRealImageInBlockOrder()
    {
        var png = MakePng(1, 1);
        var (root, reference) = WriteImage(png, 1, 1);
        try
        {
            var store = new AcpDirectoryImageStore(root);
            var frames = new List<JsonObject>();
            var tail = new AcpOutputTail(
                (_, update) => frames.Add(update),
                new AcpDeliveryServices(true, store.ReadImage));

            await tail.DeliverAsync("s-1", AssistantEvent(
                new TextBlock("hello"),
                new ImageBlock(reference),
                new TextBlock("world")));

            Assert.Equal(3, frames.Count);
            Assert.Equal("agent_message_chunk", frames[0]["sessionUpdate"]!.GetValue<string>());
            Assert.Equal("hello", frames[0]["content"]!["text"]!.GetValue<string>());
            Assert.Equal("image", frames[1]["content"]!["type"]!.GetValue<string>());
            Assert.Equal(Convert.ToBase64String(png), frames[1]["content"]!["data"]!.GetValue<string>());
            Assert.Equal("world", frames[2]["content"]!["text"]!.GetValue<string>());
            Assert.Null(tail.FirstError);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task OutputTailDrainWaitsForQueuedDelivery()
    {
        // 用真实异步边界（readImage 委托）模拟在途投递：不阻塞任何线程。
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var delivery = new AcpDeliveryServices(true, async _ =>
        {
            started.TrySetResult();
            await release.Task.ConfigureAwait(false);
            return new AcpStoredImage(
                new ImageAttachmentRef(
                    new AttachmentId("sha256:" + new string('0', 64)), ImageMediaType.Png, 0, 0, 0),
                []);
        });
        var tail = new AcpOutputTail((_, _) => { }, delivery);
        var pngRef = new ImageAttachmentRef(
            new AttachmentId("sha256:" + new string('0', 64)), ImageMediaType.Png, 0, 0, 0);

        _ = tail.DeliverAsync("s-1", AssistantEvent(new ImageBlock(pngRef)));
        await started.Task.WaitAsync(TimeSpan.FromSeconds(2));
        var drain = tail.DrainAsync();
        Assert.False(drain.IsCompleted);

        release.TrySetResult();
        await drain.WaitAsync(TimeSpan.FromSeconds(2));
    }

    [Fact]
    public async Task OutputTailSerializesToolCallBetweenAssistantAndToolResult()
    {
        var frames = new List<(string SessionId, JsonObject Update)>();
        var tail = new AcpOutputTail((id, update) => frames.Add((id, update)));

        await tail.DeliverAsync("s-1", AssistantEvent(new TextBlock("before")));
        await tail.DeliverToolCallAsync(
            "s-1", new ToolCallEvent(1, 1, new ToolCallId("call-1"), "search", "{\"query\":\"dsh\"}"));
        await tail.DeliverToolResultAsync(
            "s-1",
            new ToolResultEvent(
                1, 1,
                new ToolResultMessage(
                    new MessageId("m-result"), [new TextBlock("found")],
                    new ToolCallId("call-1"), isError: false))
            {
                SurfaceOp = SurfaceOp.Append,
            });
        await tail.DrainAsync();

        Assert.Equal(3, frames.Count);
        Assert.All(frames, frame => Assert.Equal("s-1", frame.SessionId));
        Assert.Equal("agent_message_chunk", frames[0].Update["sessionUpdate"]!.GetValue<string>());
        Assert.Equal("tool_call", frames[1].Update["sessionUpdate"]!.GetValue<string>());
        Assert.Equal("call-1", frames[1].Update["toolCallId"]!.GetValue<string>());
        Assert.Equal("search", frames[1].Update["title"]!.GetValue<string>());
        Assert.Equal("other", frames[1].Update["kind"]!.GetValue<string>());
        Assert.Equal("in_progress", frames[1].Update["status"]!.GetValue<string>());
        Assert.Equal("dsh", frames[1].Update["rawInput"]!["query"]!.GetValue<string>());
        Assert.Equal("tool_call_update", frames[2].Update["sessionUpdate"]!.GetValue<string>());
        Assert.Null(tail.FirstError);
    }

    [Fact]
    public async Task OutputTailToolCallKeepsMalformedRawInputAndContainsFailure()
    {
        var frames = new List<(string SessionId, JsonObject Update)>();
        var tail = new AcpOutputTail((id, update) => frames.Add((id, update)));
        await tail.DeliverToolCallAsync(
            "s-1", new ToolCallEvent(1, 1, new ToolCallId("call-bad"), "broken", "{"));
        await tail.DrainAsync();

        var call = Assert.Single(frames);
        Assert.Equal("tool_call", call.Update["sessionUpdate"]!.GetValue<string>());
        Assert.Equal("call-bad", call.Update["toolCallId"]!.GetValue<string>());
        Assert.Equal("{", call.Update["rawInput"]!.GetValue<string>());
        Assert.Null(tail.FirstError);

        // 通知抛错按上游 .catch(warn) 吞掉：不阻断后续投递，失败留在 FirstError。
        var contained = new List<JsonObject>();
        var failing = new AcpOutputTail((_, update) =>
        {
            if (update["sessionUpdate"]?.GetValue<string>() == "tool_call")
            {
                throw new InvalidOperationException("notify boom");
            }

            contained.Add(update);
        });
        await failing.DeliverToolCallAsync(
            "s-1", new ToolCallEvent(1, 1, new ToolCallId("call-fail"), "search", "{}"));
        await failing.DeliverAsync("s-1", AssistantEvent(new TextBlock("still delivered")));
        await failing.DrainAsync();

        Assert.Equal("notify boom", failing.FirstError);
        var after = Assert.Single(contained);
        Assert.Equal("agent_message_chunk", after["sessionUpdate"]!.GetValue<string>());
        Assert.Equal("still delivered", after["content"]!["text"]!.GetValue<string>());
    }

    [Fact]
    public async Task OutputTailQueuesToolCallBehindPendingAssistantDelivery()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var delivery = new AcpDeliveryServices(true, async _ =>
        {
            started.TrySetResult();
            await release.Task.ConfigureAwait(false);
            return new AcpStoredImage(
                new ImageAttachmentRef(
                    new AttachmentId("sha256:" + new string('0', 64)), ImageMediaType.Png, 0, 0, 0),
                []);
        });
        var frames = new List<JsonObject>();
        var tail = new AcpOutputTail((_, update) => frames.Add(update), delivery);
        var pngRef = new ImageAttachmentRef(
            new AttachmentId("sha256:" + new string('0', 64)), ImageMediaType.Png, 0, 0, 0);

        var assistant = tail.DeliverAsync("s-1", AssistantEvent(new ImageBlock(pngRef)));
        await started.Task.WaitAsync(TimeSpan.FromSeconds(2));
        var toolCall = tail.DeliverToolCallAsync(
            "s-1", new ToolCallEvent(1, 1, new ToolCallId("call-1"), "search", "{\"q\":1}"));

        Assert.False(toolCall.IsCompleted);
        Assert.Empty(frames);

        release.TrySetResult();
        await Task.WhenAll(assistant, toolCall).WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(2, frames.Count);
        Assert.Equal("agent_message_chunk", frames[0]["sessionUpdate"]!.GetValue<string>());
        Assert.Equal("image", frames[0]["content"]!["type"]!.GetValue<string>());
        Assert.Equal("tool_call", frames[1]["sessionUpdate"]!.GetValue<string>());
        Assert.Equal(1, frames[1]["rawInput"]!["q"]!.GetValue<int>());
    }

    [Fact]
    public async Task OutputTailProjectsToolResultImageAndContainsMissingStoreFailure()
    {
        var png = MakePng(1, 1);
        var (root, reference) = WriteImage(png, 1, 1);
        try
        {
            var store = new AcpDirectoryImageStore(root);
            var frames = new List<JsonObject>();
            var tail = new AcpOutputTail(
                (_, update) => frames.Add(update),
                new AcpDeliveryServices(true, store.ReadImage));

            await tail.DeliverToolResultAsync(
                "s-1",
                new ToolResultEvent(
                    1, 1,
                    new ToolResultMessage(
                        new MessageId("m-result"),
                        [new TextBlock("saved"), new ImageBlock(reference), new ReasoningBlock("hidden")],
                        new ToolCallId("call-1"), isError: false))
                {
                    SurfaceOp = SurfaceOp.Append,
                });
            await tail.DrainAsync();

            var frame = Assert.Single(frames);
            Assert.Equal("tool_call_update", frame["sessionUpdate"]!.GetValue<string>());
            Assert.Equal("call-1", frame["toolCallId"]!.GetValue<string>());
            Assert.Equal("completed", frame["status"]!.GetValue<string>());
            var content = Assert.IsType<JsonArray>(frame["content"]);
            Assert.Equal(2, content.Count);
            Assert.Equal("content", content[0]!["type"]!.GetValue<string>());
            var text = Assert.IsType<JsonObject>(content[0]!["content"]);
            Assert.Equal("text", text["type"]!.GetValue<string>());
            Assert.Equal("saved", text["text"]!.GetValue<string>());
            Assert.Equal("content", content[1]!["type"]!.GetValue<string>());
            var picture = Assert.IsType<JsonObject>(content[1]!["content"]);
            Assert.Equal("image", picture["type"]!.GetValue<string>());
            Assert.Equal(Convert.ToBase64String(png), picture["data"]!.GetValue<string>());
            Assert.Equal("image/png", picture["mimeType"]!.GetValue<string>());
            Assert.Null(tail.FirstError);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }

        // 无附件服务：整条结果投影失败留在 FirstError（上游 .catch(warn)），不阻断后续投递。
        var contained = new List<JsonObject>();
        var failing = new AcpOutputTail((_, update) => contained.Add(update));
        await failing.DeliverToolResultAsync(
            "s-1",
            new ToolResultEvent(
                1, 1,
                new ToolResultMessage(
                    new MessageId("m-image"),
                    [new ImageBlock(reference)],
                    new ToolCallId("call-img"), isError: false))
            {
                SurfaceOp = SurfaceOp.Append,
            });
        await failing.DeliverToolResultAsync(
            "s-1",
            new ToolResultEvent(
                1, 1,
                new ToolResultMessage(
                    new MessageId("m-after"),
                    [new TextBlock("after")],
                    new ToolCallId("call-ok"), isError: false))
            {
                SurfaceOp = SurfaceOp.Append,
            });
        await failing.DrainAsync();

        Assert.Equal(
            "cannot deliver assistant image: no attachment store is mounted",
            failing.FirstError);
        var after = Assert.Single(contained);
        Assert.Equal("tool_call_update", after["sessionUpdate"]!.GetValue<string>());
        Assert.Equal("call-ok", after["toolCallId"]!.GetValue<string>());
        Assert.Equal("after", after["content"]![0]!["content"]!["text"]!.GetValue<string>());
    }

    // ---- 装配：所有权门挡同 id 不同引用；drain 排空真实 agent ----

    [Fact]
    public async Task RuntimeRejectsForeignSessionAndWiresDrainToRegistry()
    {
        var input = new FakeRpcInput();
        var output = new FakeRpcOutput();
        var ctx = new Context();
        var updates = new List<JsonObject>();
        var drained = new List<string>();

        // 闭包变量：先建 runtime，再从它的桥注册表建真会话拿 id；
        // resolveOwner/agentOf 延迟执行，到 emit/dispose 时这些变量已被赋值。
        SessionId ownedId = default;
        SessionEntity? ownedSession = null;
        IAgent? ownedAgent = null;

        using var runtime = new AcpBridgeRuntime(
            ctx, input, output,
            (_, update) => updates.Add(update),
            id => ownedSession is not null && id == ownedId ? ownedSession : null,
            id => ownedAgent is not null && id == ownedId ? ownedAgent : null,
            drainDescendants: parents =>
            {
                drained.AddRange(parents.Select(parent => parent.Id.ToString()));
                return Task.CompletedTask;
            });

        // 真会话：卸载时它是 descendantDrainer 的 owned 输入。
        var rawId = runtime.Host.Sessions.Create(Path.GetTempPath());
        ownedId = new SessionId(rawId);
        ownedSession = SessionEntity.Create(ownedId);
        ownedAgent = new FakeAgent(ownedId);
        var sessionId = ownedId;
        var owned = ownedSession;

        // 同 id 不同引用：所有权门挡掉，零投影。
        var foreign = SessionEntity.Create(sessionId);
        ctx.Emit(SessionStore.EventEvent, foreign, AssistantEvent(new TextBlock("nope")));
        await Task.Delay(50);
        Assert.Empty(updates);

        // 真引用：投影到 wire。
        ctx.Emit(SessionStore.EventEvent, owned, AssistantEvent(new TextBlock("yes")));
        await runtime.OutputTail.DrainAsync();
        Assert.Single(updates);
        Assert.Equal("yes", updates[0]["content"]!["text"]!.GetValue<string>());

        // 卸载时 deliveryDrainer 与 descendantDrainer 都接真服务。
        await runtime.DisposeAsync();
        Assert.Contains(rawId, drained);
        await ctx.Fiber.DisposeAsync();
    }

    [Fact]
    public async Task RuntimeProjectsToolCallFromOwnedSessionAfterAssistant()
    {
        var input = new FakeRpcInput();
        var output = new FakeRpcOutput();
        var ctx = new Context();
        var updates = new List<JsonObject>();

        SessionId ownedId = default;
        SessionEntity? ownedSession = null;
        IAgent? ownedAgent = null;
        using var runtime = new AcpBridgeRuntime(
            ctx, input, output,
            (_, update) => updates.Add(update),
            id => ownedSession is not null && id == ownedId ? ownedSession : null,
            id => ownedAgent is not null && id == ownedId ? ownedAgent : null);
        var rawId = runtime.Host.Sessions.Create(Path.GetTempPath());
        ownedId = new SessionId(rawId);
        ownedSession = SessionEntity.Create(ownedId);
        ownedAgent = new FakeAgent(ownedId);
        var owned = ownedSession;

        // 同 id 不同引用：所有权门挡掉，tool/call 也零投影。
        ctx.Emit(
            SessionStore.EventEvent,
            SessionEntity.Create(ownedId),
            new ToolCallEvent(1, 1, new ToolCallId("call-foreign"), "hidden", "{}"));
        await Task.Delay(50);
        Assert.Empty(updates);

        ctx.Emit(SessionStore.EventEvent, owned, AssistantEvent(new TextBlock("before")));
        ctx.Emit(
            SessionStore.EventEvent,
            owned,
            new ToolCallEvent(1, 1, new ToolCallId("call-2"), "search", "{\"query\":\"dsh\"}"));
        await runtime.OutputTail.DrainAsync();

        Assert.Equal(2, updates.Count);
        Assert.Equal("agent_message_chunk", updates[0]["sessionUpdate"]!.GetValue<string>());
        Assert.Equal("tool_call", updates[1]["sessionUpdate"]!.GetValue<string>());
        Assert.Equal("call-2", updates[1]["toolCallId"]!.GetValue<string>());
        Assert.Equal("search", updates[1]["title"]!.GetValue<string>());
        Assert.Equal("other", updates[1]["kind"]!.GetValue<string>());
        Assert.Equal("in_progress", updates[1]["status"]!.GetValue<string>());
        Assert.Equal("dsh", updates[1]["rawInput"]!["query"]!.GetValue<string>());
        await runtime.DisposeAsync();
        await ctx.Fiber.DisposeAsync();
    }

    // ---- 夹具 ----

    /// <summary>
    /// §1101：生产装配把 <c>agent.whenIdle()</c> 与 <c>subagents.drainDescendants([agent])</c>
    /// 接进会话 close——关闭已登记会话先等待代理空闲、再按单会话排空后代、最后释放句柄，
    /// 三段顺序与上游四段 teardown 的 ①→②→④ 一致（③持久化 flush 未注入时跳过）。
    /// </summary>
    [Fact]
    public async Task RuntimeCloseWaitsAgentIdleThenDrainsDescendantsBeforeDispose()
    {
        var input = new FakeRpcInput();
        var output = new FakeRpcOutput();
        var ctx = new Context();
        var ownerCtx = new Context();
        var agents = new AgentRegistry(ownerCtx);
        var order = new List<string>();
        var created = new Dictionary<string, IAgent>(StringComparer.Ordinal);
        _ = agents.SetFactory(new InlineAgentFactory(options =>
        {
            var agent = new MinimalAgent(options.SessionId, () => order.Add("idle"));
            created[options.SessionId.ToString()] = agent;
            return new AgentHandle(agent, () =>
            {
                order.Add("dispose");
                return Task.CompletedTask;
            });
        }));
        using var runtime = new AcpBridgeRuntime(
            ctx,
            input,
            output,
            (_, _) => { },
            _ => null,
            id => created.TryGetValue(id.ToString(), out var agent) ? agent : null,
            drainDescendants: parents =>
            {
                order.Add("drain:" + string.Join(",", parents.Select(parent => parent.Id)));
                return Task.CompletedTask;
            },
            agentCreator: async (sessionId, cwd, options, servers, selection, cancellationToken) =>
                await AcpSession.CreateAsync(
                    ownerCtx, agents, sessionId, cwd, options, servers,
                    selection: selection, cancellationToken: cancellationToken).ConfigureAwait(false));

        input.Feed("""
            {"jsonrpc":"2.0","id":"n1","method":"session/new","params":{"cwd":"/tmp","mcpServers":[]}}
            """);
        await runtime.Host.DrainAsync();
        var sessionId = Assert.Single(runtime.Host.Sessions.ActiveSessionIds());

        input.Feed("""
            {"jsonrpc":"2.0","id":"c1","method":"session/close","params":{"sessionId":"PLACEHOLDER"}}
            """.Replace("PLACEHOLDER", sessionId));
        await runtime.Host.DrainAsync();

        Assert.Equal(["idle", "drain:" + sessionId, "dispose"], order);
        Assert.False(runtime.Host.Sessions.Contains(sessionId));
        await runtime.DisposeAsync();
        await ctx.Fiber.DisposeAsync();
        await ownerCtx.Fiber.DisposeAsync();
    }

    /// <summary>
    /// §1103：真装配把按会话取代理的接缝接到 prompt——会话建好后代理被回收，
    /// session/prompt 必须以 disposed outside the bridge 拒绝，且不触达执行器。
    /// </summary>
    [Fact]
    public async Task RuntimePromptRejectsAgentRetiredOutsideBridge()
    {
        var input = new FakeRpcInput();
        var output = new FakeRpcOutput();
        var ctx = new Context();
        var ownerCtx = new Context();
        var agents = new AgentRegistry(ownerCtx);
        var created = new Dictionary<string, IAgent>(StringComparer.Ordinal);
        var executed = 0;
        _ = agents.SetFactory(new InlineAgentFactory(options =>
        {
            var agent = new MinimalAgent(options.SessionId);
            created[options.SessionId.ToString()] = agent;
            return new AgentHandle(agent, () => Task.CompletedTask);
        }));
        using var runtime = new AcpBridgeRuntime(
            ctx,
            input,
            output,
            (_, _) => { },
            _ => null,
            id => created.TryGetValue(id.ToString(), out var agent) ? agent : null,
            promptExecutor: (_, _, _) =>
            {
                executed++;
                return Task.FromResult(new AcpPromptResult("end_turn"));
            },
            agentCreator: async (sessionId, cwd, options, servers, selection, cancellationToken) =>
                await AcpSession.CreateAsync(
                    ownerCtx, agents, sessionId, cwd, options, servers,
                    selection: selection, cancellationToken: cancellationToken).ConfigureAwait(false));

        input.Feed("""
            {"jsonrpc":"2.0","id":"n1","method":"session/new","params":{"cwd":"/tmp","mcpServers":[]}}
            """);
        await runtime.Host.DrainAsync();
        var sessionId = Assert.Single(runtime.Host.Sessions.ActiveSessionIds());

        // 代理在桥外被回收：agentOf 不再交回本会话的代理。
        created.Clear();
        input.Feed("""
            {"jsonrpc":"2.0","id":"p1","method":"session/prompt","params":{"sessionId":"PLACEHOLDER","prompt":[{"type":"text","text":"go"}]}}
            """.Replace("PLACEHOLDER", sessionId));
        await runtime.Host.DrainAsync();

        var wire = string.Concat(output.Chunks);
        Assert.Contains("-32603", wire);
        Assert.Contains("prompt was not queued: the agent was disposed outside the bridge", wire);
        Assert.Equal(0, executed);
        await runtime.DisposeAsync();
        await ctx.Fiber.DisposeAsync();
        await ownerCtx.Fiber.DisposeAsync();
    }

    // ---- §1104：pendingSelections 的 claim 重钉与 turn/end 清 agentError 的真装配接线 ----

    private static UserMessage ClaimMessage() =>
        new(new MessageId("m-claim-1104"), [new TextBlock("go")], UserMessageSource.Instance);

    private static AcpModelCatalog RouteCatalog() => new(
        () => [new LlmProviderInfo("mock", "Mock")],
        _ => new ValueTask<IReadOnlyList<LlmModelInfo>>(
            [new LlmModelInfo { Provider = "mock", Id = "mock", Name = "Mock" }]),
        (selection, _) => new ValueTask<LlmCallConfig>(new LlmCallConfig
        {
            Provider = selection.Provider,
            Model = selection.Model,
            ReasoningEffort = selection.ReasoningEffort,
        }),
        (provider, model, _) => new ValueTask<LlmResolvedModelInfo>(new LlmResolvedModelInfo
        {
            Provider = provider,
            Id = model,
            Name = model,
            Reasoning = new LlmModelReasoningInfo(
                [new LlmReasoningEffortInfo(new ReasoningEffortId("low"), "Low")], null),
        }));

    /// <summary>§1104：薄入口 claim 把准入快照取走并钉到代理真回合（上游 <c>onInboxClaimed</c>）。</summary>
    [Fact]
    public async Task RuntimeClaimPinsPendingSelectionForThinEntry()
    {
        var input = new FakeRpcInput();
        var output = new FakeRpcOutput();
        var ctx = new Context();
        var id = new SessionId("s-pending-thin");
        var agent = new FakeAgent(id);
        var control = new AcpModelControl(
            RouteCatalog(), new ModelSelection { Provider = "base", Model = "base" });
        using var runtime = new AcpBridgeRuntime(
            ctx, input, output,
            (_, _) => { },
            _ => null,
            sid => sid == id ? agent : null,
            modelControlFactory: _ => control);
        runtime.PendingSelections.Set(
            id.ToString(), new ModelSelection { Provider = "admitted", Model = "pinned" });

        AgentEvents.For(ctx, agent).EmitNamed(
            AgentInboxEvents.Claimed,
            new AgentInboxClaimedPayload { Agent = agent, Message = ClaimMessage(), Turn = 7 });

        Assert.Equal("admitted", control.Selection.Current?.Provider);
        Assert.Equal("pinned", control.Selection.Current?.Model);
        Assert.False(runtime.PendingSelections.HasPending(id.ToString()));
        await runtime.DisposeAsync();
        await ctx.Fiber.DisposeAsync();
    }

    /// <summary>§1104：薄入口 turn/end 只在同回合清掉即时 agent 错误。</summary>
    [Fact]
    public async Task RuntimeTurnEndClearsAgentErrorForThinEntry()
    {
        var input = new FakeRpcInput();
        var output = new FakeRpcOutput();
        var ctx = new Context();
        var id = new SessionId("s-turnend-thin");
        var agent = new FakeAgent(id);
        using var runtime = new AcpBridgeRuntime(
            ctx, input, output,
            (_, _) => { },
            sid => sid == id ? agent.Session : null,
            sid => sid == id ? agent : null);
        var sid = id.ToString();
        runtime.ClaimedTurns.Begin(sid);
        AgentEvents.For(ctx, agent).EmitNamed(
            AgentInboxEvents.Claimed,
            new AgentInboxClaimedPayload { Agent = agent, Message = ClaimMessage(), Turn = 7 });

        runtime.PromptErrors.Begin(sid);
        runtime.PromptErrors.MarkQueued(sid);
        runtime.PromptErrors.Observe(sid, "live boom");
        ctx.Emit(SessionStore.EventEvent, agent.Session, new TurnEndEvent(6, new CompletedTurnEnd()));
        Assert.Equal("live boom", runtime.PromptErrors.Take(sid));

        runtime.PromptErrors.Begin(sid);
        runtime.PromptErrors.MarkQueued(sid);
        runtime.PromptErrors.Observe(sid, "live boom 2");
        ctx.Emit(SessionStore.EventEvent, agent.Session, new TurnEndEvent(7, new CompletedTurnEnd()));
        Assert.Null(runtime.PromptErrors.Take(sid));
        await runtime.DisposeAsync();
        await ctx.Fiber.DisposeAsync();
    }

    /// <summary>§1104：薄入口 session/close 丢弃未认领的准入快照（上游 <c>pendingSelections.clear()</c>）。</summary>
    [Fact]
    public async Task RuntimeCloseClearsPendingSelectionForThinEntry()
    {
        var input = new FakeRpcInput();
        var output = new FakeRpcOutput();
        var ctx = new Context();
        using var runtime = new AcpBridgeRuntime(
            ctx, input, output, (_, _) => { }, _ => null, _ => null);
        var sessionId = runtime.Host.Sessions.Create(Path.GetTempPath());
        runtime.PendingSelections.Set(
            sessionId, new ModelSelection { Provider = "admitted", Model = "unclaimed" });

        input.Feed("""
            {"jsonrpc":"2.0","id":"c1","method":"session/close","params":{"sessionId":"PLACEHOLDER"}}
            """.Replace("PLACEHOLDER", sessionId));
        await runtime.Host.DrainAsync();

        Assert.False(runtime.Host.Sessions.Contains(sessionId));
        Assert.False(runtime.PendingSelections.HasPending(sessionId));
        await runtime.DisposeAsync();
        await ctx.Fiber.DisposeAsync();
    }

    private sealed class FakeRpcInput : IJsonRpcInput
    {
        // 事件声明由桥订阅；本判据只经 Context 投递 session/event，不写 stdio 字节。
        public event Action<ReadOnlyMemory<byte>>? Data;
#pragma warning disable CS0067 // 事件由桥订阅；本夹具只经 Feed 注入字节
        public event Action<Exception>? Error;
        public event Action? End;
#pragma warning restore CS0067

        /// <summary>§1101：向桥喂一条入站 JSON-RPC 行。</summary>
        public void Feed(string line) => Data?.Invoke(Encoding.UTF8.GetBytes(line + "\n"));
    }

    private sealed class FakeRpcOutput : IJsonRpcOutput
    {
        public List<string> Chunks { get; } = [];

        public void Write(string chunk, Action<Exception?>? callback = null) => Chunks.Add(chunk);
    }

    private sealed class FakeAgent : IAgent
    {
        public FakeAgent(SessionId id)
        {
            Id = id;
            Session = SessionEntity.Create(id);
            Ctx = new Context();
        }

        public SessionId Id { get; }
        public AgentOptions Options { get; } = new();
        public SessionEntity Session { get; }
        public IInbox Inbox => throw new NotSupportedException("agent double holds no pending input");
        public AgentStatus Status => AgentStatus.Idle;
        public Context Ctx { get; }
        public void Cancel(AgentCancelCause cause, CancelOptions? options = null) =>
            throw new NotSupportedException("agent double never cancels");
        public Task WhenIdleAsync() => Task.CompletedTask;
        public Task<T> RunMaintenanceAsync<T>(Func<CancellationToken, Task<T>> task) =>
            throw new NotSupportedException("agent double runs no maintenance");
        public void Send(UserMessage message, InboxTarget target, bool wakeup) =>
            throw new NotSupportedException("agent double sends no message");
        public void Followup(UserMessage message) =>
            throw new NotSupportedException("agent double schedules no followup");
        public void Steer(UserMessage message) =>
            throw new NotSupportedException("agent double steers no turn");
        public void Inject(UserMessage message) =>
            throw new NotSupportedException("agent double injects no context");
    }
}
