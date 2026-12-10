namespace Dsh.Infra;

/// <summary>文档顺序里的一个元素，只保留模态选择器关心的形状。</summary>
public sealed record ModalElement(string Id, string Role, bool AriaModal);

/// <summary>一个已注册的模态层；Close 在触发时读取当前回调。</summary>
public sealed class ModalRegistration(string elementId, Action close)
{
    public string ElementId { get; } = elementId;

    private Action _close = close;

    public int CloseCalls { get; private set; }

    /// <summary>调用方每轮渲染都可以换一个回调；拒绝关闭时层仍留在栈里。</summary>
    public void SetClose(Action close)
    {
        ArgumentNullException.ThrowIfNull(close);
        _close = close;
    }

    public void InvokeClose()
    {
        CloseCalls += 1;
        _close();
    }
}

/// <summary>模态层的前台所有权判定；DOM 事件与焦点由宿主负责。</summary>
public static class ModalLayerRules
{
    /// <summary>与上游 modalSelector 一致：aria-modal 的 dialog，或 menu。</summary>
    public static bool MatchesModalSelector(ModalElement element) =>
        element.Role == "menu" || (element.Role == "dialog" && element.AriaModal);

    /// <summary>文档顺序中最后一个匹配的元素才是前台模态。</summary>
    public static string? SelectForeground(IReadOnlyList<ModalElement> documentOrder)
    {
        for (var index = documentOrder.Count - 1; index >= 0; index -= 1)
        {
            if (MatchesModalSelector(documentOrder[index])) return documentOrder[index].Id;
        }
        return null;
    }

    /// <summary>只有栈顶层与文档前台一致时才请求它关闭。</summary>
    public static void CloseTopModal(IReadOnlyList<ModalRegistration> stack, string? foregroundElementId)
    {
        if (stack.Count == 0) return;
        var top = stack[^1];
        if (top.ElementId != foregroundElementId) return;
        top.InvokeClose();
    }

    /// <summary>锚点不在栈顶层之内时，输入要让位给前台模态。</summary>
    public static bool IsBehindModal(
        IReadOnlyList<ModalRegistration> stack,
        string? anchorElementId,
        IReadOnlyDictionary<string, IReadOnlySet<string>> membersByElement)
    {
        if (anchorElementId is null || stack.Count == 0) return false;
        var top = stack[^1].ElementId;
        return !(membersByElement.TryGetValue(top, out var members) && members.Contains(anchorElementId));
    }
}
