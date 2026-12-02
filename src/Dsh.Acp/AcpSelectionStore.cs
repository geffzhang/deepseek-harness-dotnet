namespace Dsh.Acp;

using System.Collections.Concurrent;
using Dsh.AgentLoop;

/// <summary>按会话保存最后一次已提交的模型选择，供 resume 恢复。</summary>
public sealed class AcpSelectionStore
{
    private readonly ConcurrentDictionary<string, ModelSelection> _selections =
        new(StringComparer.Ordinal);

    /// <summary>记录一份选择副本；没有路由时不覆盖既有记录。</summary>
    public void Save(string sessionId, ModelSelection? selection)
    {
        ArgumentNullException.ThrowIfNull(sessionId);
        if (selection is not null) _selections[sessionId] = selection with { };
    }

    /// <summary>读取选择副本；没有记录时返回 null。</summary>
    public ModelSelection? Get(string sessionId) =>
        _selections.TryGetValue(sessionId, out var selection) ? selection with { } : null;
}
