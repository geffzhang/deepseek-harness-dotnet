namespace Dsh.Acp.Tests;

using System.Text;
using System.Text.Json.Nodes;
using Dsh.AgentLoop;
using Dsh.Ai;
using Dsh.Approval;
using Dsh.Cordis;
using Dsh.Session;
using Dsh.Sdk.Protocol;

// `Dsh.Session` 既是命名空间又是类名。
using SessionEntity = Dsh.Session.Session;

/// <summary>
/// §1059：审批瀑布上的 ACP 机器权限通道。
/// </summary>
/// <remarks>
/// <para>
/// 上游 <c>index.ts:159-177</c> 的三件事在这里都走真路径：① 代理所有权门与
/// <c>callId</c> 身份门拦截；② 先排空在途更新，再经 JSON-RPC 写端发
/// <c>session/request_permission</c>；③ 把同 id 的客户端响应映射成
/// <see cref="ApprovalOutcome"/>。判据不只看结局，还看真的写出的帧形状与 id 关联。
/// </para>
/// <para>
/// 用真 <see cref="ApprovalService"/> 发问，而不是直接调监听器：它在会话里先记
/// <c>approval/asked</c>、瀑布收口后记 <c>approval/decided</c>，正好钉住"桥是应答链上的
/// 一环"而不是另开一条旁路。
/// </para>
/// </remarks>
public sealed class AcpPermissionWireTests
{
    [Fact]
    public async Task AnAllowedOnceClientAnswerWritesTheRealRequestAndMapsBackToAllowedOnce()
    {
        await using var h = new Harness();

        var pending = h.RequestAsync();
        var frame = await h.WaitForPermissionRequestAsync();

        Assert.Equal("2.0", frame["jsonrpc"]!.GetValue<string>());
        var id = frame["id"]!.GetValue<string>();
        Assert.StartsWith("acp-req-", id, StringComparison.Ordinal);
        Assert.Equal(AcpPermissionWire.RequestMethod, frame["method"]!.GetValue<string>());

        var parameters = frame["params"]!.AsObject();
        Assert.Equal(h.SessionId.ToString(), parameters["sessionId"]!.GetValue<string>());
        Assert.Equal("call-1", parameters["toolCall"]!["toolCallId"]!.GetValue<string>());

        var options = parameters["options"]!.AsArray();
        Assert.Equal(2, options.Count);
        Assert.Equal(
            [AcpPermissionPolicy.AllowOnceOptionId, AcpPermissionPolicy.RejectOnceOptionId],
            options.Select(option => option!["optionId"]!.GetValue<string>()).ToArray());
        Assert.Equal(
            [AcpPermissionPolicy.AllowOnceOptionName, AcpPermissionPolicy.RejectOnceOptionName],
            options.Select(option => option!["name"]!.GetValue<string>()).ToArray());
        Assert.Equal(
            [AcpPermissionPolicy.AllowOnceOptionKind, AcpPermissionPolicy.RejectOnceOptionKind],
            options.Select(option => option!["kind"]!.GetValue<string>()).ToArray());

        h.AnswerSelected(id, AcpPermissionPolicy.AllowOnceOptionId);
        Assert.Equal(ApprovalOutcome.AllowedOnce, await pending.WaitAsync(TimeSpan.FromSeconds(2)));
    }

    [Theory]
    [InlineData("reject-once", ApprovalOutcome.Rejected)]
    [InlineData("unknown-grant", ApprovalOutcome.Rejected)]
    [InlineData(null, ApprovalOutcome.Cancelled)]
    public async Task ClientSelectionsAndCancellationMapToTheUpstreamClosedVocabulary(
        string? optionId, ApprovalOutcome expected)
    {
        await using var h = new Harness();

        var pending = h.RequestAsync();
        var frame = await h.WaitForPermissionRequestAsync();
        var id = frame["id"]!.GetValue<string>();
        h.Answer(id, optionId is null
            ? new JsonObject { ["outcome"] = new JsonObject { ["outcome"] = "cancelled" } }
            : new JsonObject
            {
                ["outcome"] = new JsonObject
                {
                    ["outcome"] = "selected",
                    ["optionId"] = optionId,
                },
            });

        Assert.Equal(expected, await pending.WaitAsync(TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public async Task AClientErrorResponseFailsTheQuestionClosed()
    {
        await using var h = new Harness();

        var pending = h.RequestAsync();
        var frame = await h.WaitForPermissionRequestAsync();
        h.AnswerError(frame["id"]!.GetValue<string>(), AcpProtocolError.InternalErrorCode, "client died");

        Assert.Equal(ApprovalOutcome.Unavailable, await pending.WaitAsync(TimeSpan.FromSeconds(2)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UnownedAgentsAndCallLessRequestsNeverReachTheWire(bool impostor)
    {
        await using var h = new Harness();
        var candidate = impostor ? new FakeAgent(h.SessionId) : h.Agent;

        var pending = h.RequestAsync(
            impostor ? "call-1" : null,
            candidate);
        await Task.Delay(50);

        Assert.DoesNotContain(h.Frames, frame =>
            frame["method"]?.GetValue<string>() == AcpPermissionWire.RequestMethod);
        Assert.Equal(
            ApprovalOutcome.Unavailable,
            await pending.WaitAsync(TimeSpan.FromSeconds(2)));
    }

    private sealed class Harness : IAsyncDisposable
    {
        private readonly AcpBridgeRuntime _runtime;
        private readonly Context _ctx;
        private readonly FakeRpcInput _input = new();
        private readonly FakeRpcOutput _output = new();
        private readonly ApprovalService _approval;

        public Harness()
        {
            SessionId = new SessionId($"sess_{Guid.NewGuid():N}");
            Agent = new FakeAgent(SessionId);
            _ctx = new Context();
            _runtime = new AcpBridgeRuntime(
                _ctx,
                _input,
                _output,
                (_, _) => { },
                id => id == SessionId ? Agent.Session : null,
                id => id == SessionId ? Agent : null);
            _approval = new ApprovalService(_ctx, ApprovalConfig.Empty);
        }

        public SessionId SessionId { get; }

        public FakeAgent Agent { get; }

        public IReadOnlyList<JsonObject> Frames => _output.Frames;

        public Task<ApprovalOutcome> RequestAsync(string? callId = "call-1", IAgent? agent = null)
        {
            var owner = agent ?? Agent;
            owner.Session.Append(new TurnStartEvent(1));
            return _approval.RequestAsync(new ApprovalRequest
            {
                Agent = owner,
                ToolName = "bash",
                CallId = callId is null ? null : new ToolCallId(callId),
            });
        }

        public async Task<JsonObject> WaitForPermissionRequestAsync()
        {
            var deadline = DateTime.UtcNow.AddSeconds(2);
            while (DateTime.UtcNow < deadline)
            {
                var frame = Frames.FirstOrDefault(candidate =>
                    string.Equals(
                        candidate["method"]?.GetValue<string>(),
                        AcpPermissionWire.RequestMethod,
                        StringComparison.Ordinal));
                if (frame is not null) return frame;
                await Task.Delay(10).ConfigureAwait(false);
            }

            throw new Xunit.Sdk.XunitException("no session/request_permission frame was written");
        }

        public void AnswerSelected(string id, string optionId) => Answer(id, new JsonObject
        {
            ["outcome"] = new JsonObject
            {
                ["outcome"] = "selected",
                ["optionId"] = optionId,
            },
        });

        public void Answer(string id, JsonObject result)
        {
            var frame = new JsonObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = id,
                ["result"] = result,
            };
            _input.Raise(frame.ToJsonString() + "\n");
        }

        public void AnswerError(string id, int code, string message)
        {
            var frame = new JsonObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = id,
                ["error"] = new JsonObject
                {
                    ["code"] = code,
                    ["message"] = message,
                },
            };
            _input.Raise(frame.ToJsonString() + "\n");
        }

        public async ValueTask DisposeAsync()
        {
            await _runtime.DisposeAsync().ConfigureAwait(false);
            await _ctx.Fiber.DisposeAsync().ConfigureAwait(false);
        }
    }

    private sealed class FakeRpcInput : IJsonRpcInput
    {
        public event Action<ReadOnlyMemory<byte>>? Data;
#pragma warning disable CS0067 // 桥订阅但未触发：本判据只回响应帧
        public event Action<Exception>? Error;
        public event Action? End;
#pragma warning restore CS0067

        public void Raise(string line) => Data?.Invoke(new ReadOnlyMemory<byte>(Encoding.UTF8.GetBytes(line)));
    }

    private sealed class FakeRpcOutput : IJsonRpcOutput
    {
        private readonly object _gate = new();
        private readonly List<JsonObject> _frames = [];

        public IReadOnlyList<JsonObject> Frames
        {
            get
            {
                lock (_gate) return _frames.ToArray();
            }
        }

        public void Write(string chunk, Action<Exception?>? callback = null)
        {
            var frame = JsonNode.Parse(chunk)!.AsObject();
            lock (_gate) _frames.Add(frame);
            callback?.Invoke(null);
        }
    }

    private sealed class FakeAgent(SessionId id) : IAgent
    {
        public SessionId Id { get; } = id;
        public AgentOptions Options { get; } = new();
        public SessionEntity Session { get; } = SessionEntity.Create(id);
        public IInbox Inbox => throw new NotSupportedException("agent double holds no pending input");
        public AgentStatus Status => AgentStatus.Idle;
        public Context Ctx { get; } = new();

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
