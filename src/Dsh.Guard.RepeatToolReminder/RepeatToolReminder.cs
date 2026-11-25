namespace Dsh.Guard.RepeatToolReminder;

using System.Runtime.CompilerServices;

using Dsh.AgentLoop;
using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Tools;

/// <summary>插件的装载配置（上游 <c>Config</c> 接口；字段默认值与上游一致）。</summary>
/// <remarks>
/// <para>
/// <b>⚠️ 校验 fail-loud 发生在装载期（<see cref="RepeatToolReminder.Apply"/> 里），
/// 绝不静默回退。</b> 上游注释原话：misconfiguration fails loud——空 <c>thresholds</c>、
/// 非整数、小于 2、重复，都在插件装载时抛，而不是装出一个永远不响的空壳。
/// </para>
/// <para>
/// <b>⚠️ <c>include</c>/<c>exclude</c> 是调用期的 <c>*</c> 通配谓词，不是注册表引用。</b>
/// 一个匹配不到任何已注册工具的模式仍然合法——<c>exclude: [mcp_*]</c> 在不装载任何
/// MCP 工具的部署里也必须合法。
/// </para>
/// </remarks>
public sealed record RepeatToolReminderConfig(
    IReadOnlyList<int>? Thresholds = null,
    IReadOnlyList<string>? Include = null,
    IReadOnlyList<string>? Exclude = null,
    int? ArgumentsPreviewChars = null);

/// <summary>本插件注入的每条提醒都带着这个来源标签（上游 <c>MessageSourceMap</c> 的 <c>kind</c>）。</summary>
/// <remarks>
/// <para>
/// <b>⚠️ 标签是承重的（上游原话 the label is load-bearing）。</b> 没有标签的上下文
/// 会在派生历史里渲染成一条用户提问 —— 那会让"提醒"看起来像用户自己说的话。
/// </para>
/// <para>
/// <b>⚠️ 本仓的来源是封闭集合，插件来源走 <see cref="OpaqueMessageSource"/>（<c>N035</c>）。</b>
/// 上游用 <c>declare module</c> 往 <c>MessageSourceMap</c> 里加一条新来源类型；
/// 本仓的来源是"类型即判别"的封闭 switch（落盘编码与回放各有一张），
/// 自定义 <see cref="MessageSource"/> 子类会在 <c>SessionMessageNode.Encode</c> 处落不下来
/// （症状：<c>invalid persisted inbox splice</c>，本片集成判据抓出来的）。
/// <see cref="OpaqueMessageSource"/> 正是为此存在：<c>kind</c> 与 <c>form</c> 精确、
/// 其余字段原样写回、不重拼——与上游"新 kind 的载荷原样往返"等价。
/// </para>
/// </remarks>
public static class RepeatToolReminderSource
{
    /// <summary>线上与持久记录里的判别标记（协议常量，改它等于改持久格式）。</summary>
    public const string MarkerKind = "repeat-tool-reminder";

    /// <summary>给模型看的一条通知，摘要点名重复的那次调用。</summary>
    /// <param name="summary">摘要（上游 <c>${tool} × ${count}</c>）。</param>
    /// <returns>带 kind 与 notice-form 的来源载体。</returns>
    public static MessageSource Create(string summary) =>
        new OpaqueMessageSource(MarkerKind, "{\"kind\":\"" + MarkerKind
            + "\",\"form\":\"notice\",\"summary\":" + RepeatToolReminder.JsonQuote(summary) + "}")
        {
            Form = new NoticeMessageSourceForm(summary),
        };
}

/// <summary>
/// 建议性的逐代理重复调用检测器（上游 <c>packages/guard/repeat-tool-reminder</c>）。
/// 它在事后决定里补充已记录的模型上下文，<b>不否决、不重写</b>调用。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 计数发生在 post-execute，而不是 pre-execute。</b> 被拒的调用也流经这条瀑布
/// （<c>ToolRuntime.execute</c> 把 deny 走同一管线）——模型反复砸一个被拒的调用
/// 正是值得打破的循环（上游注释原话）。
/// </para>
/// <para>
/// <b>⚠️ 观察-补充，从不否决：先计数、再委派、然后把提醒折进下游的决定。</b>
/// 先计数 ⇒ 无论下游结果如何状态都推进；委派 ⇒ 后面的监听器仍可以拦截或替换；
/// 折叠 ⇒ <c>additionalContexts</c> 同时骑在 block 与非 block 两支上——
/// 被拦的调用同样收到提醒。
/// </para>
/// <para>
/// <b>⚠️ 链键用全量 canonical 串，提醒文本才截断。</b> 截断只约束模型可见的文字；
/// 若链键也用截断后的串，两个只在长参数尾部不同的调用会被误判成同一次。
/// </para>
/// <para>
/// <b>⚠️ 用户插话改变上下文；跨过它的重复不是循环。</b> pre-step 是纯重置钩子：
/// 总是委派、不附加、不否决。
/// </para>
/// </remarks>
public static class RepeatToolReminder
{
    /// <summary>插件的显示名（上游 <c>export const name</c>）。</summary>
    public const string PluginName = "repeat-tool-reminder";

    /// <summary>插件的声明（上游 <c>apply</c> 的导出形态）。</summary>
    /// <remarks>
    /// <b>宿主显式把它注册进 <see cref="PluginTable"/>。</b> 不做按程序集名的反射发现
    /// ——AOT 与裁剪安全（路线图批次范围），注册是配置而不是推断。
    /// </remarks>
    public static readonly Plugin Declaration =
        new(Apply, name: PluginName);

    /// <summary>第一条阈值的温和提醒（文案逐字对齐上游，键在 <c>thresholds[0]</c> 而不是字面量 3）。</summary>
    public const string GentleReminder =
        "You are repeating the exact same tool call with identical arguments. "
        + "Carefully analyze the previous result before calling again: if the task is "
        + "not complete, try a different approach or different arguments instead of "
        + "repeating the call.";

    /// <summary>装载入口：校验配置、挂两条瀑布监听器。</summary>
    /// <param name="ctx">插件上下文；监听器的作用域随它卸载。</param>
    /// <param name="config">宿主给的配置（<see cref="RepeatToolReminderConfig"/> 或 null＝全默认）。</param>
    /// <returns>空 effect（监听器的生命周期由插件作用域承载）。</returns>
    /// <exception cref="ArgumentException">配置不合法（fail-loud，见 <see cref="RepeatToolReminderConfig"/>）。</exception>
    public static Effect Apply(Context ctx, object? config)
    {
        var settings = ResolveConfig(config);
        var thresholds = ValidateThresholds(settings.Thresholds ?? [3, 5, 8]);
        var includePatterns = (settings.Include ?? []).Select(WildcardToRegExp).ToArray();
        var excludePatterns = (settings.Exclude ?? []).Select(WildcardToRegExp).ToArray();
        var previewChars = settings.ArgumentsPreviewChars ?? 500;
        if (previewChars < 1)
        {
            throw new ArgumentException(
                $"{PluginName}: invalid argumentsPreviewChars {previewChars} — must be an integer >= 1");
        }

        var chains = new ConditionalWeakTable<object, ChainCell>();
        var state = new RuntimeState(thresholds, includePatterns, excludePatterns, previewChars, chains);

        _ = ctx.On(ToolEvents.PostExecute, args => OnPostExecute(args, state));
        _ = ctx.On(AgentEventNames.PreStep, args => OnPreStep(args, chains));
        return Effect.None.Instance;
    }

    private sealed record RuntimeState(
        int[] Thresholds,
        System.Text.RegularExpressions.Regex[] Include,
        System.Text.RegularExpressions.Regex[] Exclude,
        int PreviewChars,
        ConditionalWeakTable<object, ChainCell> Chains);

    private sealed class ChainCell(string key, int count)
    {
        public string Key { get; set; } = key;
        public int Count { get; set; } = count;
    }

    private static RepeatToolReminderConfig ResolveConfig(object? config) => config switch
    {
        null => new RepeatToolReminderConfig(),
        RepeatToolReminderConfig typed => typed,
        _ => throw new ArgumentException(
            $"{PluginName}: config must be {nameof(RepeatToolReminderConfig)}, got {config.GetType().Name}"),
    };

    /// <summary>把 <c>*</c> 通配符编译成锚定正则；其余每个正则元字符都按字面匹配（上游同款转义）。</summary>
    internal static System.Text.RegularExpressions.Regex WildcardToRegExp(string pattern)
    {
        var escaped = System.Text.RegularExpressions.Regex.Escape(pattern)
            .Replace(@"\*", ".*", StringComparison.Ordinal);
        return new System.Text.RegularExpressions.Regex("^" + escaped + "$", System.Text.RegularExpressions.RegexOptions.None);
    }

    /// <summary>深度键排序，让只差属性顺序的两个参数对象规范化成同一个串。</summary>
    /// <remarks>
    /// 参数到达时就是循环里 <c>JSON.parse</c> 的输出（或坏 JSON 的原始字符串回退），
    /// 所以 JSON 的值域就是整个输入域——没有 bigint、环或 <see langword="undefined"/> 要处理。
    /// </remarks>
    private static string Canonicalize(object? arguments)
    {
        // 参数两种形态：JSON 文本（string）或已解析的 JsonElement/其它树。两种都先取文本再排序。
        // ⚠️ AOT 安全：不做反射序列化（IL2026/IL3050）。参数到达时是循环里
        //    JSON.parse 的产物（JsonElement）或坏 JSON 的原始字符串回退（string）；
        //    其它形状按 ToString 比较——那是本仓没有声明的输入域，自洽即可。
        var text = arguments switch
        {
            null => "null",
            string raw => raw.Length == 0 ? "null" : raw,
            System.Text.Json.JsonElement element => element.GetRawText(),
            _ => arguments.ToString() ?? "null",
        };
        var sorted = SortJsonText(text);
        return sorted;
    }

    /// <summary>把一段 JSON 文本做深度键排序后重新序列化（手写解析，AOT 安全）。</summary>
    private static string SortJsonText(string text)
    {
        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(text);
            return WriteSorted(document.RootElement);
        }
        catch (System.Text.Json.JsonException)
        {
            // ⚠️ 坏 JSON 的原始字符串回退（上游同样）：解析不了就按原文比较，
            //    两个"同样的坏参数"仍然构成重复。
            return text;
        }
    }

    private static string WriteSorted(System.Text.Json.JsonElement element) => element.ValueKind switch
    {
        System.Text.Json.JsonValueKind.Array => "[" + string.Join(",",
            element.EnumerateArray().Select(WriteSorted)) + "]",
        // ⚠️ JsonEncodedText.ToString() 只给转义后的**值**，不带引号——
        //    属性名与字符串值都要自己包引号，否则 {q:same} 丢引号（本片判据抓出来的真缺陷）。
        System.Text.Json.JsonValueKind.Object => "{" + string.Join(",",
            element.EnumerateObject()
                .OrderBy(static property => property.Name, StringComparer.Ordinal)
                .Select(property =>
                    "\"" + System.Text.Json.JsonEncodedText.Encode(property.Name).ToString() + "\""
                    + ":" + WriteSorted(property.Value))) + "}",
        System.Text.Json.JsonValueKind.String => "\""
            + System.Text.Json.JsonEncodedText.Encode(element.GetString() ?? string.Empty).ToString() + "\"",
        System.Text.Json.JsonValueKind.Number => element.GetRawText(),
        System.Text.Json.JsonValueKind.True => "true",
        System.Text.Json.JsonValueKind.False => "false",
        System.Text.Json.JsonValueKind.Null => "null",
        _ => element.GetRawText(),
    };

    /// <summary>给详细提醒引用的参数做头截断，并标出省略了多少。</summary>
    internal static string PreviewArguments(string canonical, int cap) =>
        canonical.Length <= cap
            ? canonical
            : canonical[..cap] + $"… (+{canonical.Length - cap} more chars)";

    /// <summary>校验 <c>thresholds</code> 的 fail-loud 契约，并返回升序副本（分级规则读 <c>thresholds[0]</c>）。</summary>
    internal static int[] ValidateThresholds(IReadOnlyList<int> values)
    {
        if (values.Count == 0)
        {
            throw new ArgumentException($"{PluginName}: `thresholds` must not be empty");
        }

        foreach (var value in values)
        {
            if (value < 2)
            {
                throw new ArgumentException(
                    $"{PluginName}: invalid threshold {value} — every threshold must be an integer >= 2");
            }
        }

        if (values.Distinct().Count() != values.Count)
        {
            throw new ArgumentException($"{PluginName}: `thresholds` must not contain duplicates");
        }

        return [.. values.OrderBy(static value => value)];
    }

    /// <summary>这条调用要不要进链（未跟踪的调用是透明的：既不计数也不重置）。</summary>
    private static bool IsTracked(string toolName, System.Text.RegularExpressions.Regex[] include, System.Text.RegularExpressions.Regex[] exclude)
    {
        if (include.Length > 0 && !include.Any(pattern => pattern.IsMatch(toolName)))
        {
            return false;
        }

        return !exclude.Any(pattern => pattern.IsMatch(toolName));
    }

    /// <summary>推进这个代理的链一次，若本次的连击数命中阈值则返回要投递的提醒。</summary>
    private static UserMessage? Observe(ToolExecution exec, RuntimeState state)
    {
        // 直接 `ctx.tools.execute()` 的调用者没有模型可提醒、也没有可键控的 id；
        // 只有 agent-loop 的调用参与。
        if (exec.Agent is null)
        {
            return null;
        }

        if (!IsTracked(exec.Name, state.Include, state.Exclude))
        {
            return null;
        }

        var canonical = Canonicalize(exec.Arguments);
        var key = "[" + JsonQuote(exec.Name) + "," + JsonQuote(canonical) + "]";
        if (!state.Chains.TryGetValue(exec.Agent, out var chain))
        {
            chain = new ChainCell(key, 0);
            state.Chains.Add(exec.Agent, chain);
        }

        chain.Count = chain.Key == key ? chain.Count + 1 : 1;
        chain.Key = key;

        if (!state.Thresholds.Contains(chain.Count))
        {
            return null;
        }

        var text = chain.Count == state.Thresholds[0]
            ? GentleReminder
            : DetailedReminder(exec.Name, chain.Count, PreviewArguments(canonical, state.PreviewChars));
        var summary = $"{exec.Name} × {chain.Count}";
        return Messages.CreateUserMessage(
            [new TextBlock(text)],
            RepeatToolReminderSource.Create(summary));
    }

    /// <summary>详细版提醒：点名工具、连击长度与规范参数。</summary>
    internal static string DetailedReminder(string toolName, int count, string canonicalArguments) =>
        "Repeated tool call detected:\n"
        + $"- tool: {toolName}\n"
        + $"- consecutive_calls: {count}\n"
        + $"- arguments: {canonicalArguments}\n"
        + "The repeated calls are not making progress. Do not call this tool with "
        + "these exact arguments again. Inspect the latest result and choose a "
        + "different action, different arguments, or finish the task if enough "
        + "evidence has been gathered.";

    /// <summary>把本插件的提醒放在最前，保住每个下游上下文的来源与元数据。</summary>
    private static IReadOnlyList<UserMessage>? Prepend(UserMessage ours, IReadOnlyList<UserMessage>? theirs) =>
        [ours, .. theirs ?? []];

    /// <summary>取瀑布参数末尾的 next 委托；缺它就是调用方的协议错误（fail-loud）。</summary>
    private static Func<object?> NextOf(object?[] args) =>
        args[^1] as Func<object?>
        ?? throw new InvalidOperationException("waterfall args did not carry a next delegate");

    /// <summary>认不出的载荷原样转发（EventBridge 先例）。</summary>
    private static object? Forward(object?[] args) =>
        args[^1] as Func<object?> is { } next ? next() : null;

    private static object? OnPostExecute(object?[] args, RuntimeState state)
    {
        // ⚠️ 形状保护：认不出的载荷按"没有意见"原样转发（EventBridge 先例），绝不误发提醒。
        if (args.Length < 2 || args[0] is not ToolExecution exec)
        {
            return Forward(args);
        }

        var reminder = Observe(exec, state);
        var next = NextOf(args);
        if (reminder is null)
        {
            return next();
        }

        // ⚠️ 先计数、再委派、然后折叠（类型文档的三步）。next 的产出可能是
        //    Task<object?>（真派发管线）或直接的 decision——两种都折叠。
        return AwaitAndFold(next(), reminder);
    }

    private static async Task<object?> AwaitAndFold(object? downstream, UserMessage reminder)
    {
        var decision = downstream is Task<object?> task ? await task.ConfigureAwait(false) : downstream;
        return decision switch
        {
            PostToolDecision.Block block => block with
            {
                AdditionalContexts = Prepend(reminder, block.AdditionalContexts),
            },
            PostToolDecision.AcceptContent content => content with
            {
                AdditionalContexts = Prepend(reminder, content.AdditionalContexts),
            },
            PostToolDecision.AcceptValue value => value with
            {
                AdditionalContexts = Prepend(reminder, value.AdditionalContexts),
            },
            _ => downstream,
        };
    }

    private static object? OnPreStep(object?[] args, ConditionalWeakTable<object, ChainCell> chains)
    {
        if (args.Length < 2 || args[0] is not AgentPreStepPayload payload)
        {
            return Forward(args);
        }

        if (payload.Messages.Any(static message => message.Source is UserMessageSource))
        {
            // ⚠️ 用户插话 ⇒ 删链（跨过它的重复不是循环）。键是这个代理本身。
            chains.Remove(payload.Agent);
        }

        // 纯重置钩子：总是委派（不附加、不否决）。
        return NextOf(args)();
    }

    /// <summary>最小 JSON 字符串转义（链键是内部比较值，自洽即可）。</summary>
    internal static string JsonQuote(string text)
    {
        var builder = new System.Text.StringBuilder(text.Length + 2);
        builder.Append('"');
        foreach (var character in text)
        {
            switch (character)
            {
                case '"': builder.Append("\\\""); break;
                case '\\': builder.Append("\\\\"); break;
                case '\n': builder.Append("\\n"); break;
                case '\r': builder.Append("\\r"); break;
                case '\t': builder.Append("\\t"); break;
                default:
                    if (character < ' ')
                    {
                        builder.Append("\\u").Append(((int)character).ToString("x4"));
                    }
                    else
                    {
                        builder.Append(character);
                    }

                    break;
            }
        }

        builder.Append('"');
        return builder.ToString();
    }
}
