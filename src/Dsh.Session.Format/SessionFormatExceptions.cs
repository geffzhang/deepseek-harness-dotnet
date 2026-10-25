namespace Dsh.Session.Format;

/// <summary>一份落盘会话产物无法无损地重建或迁移时抛出的错误（上游 <c>SessionFormatError</c>）。</summary>
/// <remarks>
/// 上游把它做成 <c>Error</c> 的子类（而不是自建基类），因为 JS 里抛出的东西可以不是
/// <c>Error</c>；本仓所有抛出点都要求"带消息的异常"，于是这条差别自动消失。
/// </remarks>
public class SessionFormatException : Exception
{
    /// <summary>用一条消息构造。</summary>
    /// <param name="message">消息。</param>
    public SessionFormatException(string message)
        : base(message)
    {
    }

    /// <summary>用一条消息与内层错误构造。</summary>
    /// <param name="message">消息。</param>
    /// <param name="innerException">内层错误（上游的 <c>cause</c>）。</param>
    public SessionFormatException(string message, Exception? innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>产物本身可读，但**这个构建**没有支持它的迁移路径。</summary>
/// <remarks>
/// <para>
/// 它与 <see cref="SessionFormatException"/> 的区别是**能不能靠近**：后者是"这份数据坏了"，
/// 前者是"这份数据没坏，但它是更旧的、我们不再带迁移的版本，或者它比我们新"。
/// 上层据此给出两种完全不同的动作——坏了让用户报 bug，不支持让用户升级。
/// </para>
/// <para>
/// <b>所有被迁移链吞掉的错误都提成这个类型。</b> 一条相邻边的 <c>createStage</c>、
/// <c>transformEvent</c>、<c>finish</c>、<c>migrateHeader</c>、<c>validateTargetHeader</c>
/// 里抛出的任何东西（哪怕它不是 <c>Error</c>），都意味着"这条边读不懂这份 vN 产物"，
/// 而不是"程序有 bug"。所以它们统一被包成 Unsupported，原始错误挂在
/// <see cref="Exception.InnerException"/> 上。
/// </para>
/// </remarks>
public sealed class SessionFormatUnsupportedMigrationException : SessionFormatException
{
    /// <summary>用一条消息构造。</summary>
    /// <param name="message">消息。</param>
    public SessionFormatUnsupportedMigrationException(string message)
        : base(message)
    {
    }

    /// <summary>用一条消息与内层错误构造。</summary>
    /// <param name="message">消息。</param>
    /// <param name="innerException">内层错误（上游的 <c>cause</c>）。</param>
    public SessionFormatUnsupportedMigrationException(string message, Exception? innerException)
        : base(message, innerException)
    {
    }
}
