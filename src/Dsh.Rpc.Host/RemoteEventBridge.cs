namespace Dsh.Rpc.Host;

using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dsh.Cordis;

/// <summary>
/// 把本仓 Cordis 事件接到转发事件代理（上游 <c>API_REMOTE_FORWARDED_EVENTS</c> 的 emit 半边）。
/// </summary>
/// <remarks>
/// <b>只桥 emit，不桥 waterfall。</b> 上游 `approval/request` 与 `user-questions/request`
/// 依赖 Agent Context 的 agentId 与 request 投影，本仓的裸 Cordis Waterfall 没有那两样；
/// 硬造一个 agentId 会让 Client 以为能回答一个根本不存在的 Agent。这里照实不桥，
/// 代理本身的 waterfall 三态判据仍成立（源无关）。
/// <para>
/// <b>源注册只是一条生命周期锚。</b> 上游由一个 async source 逐条 yield dispatch；本仓直接在
/// 订阅回调里 Broadcast，source 只负责给出 home 与撤销时机。这是形状差，已登记。
/// </para>
/// </remarks>
public static class RemoteEventBridge
{
    /// <summary>Context 上的服务名。</summary>
    public const string ServiceName = "remote.events";

    /// <summary>上游声明为 emit 的转发事件名（逐字照抄，缺的源在这里也收不到）。</summary>
    public static readonly IReadOnlyList<string> EmitEvents =
    [
        "agent-preset/selected",
        "api-session/activity",
        "api-session/added",
        "api-session/error",
        "api-session/removed",
        "api-session/status",
        "commands/change",
        "deepseek-account/session-expired",
        "deepseek-account/model-sign-in-required",
        "credentials/record-updated",
        "credentials/reference-updated",
        "goal/activation-changed",
        "cordis/request-run",
        "cordis/request-run-resolved",
        "cordis/dynamic-package",
        "cordis/dynamic-retract",
        "cordis/inspect-query",
        "cordis/inspect-query-resolved",
        "llm/adapters-updated",
        "permission-presets/catalog-changed",
        "plugin-manager/changed",
        "plugin-manager/install-log",
        "plugin-manager/install-state",
        "plugin-market/changed",
        "settings/document-updated",
        "schedule/changed",
    ];

    /// <summary>装一个事件源与全部 emit 订阅；返回一并撤销的句柄。</summary>
    public static IDisposable Install(Context ctx, RemoteEventBroker broker, string home)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(broker);
        ArgumentException.ThrowIfNullOrWhiteSpace(home);

        var source = broker.Register(home, IdleSource);
        var handles = new List<IEffectHandle>(EmitEvents.Count);
        foreach (var name in EmitEvents)
        {
            var captured = name;
            handles.Add(ctx.On(name, args =>
            {
                broker.Broadcast(captured, ToArrayJson(args));
                return null;
            }));
        }

        return new BridgeHandle(source, handles);
    }

    private static string ToArrayJson(object?[] args)
    {
        var array = new JsonArray();
        foreach (var arg in args)
        {
            array.Add(ValueOf(arg));
        }

        return array.ToJsonString(new JsonSerializerOptions
        {
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        });
    }

    private static JsonNode? ValueOf(object? value) => value switch
    {
        null => null,
        string text => JsonValue.Create(text),
        bool flag => JsonValue.Create(flag),
        int number => JsonValue.Create(number),
        long number => JsonValue.Create(number),
        double number when double.IsFinite(number) => JsonValue.Create(number),
        JsonElement element => JsonNode.Parse(element.GetRawText()),
        _ => throw new InvalidOperationException(
            $"forwarded Remote event argument of type {value.GetType().Name} is not lossless JSON"),
    };

    private static async IAsyncEnumerable<RemoteEventDispatch> IdleSource(
        [EnumeratorCancellation] CancellationToken signal)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = signal.Register(static state => ((TaskCompletionSource)state!).TrySetResult(), done);
        await done.Task.ConfigureAwait(false);
        yield break;
    }

    private sealed class BridgeHandle(IDisposable source, List<IEffectHandle> handles) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            foreach (var handle in handles)
            {
                handle.Dispose();
            }

            source.Dispose();
        }
    }
}
