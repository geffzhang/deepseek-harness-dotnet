namespace Dsh.Infra;

/// <summary>StateDot 的五种语义状态。</summary>
public enum StateDotState
{
    Done,
    Warning,
    Ongoing,
    Error,
    Idle,
}

/// <summary>实心点或步骤式外观；ongoing 分支不受该选项影响。</summary>
public enum StateDotAppearance
{
    Dot,
    Step,
}

/// <summary>ongoing 渲染 spinner svg，其余状态渲染 span。</summary>
public enum StateDotElement
{
    Spinner,
    Span,
}

/// <summary>
/// StateDot 的纯规则：默认/显式直径、元素分支、data-state、step 外观与 check 图标。
/// 不含 React 渲染、SVG 实现、CSS 类与 Web Animations 同步。
/// </summary>
public static class StateDotRules
{
    /// <summary>两种元素分支都硬编码 aria-hidden=true。</summary>
    public const bool AriaHidden = true;

    /// <summary>spinner 的 viewBox 固定为 24×24 坐标系。</summary>
    public const string SpinnerViewBox = "0 0 24 24";

    /// <summary>ongoing 默认 14px，其余实心状态默认 10px。</summary>
    public static int DefaultEdge(StateDotState state) =>
        state == StateDotState.Ongoing ? 14 : 10;

    /// <summary>上游用 ?? 取 size，0 与负数都是显式值而不是走默认。</summary>
    public static int Edge(StateDotState state, int? size) => size ?? DefaultEdge(state);

    /// <summary>只有 ongoing 走 spinner svg，其余状态都是 span。</summary>
    public static StateDotElement Element(StateDotState state) =>
        state == StateDotState.Ongoing ? StateDotElement.Spinner : StateDotElement.Span;

    /// <summary>data-state 直接写上游的小写状态名。</summary>
    public static string DataState(StateDotState state) => state switch
    {
        StateDotState.Done => "done",
        StateDotState.Warning => "warning",
        StateDotState.Ongoing => "ongoing",
        StateDotState.Error => "error",
        StateDotState.Idle => "idle",
        _ => throw new ArgumentOutOfRangeException(nameof(state)),
    };

    /// <summary>step class 只用于非 ongoing 的 span 分支。</summary>
    public static bool UseStepClass(StateDotState state, StateDotAppearance appearance) =>
        state != StateDotState.Ongoing && appearance == StateDotAppearance.Step;

    /// <summary>只有 done + step 才在 span 里画勾。</summary>
    public static bool ShowCheckIcon(StateDotState state, StateDotAppearance appearance) =>
        state == StateDotState.Done && appearance == StateDotAppearance.Step;

    /// <summary>勾图标比外框小 2px。</summary>
    public static int CheckIconSize(int edge) => edge - 2;
}
