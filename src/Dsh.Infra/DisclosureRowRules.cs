namespace Dsh.Infra;

/// <summary>行首区域是独立按钮还是随整行激活的静态元素。</summary>
public enum DisclosureLeadingControl
{
    Button,
    Static,
}

/// <summary>行首展示的图形：展开上箭头、折叠预览箭头或原图标。</summary>
public enum DisclosureLeadingGlyph
{
    UpChevron,
    PreviewChevron,
    PlainIcon,
}

/// <summary>
/// DisclosureRow 的纯规则：整行激活门、键位、行首控件/字形与内容可见性。
/// 不含 React、TextShimmer、CSS 类与 DOM 事件绑定。
/// </summary>
public static class DisclosureRowRules
{
    /// <summary>上游 `previewChevron = expandable` 的默认值。</summary>
    public static bool DefaultPreviewChevron(bool expandable) => expandable;

    /// <summary>整行成为按钮需要 expandable 与 expandOnRowClick 同时成立。</summary>
    public static bool RowExpands(bool expandable, bool expandOnRowClick) =>
        expandable && expandOnRowClick;

    /// <summary>只有整行按钮态才把 Enter/空格当作切换。</summary>
    public static bool AcceptsRowKey(bool rowExpands, string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return rowExpands && (key == "Enter" || key == " ");
    }

    /// <summary>可展开但不按整行展开时，行首保留独立的切换按钮。</summary>
    public static DisclosureLeadingControl LeadingControl(bool expandable, bool rowExpands) =>
        expandable && !rowExpands
            ? DisclosureLeadingControl.Button
            : DisclosureLeadingControl.Static;

    /// <summary>独立行首按钮要先吃掉点击，避免整行再次收到同一次激活。</summary>
    public static bool LeadingClickStopsPropagation(bool expandable, bool rowExpands) =>
        LeadingControl(expandable, rowExpands) == DisclosureLeadingControl.Button;

    /// <summary>展开态一律上箭头；折叠态才按 previewChevron 选预览箭头或原图标。</summary>
    public static DisclosureLeadingGlyph LeadingGlyph(bool open, bool previewChevron) =>
        open
            ? DisclosureLeadingGlyph.UpChevron
            : previewChevron
                ? DisclosureLeadingGlyph.PreviewChevron
                : DisclosureLeadingGlyph.PlainIcon;

    /// <summary>折叠内容在折叠时显示；展开时只有 keepContentWhenOpen 才留下。</summary>
    public static bool ShowCollapsedContent(bool open, bool keepContentWhenOpen) =>
        !open || keepContentWhenOpen;

    /// <summary>真正的展开内容只在展开态显示。</summary>
    public static bool ShowExpandedContent(bool open) => open;
}
