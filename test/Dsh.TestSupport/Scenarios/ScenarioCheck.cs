namespace Dsh.TestSupport.Scenarios;

/// <summary>一条检查的结果。</summary>
/// <remarks>
/// 三态而不是两态：<c>skipped</c> 是必须存在的。把"没跑"折叠进"通过"是本仓反复要防的那类假绿——
/// 一个因为缺前置而没执行的检查，与一个真的通过的检查，在报告里必须一眼能分开。
/// </remarks>
public sealed record ScenarioCheck
{
    private ScenarioCheck(string name, ScenarioCheckStatus status)
    {
        Name = name;
        Status = status;
    }

    /// <summary>检查名（在同一份报告里应当唯一）。</summary>
    public string Name { get; }

    /// <summary>结果。</summary>
    public ScenarioCheckStatus Status { get; }

    /// <summary>偏离落点；通过时通常为空。</summary>
    public ScenarioLocation? Location { get; private init; }

    /// <summary>期望值（短文本；长文本请改为摘要）。</summary>
    public string? Expected { get; private init; }

    /// <summary>实际值（短文本；长文本请改为摘要）。</summary>
    public string? Actual { get; private init; }

    /// <summary>人话说明。</summary>
    public string? Message { get; private init; }

    /// <summary>一条通过的检查。</summary>
    /// <param name="name">检查名。</param>
    /// <returns>结果。</returns>
    public static ScenarioCheck Passed(string name) =>
        new(name, ScenarioCheckStatus.Passed);

    /// <summary>一条失败的检查。</summary>
    /// <param name="name">检查名。</param>
    /// <param name="location">偏离落点。</param>
    /// <param name="expected">期望值。</param>
    /// <param name="actual">实际值。</param>
    /// <param name="message">说明。</param>
    /// <returns>结果。</returns>
    public static ScenarioCheck Failed(
        string name,
        ScenarioLocation location,
        string? expected = null,
        string? actual = null,
        string? message = null) =>
        new(name, ScenarioCheckStatus.Failed)
        {
            Location = location,
            Expected = expected,
            Actual = actual,
            Message = message,
        };

    /// <summary>一条被跳过的检查。</summary>
    /// <param name="name">检查名。</param>
    /// <param name="reason">为什么跳过（必填：不写理由的跳过等于静默失效）。</param>
    /// <returns>结果。</returns>
    public static ScenarioCheck Skipped(string name, string reason) =>
        new(name, ScenarioCheckStatus.Skipped) { Message = reason };
}

/// <summary>检查结果的三态。</summary>
public enum ScenarioCheckStatus
{
    /// <summary>通过。</summary>
    Passed,

    /// <summary>失败。</summary>
    Failed,

    /// <summary>未执行（附理由）。</summary>
    Skipped,
}
