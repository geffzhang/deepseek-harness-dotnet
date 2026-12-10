namespace Dsh.Infra;

/// <summary>按上游 InlineEditor 的键事件裁决得到的动作。</summary>
public enum InlineEditorAction
{
    /// <summary>不处理该键事件。</summary>
    None,

    /// <summary>提交当前草稿。</summary>
    Save,

    /// <summary>放弃当前草稿。</summary>
    Cancel,
}

/// <summary>
/// 内联草稿编辑器的纯规则：键事件裁决与 textarea 高度回填。
/// </summary>
public static class InlineEditorRules
{
    /// <summary>
    /// Escape 先于一切守卫取消；普通 Enter 保存，Shift+Enter 与输入法合成期间的 Enter 不处理。
    /// keyCode 229 是与 <see cref="isComposing"/> 并列的旧式输入法信号。
    /// </summary>
    public static InlineEditorAction DecideKey(
        string key,
        bool shift = false,
        bool isComposing = false,
        int keyCode = 0)
    {
        ArgumentNullException.ThrowIfNull(key);

        if (key == "Escape") return InlineEditorAction.Cancel;
        if (key != "Enter" || shift || isComposing || keyCode == 229) return InlineEditorAction.None;
        return InlineEditorAction.Save;
    }

    /// <summary>
    /// 上游把 scrollHeight 写回 border-box 高度时，要补回 clientHeight 没算的边框。
    /// </summary>
    public static double FitHeight(double scrollHeight, double offsetHeight, double clientHeight) =>
        scrollHeight + offsetHeight - clientHeight;

    /// <summary>按上游样式值的写法输出像素高度。</summary>
    public static string FitHeightText(double scrollHeight, double offsetHeight, double clientHeight) =>
        FormattableString.Invariant($"{FitHeight(scrollHeight, offsetHeight, clientHeight)}px");
}
