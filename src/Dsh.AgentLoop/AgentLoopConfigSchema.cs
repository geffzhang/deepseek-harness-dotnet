namespace Dsh.AgentLoop;

using System.Globalization;
using Dsh.Ai;
using Dsh.Cosmokit;
using Dsh.Schema;
using Dsh.Session;

/// <summary>声明式代理的配置 schema 与它的解析入口（上游 <c>AgentLoop.Config</c> 面的 <c>z</c>）。</summary>
/// <remarks>
/// <para>
/// <b>声明逐字对应上游 <c>static Config</c> 的 schemastery 链。</b>
/// <c>maxParallelToolCalls</c>：<c>step(1).min(1).default(10).volatile()</c>；
/// <c>agents</c> 数组缺省为空（本仓 <see cref="SchemaNode.Array(SchemaNode)"/> 天生带空列表
/// 缺省值，即上游 <c>.default([])</c>），每条里 <c>id</c> 必填、<c>sessionId</c> 有
/// <c>min(1)</c> 而 <c>resumeSessionId</c> **没有**——这半边不对称是刻意的：
/// 空串的 session 是"一个身份"，空串的 resume 是"没写"（见
/// <see cref="AgentLoopAdmission.ValidateConfiguredAgents"/> 的备注）。
/// </para>
/// <para>
/// <b><see cref="Parse"/> 抛错时机对应上游的加载路径。</b> 上游 <c>schema(data)</c> 在
/// 配置装载时抛、构造函数拿到的是已规范化的对象；本仓装载器在 B4 才落，所以现在这条
/// 入口先由判据直接驱动，差异账里"加载层还没调用它"这件事仍是 <c>gap</c>（C264）。
/// ⚠️ **§369 时效标注**：上面是 B3.4h 时点的快照，按 §337 保留作历史。
/// <see cref="Parse"/> 现在有生产调用方 <see cref="AgentLoop.Plugin"/>，装载期坏配置仍由它抛；
/// 本文件的 16 条判据改成「单元判据」，真入口判据另落 <c>AgentLoopConfigLoadTests</c>。
/// ⚠️ 探针实测：装载入口<b>不能</b>把 <see cref="Node"/> 挂给内核的
/// <c>Fiber.ResolveConfig</c> 再二次 <see cref="Parse"/>——<c>.Volatile()</c> 会被包成
/// <c>VolatileRef</c>，二次校验必报 <c>expected number but got [object Object]</c>。
/// 消息前缀 <c>invalid config: </c> 与上游装载路径一致，只带第一条问题——上游
/// <c>resolve</code> 在第一个失败处就抛，从不收集。
/// </para>
/// <para>
/// <b>超过 <see cref="int.MaxValue"/> 的整数在这里被显式拒（C265，方向更严）。</b>
/// schema 层能表达到 2^53−1（<c>maxTokens</c> 的 <c>max</c>），但
/// <see cref="AgentOptions.MaxTokens"/> 与 <see cref="AgentLoopConfig.MaxParallelToolCalls"/>
/// 都是 <see cref="int"/>：与其让大值静默截断或溢出，不如在解析入口当场拒——
/// 上游没有对应的拒绝路径，这是 C263"安全整数装不进 int"的另一半。
/// </para>
/// </remarks>
public static class AgentLoopConfigSchema
{
    /// <summary>声明式代理配置的 schema（上游 <c>AgentLoop.Config</c> 的声明本体）。</summary>
    public static readonly SchemaNode Node = SchemaNode.Object(new Dictionary<string, SchemaNode>(StringComparer.Ordinal)
    {
        ["maxParallelToolCalls"] = SchemaNode.Number()
            .Step(1)
            .Min(1)
            .Default(AgentLoopConfig.DefaultMaxParallelToolCalls)
            .Volatile(),
        ["agents"] = SchemaNode.Array(SchemaNode.Object(new Dictionary<string, SchemaNode>(StringComparer.Ordinal)
        {
            ["id"] = SchemaNode.String().Required(),
            ["sessionId"] = SchemaNode.String().Min(1),
            ["provider"] = SchemaNode.String(),
            ["model"] = SchemaNode.String(),
            ["reasoningEffort"] = SchemaNode.String().Min(1),
            ["maxTokens"] = SchemaNode.Number().Step(1).Min(1).Max(9007199254740991),
            ["cwd"] = SchemaNode.String(),
            // 上游故意没有 min(1)：空串 resume 由准入规则当作"没写"，schema 不替它把关。
            ["resumeSessionId"] = SchemaNode.String(),
        })),
    });

    /// <summary>校验原始配置并规范化为 <see cref="AgentLoopConfig"/>（上游 <c>schema(data)</c> 后的进入点）。</summary>
    /// <param name="raw">装载层交来的原始配置。</param>
    /// <returns>规范化后的配置。</returns>
    /// <exception cref="InvalidOperationException">schema 拒绝了它；消息为 <c>invalid config: </c> 加第一条问题。</exception>
    /// <remarks>
    /// 缺席的 <c>maxParallelToolCalls</c> 落到缺省 10（上游 <c>.volatile()</c> 使配置文件里
    /// 的写入成为易失覆盖，本仓以 <see cref="VolatileRef"/> 包装表示同一件事）；
    /// 缺席的 <c>agents</c> 落到空列表。<see cref="AgentLoopConfig.DefaultMaxParallelToolCalls"/>
    /// 这颗常量既是 schema 缺省值也是 <see cref="AgentLoopConfig"/> 的属性缺省值——同一规则
    /// 写两遍是刻意的（差异账里记过：删任一处都要有判据能打红）。
    /// </remarks>
    public static AgentLoopConfig Parse(object? raw)
    {
        var result = Node.Validate(raw);
        if (result.Issues is { Count: > 0 })
        {
            throw new InvalidOperationException($"invalid config: {result.Issues[0].Message}");
        }

        return FromResolved(result.Value);
    }

    /// <summary>把**内核已经校验并规范化**的配置树收成 <see cref="AgentLoopConfig"/>。</summary>
    /// <param name="resolved"><c>Fiber.ResolveConfig</c> 交给插件 callback 的那棵树。</param>
    /// <returns>规范化后的配置。</returns>
    /// <remarks>
    /// <b>⚠️ 这里不能再调 <see cref="Parse"/>（§369 探针实测，§420 复核仍成立）。</b>
    /// 一旦把 <see cref="Node"/> 挂给 <c>Plugin.Config</c>，内核的 <c>SchemaResolver</c>
    /// 会把 <c>.Volatile()</c> 字段包成 <see cref="VolatileRef"/> 再交给 callback；
    /// 二次 <c>Node.Validate</c> 必报
    /// <c>$.maxParallelToolCalls expected number but got [object Object]</c>。
    /// 所以 <c>AgentLoop.Plugin</c> 走这一条：先 <see cref="UnwrapVolatile"/> 再收字段，
    /// 校验只发生一次（内核在 callback 之前，与上游 <c>static Config</c> 由 Cordis 校验同形）。
    /// <see cref="Parse"/> 仍给单元判据与其它调用方用，行为逐字不变。
    /// </remarks>
    public static AgentLoopConfig FromResolved(object? resolved)
    {
        var data = (IDictionary<string, object?>)resolved!;
        // ⚠️ §422：这里只把值收进 init 快照做「装载期 int32 守卫」，同时把**引用本身**
        // 交给 AgentLoopConfig.LiveMaxParallelToolCalls。少这一行，Loader 的
        // VolatileRef.Update 换掉的快照就没有任何消费者 —— §422 探针实测
        // fiberCap 4→1→2 而 AgentLoop.Config 一路停在 4。
        var cap = data["maxParallelToolCalls"];
        return new AgentLoopConfig
        {
            MaxParallelToolCalls = ReadInt(UnwrapVolatile(data["maxParallelToolCalls"]), "maxParallelToolCalls"),
            LiveMaxParallelToolCalls = cap as VolatileRef,
            Agents = ReadAgents((IList<object?>)data["agents"]!),
        };
    }

    private static object? UnwrapVolatile(object? value) =>
        value is VolatileRef wrapped ? wrapped.Get() : value;

    private static IReadOnlyList<ConfiguredAgent> ReadAgents(IList<object?> entries)
    {
        var agents = new List<ConfiguredAgent>(entries.Count);
        foreach (var entry in entries)
        {
            var fields = (IDictionary<string, object?>)entry!;
            agents.Add(new ConfiguredAgent
            {
                ConfigId = (string)fields["id"]!,
                SessionId = AsString(Get(fields, "sessionId")) is { } sessionId ? new SessionId(sessionId) : null,
                Cwd = AsString(Get(fields, "cwd")),
                // 空串 resume 也原样进结构体：准入规则用 IsEmpty 判"没写"，这里不替它改写。
                ResumeSessionId = AsString(Get(fields, "resumeSessionId")) is { } resume ? new SessionId(resume) : null,
                Options = new AgentOptions
                {
                    Provider = AsString(Get(fields, "provider")),
                    Model = AsString(Get(fields, "model")),
                    ReasoningEffort = AsString(Get(fields, "reasoningEffort")) is { } effort
                        ? new ReasoningEffortId(effort)
                        : null,
                    MaxTokens = Get(fields, "maxTokens") is null
                        ? null
                        : ReadInt(fields["maxTokens"], "maxTokens"),
                },
            });
        }

        return agents;
    }

    /// <summary>缺席的可选键不进结果字典（上游是 <c>undefined</c>，不是显式 null）。</summary>
    private static object? Get(IDictionary<string, object?> fields, string key) =>
        fields.TryGetValue(key, out var value) ? value : null;

    private static string? AsString(object? value) => value as string;

    /// <summary>把 schema 层认可的数收进 <see cref="int"/>（C265 的守卫点）。</summary>
    /// <remarks>
    /// ⚠️ §422 起由 <see cref="AgentLoopConfig.MaxParallelToolCalls"/> 的活 getter 复用：
    /// 热更新进来的新快照必须走<b>同一道</b> int32 守卫，否则 <c>3000000000</c>
    /// 会在读预算时静默溢出，而装载期那条守卫只管得住初始值。
    /// </remarks>
    internal static int ReadInt(object? value, string name)
    {
        var number = value switch
        {
            long exact => exact,
            int exact => exact,
            double real => real,
            _ => throw new InvalidOperationException($"invalid config: {name} must be a number"),
        };

        if (double.IsNaN(number) || double.IsInfinity(number) || number != Math.Floor(number))
        {
            throw new InvalidOperationException($"invalid config: {name} must be an integer");
        }

        if (number > int.MaxValue)
        {
            // 上游到 2^53-1 都接受；int 装不下 ⇒ 显式拒而不是静默截断。
            throw new InvalidOperationException(
                $"invalid config: {name} {number.ToString(CultureInfo.InvariantCulture)} exceeds int32 range");
        }

        return (int)number;
    }
}
