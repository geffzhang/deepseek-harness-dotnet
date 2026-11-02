namespace Dsh.Tools;

using Dsh.Ai;

/// <summary>
/// 一次 <c>run_code</c> 的程序**自己**失败了：抛错、预算到期、被取消，或执行底座死掉
/// （上游 <c>CodeRunFailedError</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>它是一条普通异常，靠 <see cref="HarnessError.Code"/> 被认出来。</b> 上游注释只说
/// "extends <c>HarnessError</c> (<c>code: 'CODE_RUN_FAILED'</c>)"，而注册表的执行管线会把这个异常
/// 转成结构化的 <c>isError</c> 结论、把**失败分类加捕获输出**写进文本，好让模型自己改。
/// 换句话说：它不是一条要一路抛到宿主那里的错误，而是"这次程序没跑成"的载体。
/// </para>
/// <para>
/// <b>为什么不直接在桥里返回一个失败结论。</b> 上游把它做成异常，是因为失败可能在
/// <c>runtime.run()</c> 的**两层**发生：一层是解析出来的结果上的 <c>error</c> 字段（正常业务），
/// 另一层是桥自己的 <c>try/finally</c> 里还要跑 <c>drainDispatches</c> ——用异常能让"先把
/// 在飞的子派发收干净、再把失败交出去"这件事只写一遍。本仓照抄这个形状。
/// </para>
/// <para>
/// <b>名字与 <see cref="ToolNotFoundError"/> 同族，但那一支在 <c>ToolRegistry.cs</c>。</b>
/// 那个错误的读者是"名字解析"，这个错误的读者是"程序跑坏了"——两件事不该共用一个文件。
/// </para>
/// </remarks>
public sealed class CodeRunFailedError : HarnessError
{
    /// <summary>稳定的机器可路由码。</summary>
    public const string ErrorCode = "CODE_RUN_FAILED";

    /// <summary>造一条"程序失败"。</summary>
    /// <param name="message">带失败分类、程序消息与捕获输出的整句。</param>
    public CodeRunFailedError(string message)
        : base(message, ErrorCode)
    {
    }
}
