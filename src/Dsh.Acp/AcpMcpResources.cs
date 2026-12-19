namespace Dsh.Acp;

using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Scope;
using Dsh.SystemPrompt;
using Dsh.Tools;
using PromptService = Dsh.SystemPrompt.SystemPrompt;

/// <summary>
/// 一次受支持的 MCP 资源操作（上游 <c>McpResourceRequest</c> 的封闭联合）。
/// </summary>
/// <remarks>
/// <b>三个操作共用同一套服务端归属：</b><see cref="ListResources"/> 与
/// <see cref="ListResourceTemplates"/> 带可选游标，<see cref="ReadResource"/> 带 URI。
/// 用抽象记录而不是"方法名 + 可空字段"，是因为上游就是三个成员类型组成的判别联合；
/// 写成同一个记录会让"list 带了 uri"这种非法组合在类型上成立。
/// </remarks>
public abstract record AcpMcpResourceRequest
{
    /// <summary>列资源（上游 <c>resources/list</c>）。</summary>
    /// <param name="Cursor">服务端定义的续页游标；省略表示第一页。</param>
    public sealed record ListResources(string? Cursor = null) : AcpMcpResourceRequest;

    /// <summary>列参数化资源模板（上游 <c>resources/templates/list</c>）。</summary>
    /// <param name="Cursor">服务端定义的续页游标；省略表示第一页。</param>
    public sealed record ListResourceTemplates(string? Cursor = null) : AcpMcpResourceRequest;

    /// <summary>读取一条资源（上游 <c>resources/read</c>）。</summary>
    /// <param name="Uri">资源 URI（列出的 URI 或展开后的模板）。</param>
    public sealed record ReadResource(string Uri) : AcpMcpResourceRequest;
}

/// <summary>
/// 一个已配置服务端的资源访问面：由持有连接的 MCP 客户端插件实现
/// （上游 <c>mcp-resources::McpResourceProvider</c>）。
/// </summary>
public interface AcpMcpResourceProvider
{
    /// <summary>在当前连接世代上执行一次资源操作。</summary>
    /// <param name="request">操作种类与参数。</param>
    /// <param name="exec">调用方身份（作用域解析用其 <c>Agent</c>）与取消信号。</param>
    /// <returns>协议结果的无损 JSON 值。</returns>
    Task<object?> RequestAsync(AcpMcpResourceRequest request, ToolExecution exec);
}

/// <summary>
/// 按作用域注册的 MCP 资源提供者，以及所有已配置服务端共享的三个资源工具
/// （上游 <c>packages/mcp/mcp-resources/src/index.ts::McpResourceRuntime</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>§1086：把上游资源运行时搬到本仓。</b> 服务名 <c>mcpResources</c>，依赖
/// <c>tools</c>（<see cref="Plugin"/> 的依赖声明把激活门槛钉在工具注册表上）。
/// 提供者按调用方作用域落层；服务端于 <see cref="Register"/> 时把三个共享工具挂进
/// 该作用域的 <see cref="ToolRuntime"/>（无作用域时挂全局），并在最后一个提供者撤下时
/// 同步撤掉——工具不归任何单个服务端插件所有，而是归当前作用域的资源可见性所有。
/// </para>
/// <para>
/// <b>系统提示词分区 <c>mcp-resource-servers</c> 随运行时插件存在，按装配作用域列名。</b>
/// 上游把它放在 <c>ctx.inject(['systemPrompt'], …)</c> 里：提示词服务在场才注册；
/// 正文按 <see cref="AssembleContext.Scope"/> 合并可见服务端名并排序，缺席时为空串，
/// 且 <c>interpolate: false</c> 保留名字里的花括号字面量。
/// </para>
/// <para>
/// <b>本仓没有 PTC 绑定层，资源工具的撤销是同步的。</b> 上游工具撤销会返回一个可能
/// 异步的释放句柄以等待 <c>run_code</c> 绑定撤下；本仓的 <see cref="ToolRuntime.Register"/>
/// 返回同步 <see cref="Action"/>，因此层清空时直接同步注销三个工具。部分注册失败时
/// 逐个回滚已注册的工具并把提供者从层里摘掉（与上游生成器 effect 的回滚同形）。
/// </para>
/// </remarks>
public sealed class AcpMcpResourceRuntime
{
    /// <summary>服务名（上游 <c>super(ctx, 'mcpResources')</c>）。</summary>
    public const string ServiceName = "mcpResources";

    /// <summary>系统提示词分区名（上游 <c>name: 'mcp-resource-servers'</c>）。</summary>
    public const string SystemPromptSectionName = "mcp-resource-servers";

    /// <summary>作为 cordis 插件加载；依赖 <c>tools</c>。</summary>
    public static readonly Plugin Plugin = new(
        static (ctx, _) =>
        {
            _ = new AcpMcpResourceRuntime(ctx);
            return Effect.None.Instance;
        },
        ServiceName,
        new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            [ToolRuntime.ServiceName] = null,
        });

    private static readonly JsonSerializerOptions RenderOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly Context _ctx;
    private readonly ScopeLayers<ResourceLayer> _layers;

    /// <summary>构造并把自己提供成 <c>mcpResources</c> 服务。</summary>
    /// <param name="ctx">挂载上下文；服务的生命周期跟着它的 fiber。</param>
    /// <exception cref="ArgumentNullException"><paramref name="ctx"/> 为 <see langword="null"/>。</exception>
    /// <exception cref="InvalidOperationException">工具注册表不在场。</exception>
    /// <remarks>
    /// <b>工具注册表是硬依赖。</b> 上游 <c>static inject = ['tools']</c> 让这个插件在
    /// 没有工具服务的部署里不激活；本仓没有自动激活，于是构造函数当场检查一次——
    /// 否则"注册了提供者、工具却无处可挂"会变成运行时静默成功。
    /// </remarks>
    public AcpMcpResourceRuntime(Context ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);

        if (ctx.Get<ToolRuntime>(ToolRuntime.ServiceName, strict: false) is null)
        {
            throw new InvalidOperationException(
                "mcpResources requires the tools service; load ToolRuntime first");
        }

        _ctx = ctx;
        _layers = new ScopeLayers<ResourceLayer>(
            static _ => new ResourceLayer(),
            static () => { });

        ctx.Provide(ServiceName, this);

        // 依赖在场就同步贡献，不在场才挂延迟注入：本仓的 `AwaitAsync()` 不等 `ctx.Inject`
        // 出来的子 fiber，只挂注入会让装载完立刻装配的那段时间看不到分区（同 ApprovalService /
        // SandboxPolicyService 的处置）。
        if (ctx.Get<PromptService>(PromptService.ServiceName, strict: false) is not null)
        {
            ContributeToPrompt(ctx);
        }
        else
        {
            _ = ctx.Inject(
                new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    [PromptService.ServiceName] = null,
                },
                (inner, _) =>
                {
                    ContributeToPrompt(inner);
                    return Effect.None.Instance;
                },
                "mcpResources/system-prompt");
        }
    }

    private void ContributeToPrompt(Context caller)
    {
        if (caller.Get<PromptService>(PromptService.ServiceName, strict: false) is not { } prompts)
        {
            return;
        }

        _ = prompts.Section(
            new PromptSection
            {
                Name = SystemPromptSectionName,
                Order = prompts.GetSectionOrder("MCP_SERVERS"),
                Interpolate = false,
                Text = PromptText.Dynamic(context => RenderServersText(context.Scope)),
            },
            caller);
    }

    /// <summary>
    /// 在一个作用域里注册一个服务端的资源提供者；该层从空变非空时挂上三个共享工具。
    /// </summary>
    /// <param name="server">已配置的服务端名（同一作用域内唯一）。</param>
    /// <param name="provider">连接方拥有的资源操作。</param>
    /// <param name="caller">
    /// 注册方上下文：落哪一层与清理挂在谁的 fiber 上由它决定；省略时用服务自己的上下文。
    /// </param>
    /// <returns>只撤销这一次注册的幂等释放动作。</returns>
    /// <exception cref="ArgumentNullException">参数为 <see langword="null"/>。</exception>
    /// <exception cref="InvalidOperationException">同一层里已有同名服务端。</exception>
    /// <remarks>
    /// <b>两层效果合一。</b> 上游用生成器把"工具释放等待"与"提供者层变更"合成一个
    /// effect：先记下外层释放回调，再执行层变更；撤销时先撤层（必要时销毁工具），
    /// 再等工具释放。本仓的工具释放是同步的，于是层撤销的 undo 直接完成两件事，
    /// 返回的句柄本身幂等（重复调用无操作）。
    /// </remarks>
    public Action Register(string server, AcpMcpResourceProvider provider, Context? caller = null)
    {
        ArgumentNullException.ThrowIfNull(server);
        ArgumentNullException.ThrowIfNull(provider);

        var ctx = caller ?? _ctx;
        var scope = ScopeGraph.Of(ctx);
        var handle = _layers.Effect(
            ctx,
            layer =>
            {
                var first = layer.Servers.IsEmpty;
                var remove = layer.Servers.Insert(server, provider);
                if (first)
                {
                    try
                    {
                        layer.DisposeTools = RegisterTools(scope);
                    }
                    catch (Exception)
                    {
                        // 工具注册失败必须把这一次提供者插入一并回滚，否则层里留下
                        // 一个没有工具可供调用的提供者。
                        remove();
                        throw;
                    }
                }

                return () =>
                {
                    remove();
                    if (layer.Servers.IsEmpty)
                    {
                        var disposeTools = layer.DisposeTools;
                        layer.DisposeTools = null;
                        disposeTools?.Invoke();
                    }
                };
            },
            $"mcpResources.provider({server})");

        return handle.Dispose;
    }

    /// <summary>按调用方代理作用域合并提供者表；缺席即前置拒绝，不触达网络。</summary>
    private Task<object?> RequestAsync(string server, AcpMcpResourceRequest request, ToolExecution exec)
    {
        var merged = _layers.Merge(exec.Agent, layer => layer.Servers);
        if (!merged.TryGetValue(server, out var provider))
        {
            throw new InvalidOperationException(
                $"MCP resource server \"{server}\" is unavailable in this agent's scope");
        }

        return provider.RequestAsync(request, exec);
    }

    /// <summary>
    /// 为一个作用域挂上三个共享工具；作用域有键时，工具落在以该键新建的子作用域上，
    /// 缺省（全局注册）则落在服务自己的上下文上。
    /// </summary>
    /// <returns>同步注销三个工具的释放动作。</returns>
    private Action RegisterTools(object? scope)
    {
        Scope? owned = null;
        var toolCtx = _ctx;
        if (scope is not null)
        {
            owned = Scope.Mint(_ctx, scope);
            toolCtx = owned.Ctx;
        }

        Action disposeTools;
        try
        {
            var tools = toolCtx.Get<ToolRuntime>(ToolRuntime.ServiceName, strict: false)
                ?? throw new InvalidOperationException("mcpResources: tools service is not available");
            disposeTools = RegisterResourceTools(toolCtx, tools, RequestAsync);
        }
        catch (Exception)
        {
            if (owned is not null)
            {
                DisposeScopeQuietly(owned);
            }

            throw;
        }

        if (owned is null)
        {
            return disposeTools;
        }

        var ownedScope = owned;
        return () =>
        {
            disposeTools();
            DisposeScopeQuietly(ownedScope);
        };
    }

    private static Action RegisterResourceTools(
        Context ctx,
        ToolRuntime tools,
        Func<string, AcpMcpResourceRequest, ToolExecution, Task<object?>> request)
    {
        var disposers = new List<Action>(3);
        try
        {
            disposers.Add(tools.Register(CreateListResourcesTool(request), ctx));
            disposers.Add(tools.Register(CreateListResourceTemplatesTool(request), ctx));
            disposers.Add(tools.Register(CreateReadResourceTool(request), ctx));
        }
        catch (Exception)
        {
            // 上游 `ctx.effect(function* …)` 在第三个 yield 抛错时由 cordis 依次回滚
            // 前面已 yield 的清理条目；这里显式逆序释放，语义相同。
            for (var index = disposers.Count - 1; index >= 0; index--)
            {
                try
                {
                    disposers[index]();
                }
                catch (Exception)
                {
                    // 回滚必须继续释放其余已注册工具，不能被单个失败短路。
                }
            }

            throw;
        }

        return () =>
        {
            foreach (var dispose in disposers)
            {
                dispose();
            }
        };
    }

    private static ToolDefinition CreateListResourcesTool(
        Func<string, AcpMcpResourceRequest, ToolExecution, Task<object?>> request) =>
        DefineTool.Create(new DefineToolOptions
        {
            Name = "list_mcp_resources",
            Description = "List resources available from an MCP server.",
            Parameters = ListParameters(),
            Output = ResourceOutput(),
            Execute = (args, exec) =>
            {
                var map = ArgsOf(args);
                return request(
                    RequiredString(map, "server"),
                    new AcpMcpResourceRequest.ListResources(OptionalString(map, "cursor")),
                    exec.Execution);
            },
        });

    private static ToolDefinition CreateListResourceTemplatesTool(
        Func<string, AcpMcpResourceRequest, ToolExecution, Task<object?>> request) =>
        DefineTool.Create(new DefineToolOptions
        {
            Name = "list_mcp_resource_templates",
            Description = "List parameterized resource URI templates from an MCP server.",
            Parameters = ListParameters(),
            Output = ResourceOutput(),
            Execute = (args, exec) =>
            {
                var map = ArgsOf(args);
                return request(
                    RequiredString(map, "server"),
                    new AcpMcpResourceRequest.ListResourceTemplates(OptionalString(map, "cursor")),
                    exec.Execution);
            },
        });

    private static ToolDefinition CreateReadResourceTool(
        Func<string, AcpMcpResourceRequest, ToolExecution, Task<object?>> request) =>
        DefineTool.Create(new DefineToolOptions
        {
            Name = "read_mcp_resource",
            Description = "Read an MCP resource by URI from the named server. Use a listed URI or an expanded resource template.",
            Parameters = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["server"] = ServerParameter(),
                ["uri"] = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["type"] = "string",
                    ["required"] = true,
                    ["description"] = "Resource URI to read.",
                },
            },
            Output = ResourceOutput(),
            Execute = (args, exec) =>
            {
                var map = ArgsOf(args);
                return request(
                    RequiredString(map, "server"),
                    new AcpMcpResourceRequest.ReadResource(RequiredString(map, "uri")),
                    exec.Execution);
            },
        });

    private static Dictionary<string, object?> ListParameters() =>
        new(StringComparer.Ordinal)
        {
            ["server"] = ServerParameter(),
            ["cursor"] = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["type"] = "string",
                ["description"] = "Continuation cursor returned by this server.",
            },
        };

    private static Dictionary<string, object?> ServerParameter() =>
        new(StringComparer.Ordinal)
        {
            ["type"] = "string",
            ["required"] = true,
            ["description"] = "Configured MCP server name.",
        };

    private static ToolOutputSpec ResourceOutput() => new(
        new Dictionary<string, object?>(StringComparer.Ordinal) { ["type"] = "json" },
        (args, value) => [new TextBlock(RenderResourceResult(RequiredString(ArgsOf(args), "server"), value))]);

    private static IReadOnlyDictionary<string, object?> ArgsOf(object? args) =>
        args as IReadOnlyDictionary<string, object?> ?? EmptyArguments;

    private static readonly IReadOnlyDictionary<string, object?> EmptyArguments =
        new Dictionary<string, object?>(StringComparer.Ordinal);

    private static string RequiredString(IReadOnlyDictionary<string, object?> args, string name) =>
        args.TryGetValue(name, out var value) && value is string text
            ? text
            : throw new InvalidOperationException($"mcpResources: argument \"{name}\" is required");

    private static string? OptionalString(IReadOnlyDictionary<string, object?> args, string name) =>
        args.TryGetValue(name, out var value) && value is string text ? text : null;

    /// <summary>
    /// 渲染资源结果：把 <c>blob</c> 字段的 base64 字符串替换成一段说明，再加服务端归属前缀
    /// （上游 <c>mcp-resources/src/render.ts::renderResourceResult</c>）。
    /// </summary>
    /// <param name="server">发起请求的服务端名。</param>
    /// <param name="value">协议结果的无损 JSON 值。</param>
    /// <returns>一段以 <c>MCP server: &lt;server&gt;\n</c> 开头的紧凑 JSON 文本。</returns>
    /// <remarks>
    /// <b>只改模型看到的那份文本，不改程序化值。</b> 二进制内容仍以 base64 留在工具的规范值里，
    /// 供程序化调用方使用；模型历史里只看到"多少字符的二进制资源"这段占位说明，避免把
    /// 大量二进制塞进上下文。替换只针对对象里名为 <c>blob</c> 的字符串属性（与上游
    /// <c>JSON.stringify(value, replacer)</c> 判的是同一个键），其余值原样。
    /// </remarks>
    internal static string RenderResourceResult(string server, object? value)
    {
        var replaced = ReplaceBlobs(value);
        var node = JsonNodes.To(replaced);
        var rendered = node is null ? "null" : node.ToJsonString(RenderOptions);
        return $"MCP server: {server}\n{rendered}";
    }

    private static object? ReplaceBlobs(object? value)
    {
        switch (value)
        {
            case IReadOnlyDictionary<string, object?> map:
            {
                var copy = new Dictionary<string, object?>(map.Count, StringComparer.Ordinal);
                foreach (var (key, item) in map)
                {
                    copy[key] = key == "blob" && item is string blob
                        ? $"[binary resource: {blob.Length} base64 characters; available to programmatic callers]"
                        : ReplaceBlobs(item);
                }

                return copy;
            }

            case IEnumerable<object?> list:
            {
                var copy = new List<object?>();
                foreach (var item in list)
                {
                    copy.Add(ReplaceBlobs(item));
                }

                return copy;
            }

            default:
                return value;
        }
    }

    private string RenderServersText(object? scope)
    {
        var names = _layers
            .Merge(scope, layer => layer.Servers)
            .Keys
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();
        if (names.Count == 0)
        {
            return string.Empty;
        }

        var list = "[" + string.Join(",", names.Select(QuoteJsonString)) + "]";
        return "## MCP resource servers\n\n"
            + "Use list_mcp_resources, list_mcp_resource_templates, or read_mcp_resource with one of these names "
            + $"as the server argument: {list}.";
    }

    private static string QuoteJsonString(string value) =>
        "\"" + JsonEncodedText.Encode(value, JavaScriptEncoder.UnsafeRelaxedJsonEscaping).ToString() + "\"";

    private static void DisposeScopeQuietly(Scope scope)
    {
        try
        {
            var pending = scope.RawDispose();
            if (!pending.IsCompletedSuccessfully)
            {
                _ = pending.AsTask().ContinueWith(
                    static task => { _ = task.Exception; },
                    CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted,
                    TaskScheduler.Default);
            }
        }
        catch (Exception)
        {
            // 清理失败不阻断其余工具释放或后续服务端撤销。
        }
    }

    private sealed class ResourceLayer : IScopeLayer
    {
        public NamedEntries<AcpMcpResourceProvider> Servers { get; } =
            new(name => new InvalidOperationException(
                $"MCP resource server \"{name}\" is already registered in this scope"));

        public Action? DisposeTools { get; set; }

        public bool IsEmpty() => Servers.IsEmpty;
    }
}

/// <summary>
/// 服务端上下文注册的两条注入接缝（上游 <c>mcp-client/src/server-context.ts</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b><c>registerServerContext</c> 把连接发布给两个可选服务：</b><c>mcpResources</c>
/// 拿到资源提供者，<c>systemPrompt</c> 拿到唯一的 <c>mcp:&lt;server&gt;</c> 分区
/// （位置 <c>MCP_SERVERS</c>、字面量不插值、正文每次装配读取连接当前的归属指令）。
/// 两个服务都靠 <c>ctx.inject</c> 等待：服务缺席时注册不报错、只是不出现；服务出现后
/// 自动补上；注册随注册方 fiber 卸载一起撤下。
/// </para>
/// <para>
/// <b>为什么单独成类。</b> <see cref="AcpMcpPluginHost"/> 还要在启动失败回滚时撤下这两条
/// 注入；把"怎么挂"与"什么时候挂/撤"分开，回滚路径才能复用同一组注入句柄。
/// </para>
/// </remarks>
internal static class AcpMcpServerContext
{
    /// <summary>把一条连接的资源与指令发布给两个可选服务。</summary>
    /// <param name="ctx">服务端插件自己的注册作用域与释放归属。</param>
    /// <param name="server">已配置的服务端名。</param>
    /// <param name="resources">连接拥有的资源操作。</param>
    /// <param name="instructions">每次读取都返回当前归属指令（或空串）的提供者。</param>
    /// <returns>两条注入纤维的句柄，供启动失败时显式回滚。</returns>
    public static AcpMcpServerContextHandles Register(
        Context ctx,
        string server,
        AcpMcpResourceProvider resources,
        Func<string> instructions)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(server);
        ArgumentNullException.ThrowIfNull(resources);
        ArgumentNullException.ThrowIfNull(instructions);

        // 服务在场就同步注册（与上游 `ctx.inject` 在依赖满足时的同步行为一致），
        // 缺席时挂延迟注入等待服务出现；两条路径都留可显式撤下的句柄。
        Func<ValueTask> disposeResources;
        if (ctx.Get<AcpMcpResourceRuntime>(AcpMcpResourceRuntime.ServiceName, strict: false) is { } runtime)
        {
            var remove = runtime.Register(server, resources, ctx);
            disposeResources = () =>
            {
                remove();
                return ValueTask.CompletedTask;
            };
        }
        else
        {
            var fiber = ctx.Inject(
                new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    [AcpMcpResourceRuntime.ServiceName] = null,
                },
                (inner, _) =>
                {
                    if (inner.Get<AcpMcpResourceRuntime>(AcpMcpResourceRuntime.ServiceName, strict: false) is { } late)
                    {
                        late.Register(server, resources, inner);
                    }

                    return Effect.None.Instance;
                },
                $"mcp-client({server}): mcpResources");
            disposeResources = () => new ValueTask(fiber.DisposeAsync());
        }

        Func<ValueTask> disposePrompt;
        if (ctx.Get<PromptService>(PromptService.ServiceName, strict: false) is { } prompts)
        {
            var section = prompts.Section(
                new PromptSection
                {
                    Name = $"mcp:{server}",
                    Order = prompts.GetSectionOrder("MCP_SERVERS"),
                    Interpolate = false,
                    Text = PromptText.Dynamic(_ => instructions()),
                },
                ctx);
            disposePrompt = () => section.DisposeAsync();
        }
        else
        {
            var fiber = ctx.Inject(
                new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    [PromptService.ServiceName] = null,
                },
                (inner, _) =>
                {
                    if (inner.Get<PromptService>(PromptService.ServiceName, strict: false) is { } late)
                    {
                        _ = late.Section(
                            new PromptSection
                            {
                                Name = $"mcp:{server}",
                                Order = late.GetSectionOrder("MCP_SERVERS"),
                                Interpolate = false,
                                Text = PromptText.Dynamic(_ => instructions()),
                            },
                            inner);
                    }

                    return Effect.None.Instance;
                },
                $"mcp-client({server}): systemPrompt");
            disposePrompt = () => new ValueTask(fiber.DisposeAsync());
        }

        return new AcpMcpServerContextHandles(disposeResources, disposePrompt);
    }
}

/// <summary>服务端上下文两条注入的撤下句柄。</summary>
/// <param name="Resources">撤下 <c>mcpResources</c> 提供者注册的处置。</param>
/// <param name="SystemPrompt">撤下 <c>mcp:&lt;server&gt;</c> 分区的处置。</param>
internal sealed record AcpMcpServerContextHandles(Func<ValueTask> Resources, Func<ValueTask> SystemPrompt)
{
    /// <summary>撤下两条注入（提示词分区先撤，资源提供者后撤）。</summary>
    /// <returns>撤下完成。</returns>
    public async ValueTask DisposeAsync()
    {
        await SystemPrompt().ConfigureAwait(false);
        await Resources().ConfigureAwait(false);
    }
}
