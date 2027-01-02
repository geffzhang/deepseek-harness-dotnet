namespace Dsh.Session.TurnOutline;

using System.Text.Json.Nodes;

using Dsh.Session;

/// <summary>
/// 折叠状态的 JSON 编解码（上游 <c>TurnOutlineState</c> 的「值形状」半边）。
/// </summary>
/// <remarks>
/// <b>键序＝声明序。</b> 检查点跨实现共享：<see cref="ToJson"/> 逐字照抄上游条目
/// <c>{turn, seq, prompt, response}</c> 与状态 <c>{turns, draft}</c> 的对象字面量顺序。
/// 每次都从 POCO 重建新树，天然不共享节点。
/// </remarks>
internal static class TurnOutlineStateCodec
{
    /// <summary>把折叠状态编码成检查点 JSON 树。</summary>
    /// <param name="state">折叠状态。</param>
    /// <returns>键恰好两个的 JSON 对象。</returns>
    public static JsonObject ToJson(TurnOutlineState state)
    {
        ArgumentNullException.ThrowIfNull(state);

        var turns = new JsonArray();
        foreach (var entry in state.Turns)
        {
            JsonNode entryNode = new JsonObject
            {
                ["turn"] = JsonValue.Create(entry.Turn),
                ["seq"] = JsonValue.Create(entry.Seq.Value),
                ["prompt"] = JsonValue.Create(entry.Prompt),
                ["response"] = JsonValue.Create(entry.Response),
            };
            turns.Add(entryNode);
        }

        return new JsonObject
        {
            ["turns"] = turns,
            ["draft"] = JsonValue.Create(state.Draft),
        };
    }

    /// <summary>把检查点 JSON 树解码成折叠状态；形状坏抛 <see cref="FormatException"/>。</summary>
    /// <param name="node">JSON 树。</param>
    /// <returns>折叠状态。</returns>
    /// <remarks>调用方必须先过 <see cref="TurnOutlineStateSchema"/>；这里只做「已验形状」的读取。</remarks>
    public static TurnOutlineState FromJson(JsonNode? node)
    {
        if (node is not JsonObject state)
        {
            throw new FormatException("turnOutline state must be a JSON object");
        }

        if (!state.TryGetPropertyValue("turns", out var turnsNode) || turnsNode is not JsonArray turnsArray)
        {
            throw new FormatException("turnOutline state turns must be an array");
        }

        var entries = new List<TurnOutlineEntry>(turnsArray.Count);
        foreach (var item in turnsArray)
        {
            if (item is not JsonObject entry)
            {
                throw new FormatException("turnOutline entry must be a JSON object");
            }

            if (!entry.TryGetPropertyValue("turn", out var turnNode)
                || !TurnOutlineJson.TryReadNonNegativeInteger(turnNode, out var turn))
            {
                throw new FormatException("turnOutline entry turn must be a non-negative integer");
            }

            if (!entry.TryGetPropertyValue("seq", out var seqNode)
                || !TurnOutlineJson.TryReadNonNegativeInteger(seqNode, out var seq))
            {
                throw new FormatException("turnOutline entry seq must be a non-negative integer");
            }

            if (!entry.TryGetPropertyValue("prompt", out var promptNode)
                || !TurnOutlineJson.TryReadString(promptNode, out var prompt))
            {
                throw new FormatException("turnOutline entry prompt must be a string");
            }

            if (!entry.TryGetPropertyValue("response", out var responseNode)
                || !TurnOutlineJson.TryReadString(responseNode, out var response))
            {
                throw new FormatException("turnOutline entry response must be a string");
            }

            entries.Add(new TurnOutlineEntry(turn, new SessionSeq(seq), prompt, response));
        }

        if (!state.TryGetPropertyValue("draft", out var draftNode)
            || !TurnOutlineJson.TryReadString(draftNode, out var draft))
        {
            throw new FormatException("turnOutline state draft must be a string");
        }

        return new TurnOutlineState(entries, draft);
    }
}

/// <summary>
/// 回合纲目的纯折叠（上游 <c>turnOutlineProjectionDefinition.apply</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>不关心的事件返回同一个状态引用</b>（<c>ReferenceEquals</c> 为真），活驱动的状态闸门
/// 因此零下游工作。**只改草稿的分支复用 <c>Turns</c> 列表引用**，视图的引用闸门因此安静
/// （每回合至多三次推送：边界、提示、结算后的回复）。
/// </para>
/// <para>
/// <b><c>turn/start</c> 锚定条目，不是 <c>user/message</c>。</b> 它的序号是跳转的载入目标；
/// 顺序守卫把不前进的回合号挡住（重试回合的预览仍落在已立条目上）。
/// </para>
/// </remarks>
internal static class TurnOutlineFold
{
    /// <summary>旧状态 ＋ 一条已提交事件 → 新状态。</summary>
    /// <param name="state">折叠状态。</param>
    /// <param name="sessionEvent">事件。</param>
    /// <returns>新状态；不关心时是 <paramref name="state"/> 本身。</returns>
    public static TurnOutlineState Apply(TurnOutlineState state, SessionEvent sessionEvent)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(sessionEvent);

        switch (sessionEvent)
        {
            case TurnStartEvent start:
            {
                var last = state.Turns.Count > 0 ? state.Turns[^1] : null;
                if (last is not null && start.Turn <= last.Turn)
                {
                    return state;
                }

                var turns = new List<TurnOutlineEntry>(state.Turns.Count + 1);
                turns.AddRange(state.Turns);
                turns.Add(new TurnOutlineEntry(start.Turn, start.Seq, string.Empty, string.Empty));
                return new TurnOutlineState(turns, string.Empty);
            }

            case UserMessageEvent user:
            {
                // 只有最新那个回合还能在等它的开场人类提示；同一回合里后来的
                // 人类消息（steering）保留首发预览。
                if (user.Message.Source.Kind != "user")
                {
                    return state;
                }

                if (state.Turns.Count == 0)
                {
                    return state;
                }

                var last = state.Turns[^1];
                if (last.Prompt.Length != 0)
                {
                    return state;
                }

                var prompt = TurnOutlinePreview.Preview(
                    user.Message.Content,
                    TurnOutlinePreview.PromptPreviewLimit);
                if (prompt.Length == 0)
                {
                    return state;
                }

                var turns = new List<TurnOutlineEntry>(state.Turns);
                turns[^1] = last with { Prompt = prompt };
                return new TurnOutlineState(turns, state.Draft);
            }

            case AssistantMessageEvent assistant:
            {
                // 最新一条带文本的助手消息胜出；缓冲到 turn/end 才提交。
                var draft = TurnOutlinePreview.Preview(
                    assistant.Message.Content,
                    TurnOutlinePreview.ResponsePreviewLimit);
                if (draft.Length == 0 || draft == state.Draft)
                {
                    return state;
                }

                return state with { Draft = draft };
            }

            case TurnEndEvent:
            {
                if (state.Draft.Length == 0)
                {
                    return state;
                }

                var last = state.Turns.Count > 0 ? state.Turns[^1] : null;
                if (last is null || last.Response == state.Draft)
                {
                    return state with { Draft = string.Empty };
                }

                var turns = new List<TurnOutlineEntry>(state.Turns);
                turns[^1] = last with { Response = state.Draft };
                return new TurnOutlineState(turns, string.Empty);
            }

            default:
                return state;
        }
    }
}
