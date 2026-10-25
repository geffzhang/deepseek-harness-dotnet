namespace Dsh.Session.Persistence.Tests;

using Dsh.Ai;
using Dsh.Session.Format;

/// <summary>夹具：本批用到的几种值（上游 <c>tests/contract.ts</c> 的 <c>meta</c> 那一小块）。</summary>
/// <remarks>
/// <b>只搬了 <c>meta</c>。</b> 上游 <c>contract.ts</c>（614 行）与
/// <c>live-write-contract.ts</c>（311 行）是**后端行为契约**：它们导出一个
/// <c>runPersistenceContract(factory)</c>，由每个后端在自己的 spec 里跑一遍
/// （create/open 语义、单写者所有权、惰性物化、新鲜度、撕裂尾巴修复）。
/// 那些用例需要真的后端实例，归 <c>B3.1h2</c>；这一层只测纯函数。
/// </remarks>
internal static class PersistenceFixture
{
    /// <summary>一个最小的活会话头（上游 <c>meta</c>）。</summary>
    /// <param name="id">会话 id。</param>
    /// <param name="cwd">工作目录。</param>
    /// <returns>头。</returns>
    internal static SessionHeader Meta(string id, string? cwd = null) => new()
    {
        Id = new SessionId(id),
        CreatedAt = 1000,
        IsSeeded = false,
        Cwd = cwd,
    };

    /// <summary>一个指定**格式版本**的物理头。</summary>
    /// <param name="id">会话 id。</param>
    /// <param name="version">格式版本。</param>
    /// <returns>格式层的头。</returns>
    /// <remarks>
    /// <b>为什么 <c>AssertVersion</c> 必须用这个而不是 <see cref="SessionHeader"/>。</b>
    /// 活会话头的 <c>Version</c> 是只读属性、恒等于当前版本——拿它做版本判断永远通过，
    /// 那样写出来的测试是假绿。
    /// </remarks>
    internal static SessionFormatHeader FormatMeta(string id, long version) => new(
    [
        new("type", "session"),
        new("version", version),
        new("id", id),
        new("createdAt", 1),
        new("isSeeded", false),
        new("delegationDepth", 0),
    ]);

    /// <summary>一条合法的 <c>user/message</c>（带身份的消息）。</summary>
    /// <param name="seq">序号。</param>
    /// <returns>事件。</returns>
    internal static UserMessageEvent UserMessage(long seq) => new(
        new UserMessage(
            new MessageId("stored-user"),
            [new TextBlock("hi")],
            new UserMessageSource()))
    {
        Seq = new SessionSeq(seq),
        Time = seq + 1,
        SurfaceOp = SurfaceOp.Append,
    };

    /// <summary>一条 <c>turn/start</c>。</summary>
    /// <param name="seq">序号。</param>
    /// <param name="turn">回合号。</param>
    /// <returns>事件。</returns>
    internal static TurnStartEvent TurnStart(long seq, long turn = 1) => new(turn)
    {
        Seq = new SessionSeq(seq),
        Time = seq + 1,
    };
}
