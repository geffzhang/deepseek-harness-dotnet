namespace Dsh.Infra;

/// <summary>自动进入/恢复焦点时的无轮廓标记生命周期；DOM 监听由宿主安装。</summary>
public sealed class AutomaticFocusRules
{
    private static readonly HashSet<string> NavigationKeys = new(StringComparer.Ordinal)
    {
        "Tab", "ArrowUp", "ArrowDown", "ArrowLeft", "ArrowRight", "Home", "End",
    };

    private readonly Dictionary<string, bool> _marked = new(StringComparer.Ordinal);

    /// <summary>上游认作键盘导航的按键集合。</summary>
    public IReadOnlySet<string> Navigation => NavigationKeys;

    /// <summary>元素当前是否还带着无轮廓标记。</summary>
    public bool IsMarked(string element) => _marked.TryGetValue(element, out var marked) && marked;

    /// <summary>安装标记；同一元素此前未释放的标记先释放。聚焦失败则立即回收。</summary>
    public void Focus(string element, bool focusSucceeds = true)
    {
        ArgumentNullException.ThrowIfNull(element);
        Release(element);
        _marked[element] = true;
        if (!focusSucceeds) Release(element);
    }

    /// <summary>失焦释放标记与监听。</summary>
    public void Blur(string element) => Release(element);

    /// <summary>无修饰、非合成的导航键释放标记；其余按键保留。</summary>
    public void KeyDown(
        string element,
        string key,
        bool isComposing = false,
        bool ctrl = false,
        bool alt = false,
        bool meta = false)
    {
        if (isComposing || ctrl || alt || meta) return;
        if (!NavigationKeys.Contains(key)) return;
        Release(element);
    }

    private void Release(string element) => _marked[element] = false;
}
