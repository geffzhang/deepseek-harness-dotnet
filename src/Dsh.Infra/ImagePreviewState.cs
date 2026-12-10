namespace Dsh.Infra;

/// <summary>被动图片预览的三个阶段。</summary>
public enum ImagePreviewPhase
{
    Loading,
    Ready,
    Failed,
}

/// <summary>
/// ImagePreview 的纯状态机：三态迁移、按源重置与渲染可见性。
/// 上游用 `key={src}` 让换源重挂载；这里用显式源比较复刻同一效果。
/// 不含 React、img/status 渲染、ResizeObserver 与 CSS。
/// </summary>
public sealed class ImagePreviewState
{
    private string? _source;
    private ImagePreviewPhase _phase = ImagePreviewPhase.Loading;

    /// <summary>当前阶段。</summary>
    public ImagePreviewPhase Phase => _phase;

    /// <summary>当前源；尚未 Observe 时为 null。</summary>
    public string? Source => _source;

    /// <summary>失败态不再渲染 img。</summary>
    public bool ShowImage => _phase != ImagePreviewPhase.Failed;

    /// <summary>只有 ready 态的 img 带 data-ready。</summary>
    public bool ImageReady => _phase == ImagePreviewPhase.Ready;

    /// <summary>loading 与 failed 都显示状态行。</summary>
    public bool ShowStatus => _phase != ImagePreviewPhase.Ready;

    /// <summary>只有 loading 态显示加载图标。</summary>
    public bool ShowSpinner => _phase == ImagePreviewPhase.Loading;

    /// <summary>观察当前源；换源重置为 loading 并返回 true，同源保持并返回 false。</summary>
    public bool Observe(string source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (string.Equals(_source, source, StringComparison.Ordinal)) return false;
        _source = source;
        _phase = ImagePreviewPhase.Loading;
        return true;
    }

    /// <summary>img 的 load 事件：失败后 img 已卸载，不能再变回 ready。</summary>
    public void MarkReady()
    {
        if (_phase != ImagePreviewPhase.Failed) _phase = ImagePreviewPhase.Ready;
    }

    /// <summary>img 的 error 事件：ready 后仍可进入 failed。</summary>
    public void MarkFailed()
    {
        if (_phase != ImagePreviewPhase.Failed) _phase = ImagePreviewPhase.Failed;
    }

    /// <summary>状态行文案：只有 loading/failed 有文案，ready 返回空串。</summary>
    public string StatusLabel(string loadingLabel, string failedLabel) =>
        _phase switch
        {
            ImagePreviewPhase.Loading => loadingLabel,
            ImagePreviewPhase.Failed => failedLabel,
            _ => string.Empty,
        };
}
