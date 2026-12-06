namespace Dsh.AgentLoop;

using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using Dsh.Ai;
using Dsh.Cordis;
using Dsh.SystemPrompt;
using Dsh.Tools;
using PromptService = Dsh.SystemPrompt.SystemPrompt;

/// <summary>Admission and capture of the model's structured result for one child.</summary>
public sealed class StructuredSubagentOutput
{
    private const string ToolName = "structured_output";
    private static readonly ConditionalWeakTable<IAgent, StructuredSubagentOutput> Attachments = new();
    private readonly object _gate = new();
    private readonly Dictionary<ToolExecution, JsonObject> _staged = new(ReferenceEqualityComparer.Instance);
    private int _admissions;
    private long _inputVersion;
    private const string WaitForWork =
        "Wait for all delegated child tasks to finish and process pending messages before submitting structured output.";
    private (object Parent, JsonObject Value)? _pending;
    private JsonObject? _captured;

    private StructuredSubagentOutput() { }

    /// <summary>Whether a new message can still be accepted.</summary>
    public bool AcceptsInput
    {
        get
        {
            lock (_gate)
            {
                return IsOpen;
            }
        }
    }

    private bool IsOpen => _staged.Count == 0 && _pending is null && _captured is null;

    /// <summary>A snapshot of the committed result, or null before commit.</summary>
    public JsonObject? Captured
    {
        get
        {
            lock (_gate)
            {
                return _captured?.DeepClone().AsObject();
            }
        }
    }

    /// <summary>Runs synchronous input admission only while input is open, excluding concurrent staging.</summary>
    public bool TryAcceptInput(Action admit)
    {
        ArgumentNullException.ThrowIfNull(admit);
        lock (_gate)
        {
            if (!IsOpen)
            {
                return false;
            }

            _admissions++;
        }

        try
        {
            admit();
            return true;
        }
        finally
        {
            lock (_gate)
            {
                _admissions--;
                // Even an admission already running when the inbox was read may
                // have inserted input between that read and the attempt to stage.
                _inputVersion++;
            }
        }
    }

    /// <summary>Looks up an attachment by exact child identity.</summary>
    public static StructuredSubagentOutput? For(IAgent child) =>
        Attachments.TryGetValue(child, out var attachment) ? attachment : null;

    internal static void Attach(Context ctx, IAgent child, JsonSchemaNode schema)
    {
        var tools = ctx.Get<ToolRuntime>(ToolRuntime.ServiceName)!.At(ctx);
        var prompt = ctx.Get<PromptService>(PromptService.ServiceName)!;
        var lifecycle = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!.SubagentLifecycle;
        var state = new StructuredSubagentOutput();
        var parameters = (IReadOnlyDictionary<string, object?>)schema.Raw!;
        var output = JsonSchemaGuard.AssertObjectJsonSchema(JsonNodes.From(JsonNode.Parse("""
            {"type":"object","properties":{"recorded":{"type":"boolean","const":true}},"required":["recorded"],"additionalProperties":false}
            """)));
        tools.Register(new ToolDefinition(
            new ToolSchema(ToolName,
                "Report your final structured result. Call this exactly once, when your answer is complete; "
                + "the arguments must match this tool's parameter schema exactly.", parameters),
            new ToolOutputDefinition(output, (_, _) => [new TextBlock("Structured output recorded.")]),
            (args, run) =>
            {
                var violations = JsonSchemaValueValidation.Validate(schema, args);
                if (violations.Count > 0)
                {
                    throw new ToolArgsError(violations);
                }

                var value = JsonNodes.To(args)!.AsObject();
                while (true)
                {
                    long inputVersion;
                    lock (state._gate)
                    {
                        inputVersion = state._inputVersion;
                    }
                    var owned = lifecycle.CaptureDescendants(child);
                    if (child.Inbox.HasPending || owned.Pending.Count != 0 || owned.Descendants.Count != 0
                        || owned.Settlements.Count != 0 || owned.ExternalDescendants.Count != 0)
                    {
                        throw new InvalidOperationException(WaitForWork);
                    }

                    if (lifecycle.TryStageStructuredOutput(owned.Version, state, inputVersion, run.Execution, value))
                    {
                        break;
                    }
                }
                run.ConcludeTurn();
                return Task.FromResult<object?>(new Dictionary<string, object?> { ["recorded"] = true });
            }));
        prompt.Section(new PromptSection
        {
            Name = $"tool:{ToolName}",
            Order = prompt.GetSectionOrder("STRUCTURED_OUTPUT"),
            Text = "When you have your final answer, you MUST report it by calling the "
                + "`structured_output` tool with arguments matching its parameter schema exactly. "
                + "Do not finish with a plain text answer: only the tool call counts as your result.",
        }, ctx);
        tools.Guard(exec =>
        {
            lock (state._gate)
            {
                return state._pending is null && state._captured is null ? null
                    : $"structured output already recorded: the run is complete, so `{exec.Name}` is not executed";
            }
        });
        ctx.On(ToolEvents.Result, args =>
        {
            state.Observe((ToolExecution)args[0]!, (ToolExecutionResult)args[1]!);
            return null;
        });
        Attachments.Add(child, state);
    }

    internal bool TryStage(long inputVersion, ToolExecution execution, JsonObject value)
    {
        lock (_gate)
        {
            if (_admissions != 0)
            {
                throw new InvalidOperationException(WaitForWork);
            }
            if (inputVersion != _inputVersion)
            {
                return false;
            }
            if (_pending is not null || _captured is not null)
            {
                throw new InvalidOperationException($"structured output already recorded: the run is complete, so `{ToolName}` is not executed");
            }
            _staged.Add(execution, value);
            return true;
        }
    }

    private void Observe(ToolExecution exec, ToolExecutionResult result)
    {
        lock (_gate)
        {
            if (exec.Name == ToolName)
            {
                if (!_staged.Remove(exec, out var value) || result is ToolExecutionResult.Failure || _captured != null)
                {
                    return;
                }
                if (exec.Parent is null)
                {
                    _captured = value;
                }
                else
                {
                    _pending ??= (exec.Parent, value);
                }
            }
            else if (_pending is { } pending && ReferenceEquals(pending.Parent, exec.Token))
            {
                _pending = null;
                if (result is ToolExecutionResult.Success)
                {
                    _captured ??= pending.Value;
                }
            }
        }
    }
}

/// <summary>Configures structured output during unpublished child setup.</summary>
public static class StructuredSubagentOptions
{
    /// <summary>Adds a scoped structured output tool and prompt without replacing existing setup.</summary>
    public static CreateAgentOptions WithStructuredOutput(this CreateAgentOptions options, JsonObject schema)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(schema);
        var validated = JsonSchemaGuard.AssertObjectJsonSchema(JsonNodes.From(schema));
        return options with
        {
            Setup = async (ctx, child) =>
            {
                var commit = options.Setup is null ? null : await options.Setup(ctx, child).ConfigureAwait(false);
                StructuredSubagentOutput.Attach(ctx, child, validated);
                return commit;
            },
        };
    }
}
