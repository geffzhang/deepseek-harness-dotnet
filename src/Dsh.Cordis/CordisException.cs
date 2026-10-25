namespace Dsh.Cordis;

/// <summary>框架错误的稳定机器码。</summary>
/// <remarks>
/// 上游把错误码当成<b>契约</b>而不是消息文本：调用方靠 <c>code</c> 分支，靠消息只做展示。
/// 这里照抄这个分工——<see cref="CordisException.Code"/> 可判，消息可改。
/// </remarks>
public enum CordisErrorCode
{
    /// <summary>在已失效（或正在卸载）的上下文上注册 effect。</summary>
    InactiveEffect,
}

/// <summary>带稳定错误码的框架异常。</summary>
public sealed class CordisException : Exception
{
    /// <summary>创建异常。</summary>
    /// <param name="code">错误码。</param>
    /// <param name="message">消息；为空时用与上游一致的默认文案。</param>
    public CordisException(CordisErrorCode code, string? message = null)
        : base(message ?? DefaultMessage(code)) => Code = code;

    /// <summary>错误码。</summary>
    public CordisErrorCode Code { get; }

    /// <summary>错误码对应的默认文案（与上游 <c>CordisError.Code</c> 逐字一致）。</summary>
    /// <param name="code">错误码。</param>
    /// <returns>默认文案。</returns>
    public static string DefaultMessage(CordisErrorCode code) => code switch
    {
        CordisErrorCode.InactiveEffect => "cannot create effect on inactive context",
        _ => code.ToString(),
    };
}
