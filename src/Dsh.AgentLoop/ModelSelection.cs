namespace Dsh.AgentLoop;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.SystemPrompt;

/// <summary>为一个活着的代理选定的完整路由：provider、模型，以及可选的推理强度（上游 <c>ModelSelection</c>）。</summary>
/// <remarks>
/// <b>三件事绑在一起，因为它们必须一起换。</b> 只换 provider 不换 model，就是拿 A 家的模型名去 B 家要；
/// 只换 model 不换 effort，就是把为旧模型挑的推理强度压给新模型。上游注释里"先快照再委派"
/// 那一段讲的正是这件事：装配那一刻读到的三条必须来自同一个时刻。
/// </remarks>
public sealed record ModelSelection
{
    /// <summary>已注册的 provider 路由。</summary>
    public required string Provider { get; init; }

    /// <summary>provider 拥有的模型 id。</summary>
    public required string Model { get; init; }

    /// <summary>适配器拥有的推理强度；缺席时就是所选 provider/模型的默认行为。</summary>
    public ReasoningEffortId? ReasoningEffort { get; init; }
}

/// <summary>可变的选择，加上"当前这一步进装配时"那一份快照（上游 <c>ModelSelectionRef</c>）。</summary>
/// <remarks>
/// <para>
/// <b>两个字段不是"新旧"关系，是"下一步"与"这一步"。</b> <see cref="Current"/> 是下一次进装配要用的；
/// <see cref="Assembled"/> 是当前这一步进装配时拍下来的。请求要用后者：一次并发的切换
/// 应该在下**一**步生效，而不是把同一个步骤的提示词与请求配置劈成两半。
/// </para>
/// <para>
/// <b>为什么是可变的两个字段而不是不可变记录。</b> 上游的选择由调用方（入口点）持有，
/// 它自己决定什么时候改；这个对象只是把"它改了，装配那边跟得上"这条耦合装起来。
/// 换成不可变值就得在每次改动时重建监听器，而重建期间的那一次装配会读到两份不同的东西。
/// </para>
/// </remarks>
public sealed class ModelSelectionRef
{
    /// <summary>下一步进提示词装配时要用的选择。</summary>
    public ModelSelection? Current { get; set; }

    /// <summary>当前这一步进装配时拍下来的选择。</summary>
    public ModelSelection? Assembled { get; set; }
}

/// <summary>把一个可变的选择接到代理级装配与请求路由上（上游 <c>installModelSelection</c>）。</summary>
/// <remarks>
/// <para>
/// <b>三个监听器，两条通路。</b> 装配那一条把 provider/model 写进提示词变量并**先拍快照再委派**；
/// 请求那一条用拍下来的快照整份改写调用配置；前步那一条在 provider 或模型真的变了时
/// 往这一步的消息里追加一句耐久通知。
/// </para>
/// <para>
/// <b>为什么"没变"要判得这么细。</b> 通知会进日志、会被模型读到，所以它必须只在
/// **路由真的变了**时出现：只改推理强度不出通知（模型没换，只是强度换了，那句话会是假话）；
/// 首次装配不出通知（没有"上面那些回合"可言）；被否决或已被取消的一步不出通知
/// （那些消息不会进模型，写了也只是垃圾）。而"入参为空、但这一步本来就要进"的那一支
/// ——比如一次工具续跑——**要**出通知：它确实会让模型在换了模型之后接着读上面的回合。
/// </para>
/// <para>
/// <b>失败的请求会让通知重复一次，这是刻意的。</b> 通知的比较对象是日志里最后一个请求头；
/// 如果上次请求在写头之前就失败了，那么下一步看到的"上一个"仍然是更早那个，
/// 于是同一句通知会再写一次。反过来"已经写过一次就不再写"需要另一份状态，而那份状态
/// 在进程重启后不存在——幂等性交给日志本身比交给内存可靠。
/// </para>
/// </remarks>
public static class ModelSelectionInstaller
{
    /// <summary>把一份可变的选择接到一个代理级上下文上。</summary>
    /// <param name="agentCtx">所选代理的作用域上下文。</param>
    /// <param name="selection">调用方拥有的可变选择。</param>
    /// <returns>三个监听器的释放句柄；重复释放是空操作。</returns>
    /// <exception cref="ArgumentNullException">任一参数为 <see langword="null"/>。</exception>
    public static IDisposable Install(Context agentCtx, ModelSelectionRef selection)
    {
        ArgumentNullException.ThrowIfNull(agentCtx);
        ArgumentNullException.ThrowIfNull(selection);

        var assemble = agentCtx.On(SystemPrompt.AssembleEvent, args => Snapshot(args, selection));
        var request = agentCtx.On(AgentEventNames.Request, args => OverrideRequest(args, selection));
        // 前步那一条必须是 prepend：它要在其余监听器**改写之后**读到最终的那批消息。
        var notice = agentCtx.On(AgentEventNames.PreStep, args => Announce(args, selection), prepend: true);

        return new Listeners([assemble, request, notice]);
    }

    /// <summary>装配：先拍快照，再委派，最后把 provider/model 写进变量。</summary>
    /// <param name="args">分发参数：载荷、<c>next</c>。</param>
    /// <param name="selection">可变选择。</param>
    /// <returns>本次装配的结果。</returns>
    /// <remarks>
    /// <b>⚠️ 读 <see cref="ModelSelectionRef.Current"/> 的那一行必须在 <c>next()</c> 之前。</b>
    /// 写成"先委派再读"时，一次在瀑布内部发生的切换会把这一步的变量换成**下**一步的选择，
    /// 而请求那边的快照仍然是旧的那一份——两半就劈开了，而且不报错。
    /// 这不是理论风险：本仓有一条判据专门在瀑布里改选择来钉住这个顺序。
    /// </remarks>
    private static object? Snapshot(object?[] args, ModelSelectionRef selection)
    {
        var assembly = (PromptAssembly)args[0]!;
        var next = (Func<object?>)args[^1]!;

        var selected = selection.Current;
        var assembled = (PromptAssembly)next()!;
        selection.Assembled = selected;

        if (selected is null)
        {
            return assembled;
        }

        var variables = new OrderedDictionary<string, string?>(StringComparer.Ordinal);
        foreach (var pair in assembled.Variables)
        {
            variables[pair.Key] = pair.Value;
        }

        variables["provider"] = selected.Provider;
        variables["model"] = selected.Model;

        return new PromptAssembly
        {
            Sections = assembled.Sections,
            Contexts = assembled.Contexts,
            Tools = assembled.Tools,
            Variables = variables,
        };
    }

    /// <summary>请求：用当前这一步拍下来的选择整份改写调用配置。</summary>
    /// <param name="args">分发参数：载荷、<c>next</c>。</param>
    /// <param name="selection">可变选择。</param>
    /// <returns>这一次请求的配置。</returns>
    /// <remarks>
    /// <b>"改整份"而不是"打补丁"：</b> 所选选择没有推理强度时，把继承来的那个**清掉**，
    /// 好让新模型回到它自己的默认行为。上游用"解构掉 <c>reasoningEffort</c> 再按需加回"
    /// 表达这件事；本仓那一位本来就是可空的，赋 <see langword="null"/> 就是同一个动作。
    /// 少这一句的症状是：从高强度模型切到普通模型之后，请求继续带着高强度——
    /// 不报错，只是贵。
    /// </remarks>
    private static object? OverrideRequest(object?[] args, ModelSelectionRef selection)
    {
        var next = (Func<object?>)args[^1]!;
        return RewriteAsync(next(), selection);
    }

    private static async Task<object?> RewriteAsync(object? pending, ModelSelectionRef selection)
    {
        var resolved = await AgentEvents.SettleAsync<LlmCallConfig>(pending).ConfigureAwait(false);
        var selected = selection.Assembled;
        if (selected is null)
        {
            return resolved;
        }

        return resolved with
        {
            Provider = selected.Provider,
            Model = selected.Model,
            ReasoningEffort = selected.ReasoningEffort,
        };
    }

    /// <summary>前步：路由真的变了就往这一步的消息里补一句通知。</summary>
    /// <param name="args">分发参数：载荷、<c>next</c>。</param>
    /// <param name="selection">可变选择。</param>
    /// <returns>这一步的决定。</returns>
    private static object? Announce(object?[] args, ModelSelectionRef selection)
    {
        var payload = (AgentPreStepPayload)args[0]!;
        var next = (Func<object?>)args[^1]!;
        return AnnounceAsync(next(), payload, selection);
    }

    private static async Task<PreStepDecision> AnnounceAsync(
        object? pending,
        AgentPreStepPayload payload,
        ModelSelectionRef selection)
    {
        var decision = await AgentEvents.SettleAsync<PreStepDecision>(pending).ConfigureAwait(false);

        // 被否决的一步不会把消息送进模型；已经取消的一步也不会。
        if (decision is not EnterPreStep enter || payload.Signal.IsCancellationRequested)
        {
            return decision;
        }

        // 循环会跳过一个空的第一步，也会跳过被掏空的续跑；那两种空批次既不进模型，
        // 也就不该被"上面那些回合"这句话指到。
        if (enter.Messages.Count == 0 && (payload.Step == 1 || payload.Messages.Count > 0))
        {
            return decision;
        }

        var selected = selection.Assembled;
        var previous = payload.Agent.Session.RequestHeader()?.Config;
        if (selected is null || previous is null || SameRoute(selected, previous))
        {
            return decision;
        }

        return enter with { Messages = [.. enter.Messages, ModelSwitchNotice(previous, selected)] };
    }

    /// <summary>两条选择是不是同一条路由（推理强度不算）。</summary>
    private static bool SameRoute(ModelSelection left, LlmCallConfig right) =>
        string.Equals(left.Provider, right.Provider, StringComparison.Ordinal)
        && string.Equals(left.Model, right.Model, StringComparison.Ordinal);

    /// <summary>在一句通知里怎么称呼一条路由。</summary>
    /// <param name="provider">要称呼的那条路由的 provider。</param>
    /// <param name="model">它的模型 id。</param>
    /// <param name="otherProvider">与之对照的那条路由的 provider。</param>
    /// <returns>同 provider 时只给模型名，否则给 <c>provider/model</c>。</returns>
    /// <remarks>
    /// <b>同一个 provider 内部换模型时不写 provider 名。</b> 那句话是给模型读的，
    /// "a0 → a1" 比 "alpha/a0 → alpha/a1" 更短，而读者依然分得清。
    /// <b>两头的对照对象各自不同</b>（<c>from</c> 拿新路由比、<c>to</c> 拿旧路由比），
    /// 所以这个函数收的是三个字段而不是两个对象——收两个对象时"谁跟谁比"就写不清了。
    /// </remarks>
    private static string RouteLabel(string provider, string model, string otherProvider) =>
        string.Equals(provider, otherProvider, StringComparison.Ordinal)
            ? model
            : $"{provider}/{model}";

    /// <summary>造那句耐久通知。</summary>
    /// <param name="previous">上一个请求头里的路由。</param>
    /// <param name="selected">这一步拍下来的路由。</param>
    /// <returns>一条用户角色的通知消息。</returns>
    private static UserMessage ModelSwitchNotice(LlmCallConfig previous, ModelSelection selected)
    {
        var from = RouteLabel(previous.Provider, previous.Model, selected.Provider);
        var to = RouteLabel(selected.Provider, selected.Model, previous.Provider);

        return Messages.CreateUserMessage(
            [
                new TextBlock(
                    $"[model changed: assistant turns above this point were generated by {from}; "
                    + $"the session continues with {to}]"),
            ],
            new ModelSelectionMessageSource
            {
                Form = new NoticeMessageSourceForm(ContextSummaries.Bound($"{from} → {to}")),
            });
    }

    /// <summary>一组监听器的释放句柄。</summary>
    private sealed class Listeners(IEffectHandle[] handles) : IDisposable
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
        }
    }
}
