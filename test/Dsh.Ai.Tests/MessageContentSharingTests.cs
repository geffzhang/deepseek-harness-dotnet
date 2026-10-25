namespace Dsh.Ai.Tests;

/// <summary>消息**不复制**调用方的内容列表——构造期共享，脱钩发生在进日志之前。</summary>
/// <remarks>
/// <para>
/// 上游 `Session.append` 用 `snapshotJsonValue` 做一次无损 JSON 往返，顺带让进日志的值与调用方的
/// 可变对象脱钩；<c>createUserMessage</c> 本身**也**不复制列表。本仓照抄了这个分工：
/// 构造期共享（这条用例），脱钩在 <c>Session.Append</c> / <c>Session.Create(seed)</c> 里
/// （<c>SessionEventSnapshot</c>，判据在 <c>Dsh.Session.Tests/SessionEventSnapshotTests.cs</c>）。
/// </para>
/// <para>
/// <b>这条用例钉的是"构造期"而不是"全程"</b>：它证明 <see cref="Messages.CreateUserMessage"/>
/// 把同一个列表实例存了进去。留着它是为了让"值语义所以不用担心"这句话有对照物——
/// <see cref="UserMessage.Content"/> 的静态类型是 <c>IReadOnlyList</c>，
/// 但**运行时可能是调用方的 <c>List</c>**。所以任何把它带进日志的路径都必须自己脱钩，
/// 不能假设"消息是不可变的"。
/// </para>
/// </remarks>
public sealed class MessageContentSharingTests
{
    [Fact]
    public void CreateUserMessageKeepsTheCallersListByReference()
    {
        var blocks = new List<ContentBlock> { new TextBlock("a") };
        var message = Messages.CreateUserMessage(blocks);

        // 调用方事后改自己的列表。
        blocks.Add(new TextBlock("b"));

        // **构造期现状**：消息跟着变了（共享引用）。这不是待修的缺陷——上游同样如此，
        // 而它的保证在"进日志之前"。要验证那条保证，看 SessionEventSnapshotTests。
        Assert.Equal(2, message.Content.Count);
        Assert.Same(blocks, message.Content);
    }
}
