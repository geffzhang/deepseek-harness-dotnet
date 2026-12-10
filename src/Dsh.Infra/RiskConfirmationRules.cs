namespace Dsh.Infra;

/// <summary>取消与确认按钮各自的上游 variant。</summary>
public enum RiskConfirmationButtonVariant
{
    Outline,
    Primary,
}

/// <summary>RiskConfirmation 在给定 open/acknowledged/disabled 下的结构投影。</summary>
public sealed record RiskConfirmationView(
    bool ModalOpen,
    bool CheckboxChecked,
    bool CheckboxDisabled,
    bool ConfirmDisabled,
    RiskConfirmationButtonVariant CancelVariant,
    RiskConfirmationButtonVariant ConfirmVariant,
    bool CheckboxAutofocus);

/// <summary>
/// RiskConfirmation 的纯规则：确认门、checkbox 独立 disabled、受控 checked、
/// 变更透传、按钮 variant 与固定属性。不含 React、Modal 实现、DOM 事件与 CSS。
/// </summary>
public static class RiskConfirmationRules
{
    /// <summary>警告图标固定 18px。</summary>
    public const int WarningIconSize = 18;

    /// <summary>确认 checkbox 永远带 data-modal-autofocus。</summary>
    public const bool ModalAutofocus = true;

    /// <summary>确认按钮要求 caller 未禁用且用户已显式勾选。</summary>
    public static bool ConfirmDisabled(bool disabled, bool acknowledged) => disabled || !acknowledged;

    /// <summary>checkbox 的 disabled 只看 caller，未勾选本身不会锁住 checkbox。</summary>
    public static bool CheckboxDisabled(bool disabled) => disabled;

    /// <summary>checkbox 完全受控，checked 直接跟随 acknowledged。</summary>
    public static bool CheckboxChecked(bool acknowledged) => acknowledged;

    /// <summary>change 事件把 checkbox 的当前 checked 原样交回 caller，不取反。</summary>
    public static bool AcknowledgementChange(bool checkboxChecked) => checkboxChecked;

    /// <summary>把上游 props 投影成可判据的视图；disabled 默认 false。</summary>
    public static RiskConfirmationView Project(bool open, bool acknowledged, bool disabled = false) =>
        new RiskConfirmationView(
            open,
            CheckboxChecked(acknowledged),
            CheckboxDisabled(disabled),
            ConfirmDisabled(disabled, acknowledged),
            RiskConfirmationButtonVariant.Outline,
            RiskConfirmationButtonVariant.Primary,
            ModalAutofocus);
}
