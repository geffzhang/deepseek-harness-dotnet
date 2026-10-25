namespace Dsh.Ai.Tests;

/// <summary>消息**不复制**调用方的内容列表——`C115` 另一半的现场证据。</summary>
/// <remarks>
/// <para>
/// 上游 `Session.append` 用 `snapshotJsonValue` 做一次无损 JSON 往返，顺带让进日志的值与调用方的
/// 可变对象脱钩。本仓的载荷是具名 record，**这层脱钩一直没有做**（`C115` 的"另一半"）。
/// </para>
/// <para>
/// <b>这条用例钉的是"现状"而不是"期望"</b>：它证明 `CreateUserMessage` 把同一个列表实例
/// 存了进去。留着它是为了让"值语义所以不用担心"这句话有对照物——<see cref="UserMessage.Content"/>
/// 的静态类型是 <c>IReadOnlyList</c>，但**运行时可能是调用方的 <c>List</c>**。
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

        // **现状**：消息跟着变了（共享引用）。若哪天做了脱钩，这条会红——那时把它改成断言 1。
        Assert.Equal(2, message.Content.Count);
        Assert.Same(blocks, message.Content);
    }
}
