namespace Dsh.Acp;

using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dsh.AgentLoop;
using Dsh.Sdk.Protocol;

/// <summary>
/// ACP 桥的同步装配入口：输入字节流 → 分派 → handler → 输出帧。
/// </summary>
/// <remarks>
/// 这一步只把已落地的零件按上游注册顺序接起来，不新增业务能力：
/// auth / initialize / new / list / close / prompt / cancel 仍是各自已标明的边界。
/// 宿主若需要进程级 stdio，自己提供 <see cref="IJsonRpcInput"/> 与
/// <see cref="IJsonRpcOutput"/> 的实现；本类不碰 Console。
/// </remarks>
public sealed class AcpBridgeHost : IDisposable
{
    private sealed record AutonomousCancellation(Action<string>? Callback);

    /// <summary>与帧层一致：不做 ASCII 转义。</summary>
    private static readonly JsonSerializerOptions WireOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>会话注册表。</summary>
    public AcpSessionRegistry Sessions { get; } = new();

    /// <summary>handler 表。</summary>
    public AcpHandlerTable Handlers { get; } = new();

    /// <summary>JSON-RPC 分派端。</summary>
    public AcpJsonRpcDispatcher Dispatcher { get; }

    /// <summary>NDJSON 输入桥。</summary>
    public AcpStdioBridge InputBridge { get; }

    /// <summary>拓扑变化时的配置选项发布器；没有配置工厂时为 null。</summary>
    public AcpConfigCatalogPublisher? ConfigCatalog { get; }

    /// <summary>装配一座桥并开始收输入。</summary>
    public AcpBridgeHost(
        IJsonRpcInput input,
        IJsonRpcOutput output,
        bool imagePromptEnabled = false,
        Func<string, Task<IReadOnlyList<AcpConfigOption>>>? configOptionsFactory = null,
        Func<string, AcpModelControl>? modelControlFactory = null,
        AcpPromptExecutor? promptExecutor = null,
        Func<string, Task>? closeFlusher = null,
        Func<string, string>? realPath = null,
        AcpAdmissionServices? admissionServices = null,
        Func<string, bool>? isLiveElsewhere = null,
        Func<string, IReadOnlyList<AcpMcpServer>, string, ValueTask>? mcpMounter = null,
        Func<ModelSelection, string?>? personaRenderer = null)
        : this(
            input, output, new AutonomousCancellation(null), imagePromptEnabled, configOptionsFactory,
            modelControlFactory, promptExecutor, closeFlusher, realPath, admissionServices,
            isLiveElsewhere, mcpMounter, personaRenderer)
    {
    }

    /// <summary>装配桥并接入会话级自主工作取消。</summary>
    public AcpBridgeHost(
        IJsonRpcInput input,
        IJsonRpcOutput output,
        Action<string> cancelAutonomousWork,
        bool imagePromptEnabled = false,
        Func<string, Task<IReadOnlyList<AcpConfigOption>>>? configOptionsFactory = null,
        Func<string, AcpModelControl>? modelControlFactory = null,
        AcpPromptExecutor? promptExecutor = null,
        Func<string, Task>? closeFlusher = null,
        Func<string, string>? realPath = null,
        AcpAdmissionServices? admissionServices = null,
        Func<string, bool>? isLiveElsewhere = null,
        Func<string, IReadOnlyList<AcpMcpServer>, string, ValueTask>? mcpMounter = null,
        Func<ModelSelection, string?>? personaRenderer = null)
        : this(
            input, output,
            new AutonomousCancellation(cancelAutonomousWork
                ?? throw new ArgumentNullException(nameof(cancelAutonomousWork))),
            imagePromptEnabled, configOptionsFactory, modelControlFactory, promptExecutor,
            closeFlusher, realPath, admissionServices, isLiveElsewhere, mcpMounter, personaRenderer)
    {
    }

    private AcpBridgeHost(
        IJsonRpcInput input,
        IJsonRpcOutput output,
        AutonomousCancellation cancellation,
        bool imagePromptEnabled,
        Func<string, Task<IReadOnlyList<AcpConfigOption>>>? configOptionsFactory,
        Func<string, AcpModelControl>? modelControlFactory,
        AcpPromptExecutor? promptExecutor,
        Func<string, Task>? closeFlusher,
        Func<string, string>? realPath,
        AcpAdmissionServices? admissionServices,
        Func<string, bool>? isLiveElsewhere,
        Func<string, IReadOnlyList<AcpMcpServer>, string, ValueTask>? mcpMounter,
        Func<ModelSelection, string?>? personaRenderer)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(cancellation);
        Action<string, JsonObject> sessionUpdateSink = (sessionId, update) =>
        {
            var frame = new JsonObject
            {
                ["jsonrpc"] = "2.0",
                ["method"] = "session/update",
                ["params"] = new JsonObject
                {
                    ["sessionId"] = sessionId,
                    ["update"] = update,
                },
            };
            output.Write(frame.ToJsonString(WireOptions) + "\n");
        };
        if (configOptionsFactory is not null)
        {
            ConfigCatalog = new AcpConfigCatalogPublisher(configOptionsFactory, sessionUpdateSink);
        }

        var cancelAutonomousWork = cancellation.Callback;
        if (cancelAutonomousWork is null)
        {
            AcpBridgeHandlers.Register(
                Handlers,
                Sessions,
                imagePromptEnabled,
                configOptionsFactory,
                modelControlFactory,
                promptExecutor,
                sessionUpdateSink,
                closeFlusher,
                realPath,
                admissionServices,
                isLiveElsewhere,
                mcpMounter,
                personaRenderer);
        }
        else
        {
            AcpBridgeHandlers.Register(
                Handlers,
                Sessions,
                cancelAutonomousWork,
                imagePromptEnabled,
                configOptionsFactory,
                modelControlFactory,
                promptExecutor,
                sessionUpdateSink,
                closeFlusher,
                realPath,
                admissionServices,
                isLiveElsewhere,
                mcpMounter,
                personaRenderer);
        }
        Dispatcher = new AcpJsonRpcDispatcher(Handlers, output);
        InputBridge = new AcpStdioBridge(input, Dispatcher);
        InputBridge.Start();
        // 订阅先于读取：否则流输入可能在 bridge 挂上 Data 之前就把首批字节读走。
        if (input is IStartableJsonRpcInput startable) startable.Start();
    }

    /// <summary>通知桥：某个会话的适配器拓扑变了；发布在后台进行。</summary>
    public void NotifyTopologyChanged(string sessionId) => ConfigCatalog?.Notify(sessionId);

    /// <summary>等待已收下的输入行分派完成。</summary>
    public Task DrainAsync() => InputBridge.DrainAsync();

    /// <inheritdoc />
    public void Dispose() => InputBridge.Dispose();
}
