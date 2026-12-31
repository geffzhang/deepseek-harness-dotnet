namespace Dsh.AgentLoop;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Session;
using Dsh.Tools;

/// <summary>
/// 全局命名的 <c>send_message</c>／<c>interrupt_agent</c> 子代理控制工具
/// （对齐上游 <c>packages/subagent/tool-subagent-control/src/index.ts</c>）。
/// </summary>
/// <remarks>
/// <b>薄适配，不自带权限判定。</b> 驻留、冷恢复、祖先中断授权与目录投影都归
/// <see cref="SubagentRuntime"/> 与 <see cref="ISubagentCatalogQuery"/>；这两个工具只负责
/// 模型侧 schema、调用代理身份检查与结果投影，随挂载 fiber 一起卸载（HMR 安全）。
/// <c>list_agents</c> 是独立可加载的 <see cref="SubagentListAgents"/> 插件，对应上游
/// <c>tool-subagent-list-agents</c>。
/// </remarks>
public static class SubagentControlTools
{
    public const string ServiceName = "tool-subagent-control";

    public static readonly Plugin Plugin = new(
        static (context, _) => InstallEffect(context),
        ServiceName,
        new Dictionary<string, object?>
        {
            [ToolRuntime.ServiceName] = null,
            [SubagentRuntime.ServiceName] = null,
        });

    /// <summary>在上下文上注册两件全局控制工具；返回 fiber 拆卸句柄。</summary>
    public static IEffectHandle Install(Context ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        return ctx.Effect(() => InstallEffect(ctx), ServiceName);
    }

    private static Effect InstallEffect(Context ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var tools = ctx.Get<ToolRuntime>(ToolRuntime.ServiceName)
            ?? throw new InvalidOperationException($"subagent control tools require the {ToolRuntime.ServiceName} service");
        var runtime = ctx.Get<SubagentRuntime>(SubagentRuntime.ServiceName)
            ?? throw new InvalidOperationException($"subagent control tools require the {SubagentRuntime.ServiceName} service");

        var definitions = new[] { SendMessageDefinition(runtime), InterruptAgentDefinition(runtime) };
        var removals = new List<Action>(definitions.Length);
        try
        {
            foreach (var definition in definitions)
                removals.Add(tools.Register(definition, ctx));
        }
        catch
        {
            for (var index = removals.Count - 1; index >= 0; index--)
                removals[index]();
            throw;
        }
        return new Effect.Disposers(removals.Select(remove => (DisposableFn)(() =>
        {
            remove();
            return ValueTask.CompletedTask;
        })).ToArray());
    }

    private static ToolDefinition SendMessageDefinition(SubagentRuntime runtime)
    {
        var parameters = new Dictionary<string, object?>
        {
            ["agent_id"] = SubagentControlToolHelpers.StringField(
                "The agent id of your direct continuable child, or your direct parent when you are a resident continuable child.",
                true),
            ["message"] = SubagentControlToolHelpers.StringField("The message to deliver to the agent.", true),
        };
        var output = new Dictionary<string, object?>
        {
            ["type"] = "object", ["additionalProperties"] = false,
            ["properties"] = new Dictionary<string, object?>
            {
                ["messageId"] = SubagentControlToolHelpers.StringField("Delivered message id.", true),
            },
        };
        return DefineTool.Create(new()
        {
            Name = "send_message",
            Description = "Send a message to an agent. A working agent receives it at its next step; an idle agent starts a new turn with it. "
                + "Returns delivery confirmation, not the agent's answer.",
            Parameters = parameters,
            Output = new(output, (args, _) =>
            {
                var id = SubagentControlToolHelpers.AsString(SubagentControlToolHelpers.AsFields(args), "agent_id");
                return [new TextBlock($"message delivered to agent {id}")];
            }),
            IsConcurrencySafe = _ => true,
            Execute = async (args, run) =>
            {
                var sender = SubagentControlToolHelpers.CallingAgent(run, "send_message");
                var fields = SubagentControlToolHelpers.AsFields(args);
                var message = SubagentControlToolHelpers.AsString(fields, "message");
                var messageId = await runtime.SendMessageAsync(
                    sender,
                    new SessionId(SubagentControlToolHelpers.AsString(fields, "agent_id")),
                    [new TextBlock(message)],
                    run.Signal.Token).ConfigureAwait(false);
                return new Dictionary<string, object?> { ["messageId"] = messageId.Value };
            },
        });
    }

    private static ToolDefinition InterruptAgentDefinition(SubagentRuntime runtime)
    {
        var parameters = new Dictionary<string, object?>
        {
            ["agent_id"] = SubagentControlToolHelpers.StringField(
                "The id of an agent created under you: your direct child or a deeper descendant.",
                true),
        };
        var output = new Dictionary<string, object?>
        {
            ["type"] = "object", ["additionalProperties"] = false,
            ["properties"] = new Dictionary<string, object?>
            {
                ["accepted"] = new Dictionary<string, object?> { ["type"] = "boolean", ["required"] = true },
            },
        };
        return DefineTool.Create(new()
        {
            Name = "interrupt_agent",
            Description = "Ask a subagent to stop its current work. This call returns without waiting for it to stop. "
                + "You can continue a local direct child's conversation later with send_message. "
                + "External executions stop permanently and cannot receive follow-ups. Subagents it started will keep running.",
            Parameters = parameters,
            Output = new(output, (args, _) =>
            {
                var id = SubagentControlToolHelpers.AsString(SubagentControlToolHelpers.AsFields(args), "agent_id");
                return [new TextBlock($"interrupt requested for agent {id}")];
            }),
            IsConcurrencySafe = _ => true,
            Execute = (args, run) =>
            {
                var caller = SubagentControlToolHelpers.CallingAgent(run, "interrupt_agent");
                runtime.Interrupt(
                    new SessionId(SubagentControlToolHelpers.AsString(SubagentControlToolHelpers.AsFields(args), "agent_id")),
                    new SubagentInterruptAuthority.Ancestor(caller));
                return Task.FromResult<object?>(new Dictionary<string, object?> { ["accepted"] = true });
            },
        });
    }
}

internal static class SubagentControlToolHelpers
{
    internal static IAgent CallingAgent(ToolRunContext run, string toolName) =>
        run.Execution.Agent as IAgent
        ?? throw new InvalidOperationException($"{toolName} requires a calling agent (exec.agent was undefined)");

    internal static IReadOnlyDictionary<string, object?> AsFields(object? args) =>
        args as IReadOnlyDictionary<string, object?>
        ?? throw new InvalidOperationException("subagent control tool arguments must be an object");

    internal static IReadOnlyDictionary<string, object?> AsMap(object? value) =>
        value as IReadOnlyDictionary<string, object?>
        ?? throw new InvalidOperationException("list_agents output entries must be objects");

    internal static string AsString(IReadOnlyDictionary<string, object?> fields, string name) =>
        fields.TryGetValue(name, out var value) && value is string text
            ? text
            : throw new InvalidOperationException($"subagent control tool `{name}` must be a string");

    internal static Dictionary<string, object?> StringField(string description, bool required = false)
    {
        var field = new Dictionary<string, object?> { ["type"] = "string", ["description"] = description };
        if (required) field["required"] = true;
        return field;
    }
}
