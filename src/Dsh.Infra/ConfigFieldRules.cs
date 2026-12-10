namespace Dsh.Infra;

/// <summary>配置字段在给定 choices/secret 状态下使用的控件。</summary>
public enum ConfigControlKind
{
    Select,
    Password,
    Text,
}

/// <summary>下拉框选择一项后要执行的动作；空值代表回到继承状态。</summary>
public enum ConfigFieldChange
{
    Reset,
    Set,
}

/// <summary>
/// ConfigField 的纯规则：控件优先级、继承选项动作、textarea 行数与 reset 可见性。
/// 不含 React、useId、DOM 事件与 CSS。
/// </summary>
public static class ConfigFieldRules
{
    /// <summary>有限选项优先于 secret；两者都没有时用 textarea。</summary>
    public static ConfigControlKind ControlKind(IReadOnlyCollection<string> choices, bool secret)
    {
        ArgumentNullException.ThrowIfNull(choices);
        return choices.Count > 0
            ? ConfigControlKind.Select
            : secret
                ? ConfigControlKind.Password
                : ConfigControlKind.Text;
    }

    /// <summary>下拉框的空值选项走 onReset，其余值走 onChange。</summary>
    public static ConfigFieldChange SelectChange(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return string.IsNullOrEmpty(value)
            ? ConfigFieldChange.Reset
            : ConfigFieldChange.Set;
    }

    /// <summary>上游按换行符分段，行数钳到 1–8；尾部换行也算一段。</summary>
    public static int TextRows(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return Math.Clamp(value.Split('\n').Length, 1, 8);
    }

    /// <summary>只有 caller 标记了用户覆盖时才显示 reset 按钮。</summary>
    public static bool ResetVisible(bool overridden) => overridden;
}
