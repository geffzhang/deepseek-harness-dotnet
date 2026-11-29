namespace Dsh.Tools.Fs;

using Dsh.Cordis;
using Dsh.SystemPrompt;
using Dsh.Tools;

using PromptService = Dsh.SystemPrompt.SystemPrompt;

/// <summary>
/// 文件系统工具族的装配（上游 <c>tool-fs/src/index.ts</c>，98 行）。
/// </summary>
/// <remarks>
/// <para>
/// <b>它只做装配：造三个定义、注册、按后端能力决定宣告面。</b> 执行语义全在各自的
/// <see cref="FsReadTool"/>／<see cref="FsWriteTool"/>／<see cref="FsEditTool"/> 里。
/// </para>
/// <para>
/// <b>三段 prompt 引导本片没搬（`C395`）。</b> 上游那三段是
/// "用 read 而不是 cat"、"覆盖前先读"、"优先用 edit 做定点修改"——它们是**条件文案**
/// （工具没注册时给空串），要 <c>ctx.systemPrompt.section</c> 的按作用域求值。
/// 本仓的 <see cref="Dsh.SystemPrompt.PromptSection"/> 支持按装配求值，但把三段接对
/// 需要再盘一次"工具是否已注册"的查询面；本片先把注册做对，prompt 留成独立一片。
/// </para>
/// </remarks>
public static class FsTools
{
    /// <summary>插件名（上游的包名）。</summary>
    public const string PluginName = "tool-fs";

    /// <summary>插件的装载声明。</summary>
    public static readonly Plugin Plugin = new(Apply, PluginName);

    /// <summary>把三个工具注册进 <c>tools</c> 服务。</summary>
    /// <param name="ctx">装载上下文。</param>
    /// <param name="config">可选的读上限覆盖（见 <see cref="CapsFrom"/>）。</param>
    /// <returns>注册生效的 effect。</returns>
    /// <exception cref="InvalidOperationException">
    /// 没有 <c>tools</c> 服务；或后端围栏但缺 <c>sandboxPolicy</c>（由 <see cref="FsSandboxController"/> 抛）。
    /// </exception>
    /// <remarks>
    /// <b>缺 <c>tools</c> 时响亮失败。</b> 一个"装上了但一个工具都没注册"的组合看起来像
    /// 部署成功——模型只是永远看不到这些工具，而那正是最难查的一类故障。
    /// </remarks>
    public static Effect Apply(Context ctx, object? config)
    {
        ArgumentNullException.ThrowIfNull(ctx);

        var caps = CapsFrom(config);
        var sandbox = new FsSandboxController(ctx);

        var runtime = ctx.Get<ToolRuntime>(ToolRuntime.ServiceName)
            ?? throw new InvalidOperationException(
                "tool-fs requires the tools service; load ToolRuntime before this plugin");
        var prompts = ctx.Get<PromptService>(PromptService.ServiceName)
            ?? throw new InvalidOperationException(
                "tool-fs requires the systemPrompt service; load PromptService before this plugin");

        // 三段引导按**当前作用域**求值（`C395`）：工具在这个作用域被遮蔽时给空串，
        // 空分区在渲染时被丢掉。查询必须走与执行同一张可见表（ToolRuntime.Get(name, scope)），
        // 否则"提示词说有、模型调不到"会在最坏的时候显形。
        _ = prompts.Section(Guidance(
            "tool:read", "TOOL_READ", prompts, runtime,
            "read", _ => ReadGuidance), ctx);
        _ = prompts.Section(Guidance(
            "tool:write", "TOOL_WRITE", prompts, runtime,
            "write", context => runtime.Get("write", context.Scope) is null
                ? string.Empty
                : "Read an existing file before overwriting it with write (the default fs-observation-policy requires it)"
                  + (runtime.Get("edit", context.Scope) is null
                      ? string.Empty
                      : " and prefer edit for targeted changes")
                  + "."), ctx);
        _ = prompts.Section(Guidance(
            "tool:edit", "TOOL_EDIT", prompts, runtime,
            "edit", _ => EditGuidance), ctx);

        var disposers = new List<Action>(3)
        {
            runtime.Register(FsReadToolDefinition.Create(ctx, caps), ctx),
            runtime.Register(FsWriteToolDefinition.Create(ctx, sandbox), ctx),
            runtime.Register(FsEditToolDefinition.Create(ctx, sandbox), ctx),
        };

        // 注册是"这个 fiber 的一部分"：卸载时三个定义一起撤，不留半套。
        _ = ctx.Effect(
            () => new Effect.Disposer(() =>
            {
                foreach (var dispose in disposers)
                {
                    dispose();
                }

                return ValueTask.CompletedTask;
            }),
            "tool-fs tool registrations");

        return Effect.None.Instance;
    }

    private const string ReadGuidance =
        "Use the read tool — not shell commands like cat — to inspect text files. "
        + "Use offset and limit to continue reading large files.";

    private const string EditGuidance =
        "Read a file before editing it (the default fs-observation-policy requires it), "
        + "unless you just created or edited it in this session.";

    /// <summary>造一条"本作用域注册了该工具才说话"的引导分区。</summary>
    private static PromptSection Guidance(
        string name,
        string orderKey,
        PromptService prompts,
        ToolRuntime runtime,
        string toolName,
        Func<AssembleContext, string> text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return new PromptSection
        {
            Name = name,
            Order = prompts.GetSectionOrder(orderKey),
            Text = PromptText.Dynamic(context =>
                runtime.Get(toolName, context.Scope) is null ? string.Empty : text(context)),
        };
    }

    /// <summary>从插件配置读读上限；没给就用默认。</summary>
    /// <param name="config">插件配置（可以是字典、<see cref="ReadToolCaps"/> 或 <see langword="null"/>）。</param>
    /// <returns>读上限。</returns>
    public static ReadToolCaps CapsFrom(object? config) => config switch
    {
        null => DefaultCaps,
        ReadToolCaps typed => typed,
        IReadOnlyDictionary<string, object?> map => DefaultCaps with
        {
            Limit = map.TryGetValue("limit", out var limit) && limit is int l ? l : DefaultCaps.Limit,
            MaxLineLength = map.TryGetValue("maxLineLength", out var chars) && chars is int c
                ? c
                : DefaultCaps.MaxLineLength,
            MaxBytes = map.TryGetValue("maxBytes", out var bytes) && bytes is int b ? b : DefaultCaps.MaxBytes,
            StreamMinSize = map.TryGetValue("streamMinSize", out var stream) && stream is int s
                ? s
                : DefaultCaps.StreamMinSize,
        },
        _ => throw new InvalidOperationException("tool-fs: unrecognized configuration object"),
    };

    /// <summary>默认读上限（三个常量各自有出处）。</summary>
    public static ReadToolCaps DefaultCaps { get; } = new(
        FsReadToolArgs.DefaultLimit,
        FsReadRender.DefaultMaxLineLength,
        FsReadRender.DefaultMaxBytes,
        FsReadToolArgs.DefaultStreamMinSize);
}
