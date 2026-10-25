namespace Dsh.TestSupport.Llm;

/// <summary>回放里"录到的那次调用抛了"的复现。</summary>
/// <remarks>
/// 与 <see cref="Dsh.TestSupport.Normalization.SessionLogFixtureException"/> 分开，是因为两者性质不同：
/// 前者是"夹具坏了"，后者是"运行时按剧本失败"——是**被测代码应该看到的东西**。
/// 混成一个类型，被测代码的 catch 逻辑就没法区分"我的重试该触发"与"测试数据写错了"。
/// </remarks>
public sealed class DshReplayFailureException : Exception
{
    /// <summary>创建异常。</summary>
    /// <param name="message">错误消息（录到的原文）。</param>
    /// <param name="code">错误码（录到的原文）。</param>
    /// <param name="accepted">失败是否算作"已接受"。</param>
    public DshReplayFailureException(string message, string code, bool accepted)
        : base(message)
    {
        Code = code;
        Accepted = accepted;
    }

    /// <summary>错误码。</summary>
    public string Code { get; }

    /// <summary>失败是否算作"已接受"——决定重试计数怎么走，是行为字段而不是诊断字段。</summary>
    public bool Accepted { get; }
}
