namespace Dsh.Session.Persistence.Jsonl.Tests;

using Dsh.Session.Format;
using Dsh.Session.Persistence.Jsonl;

/// <summary>退役政策字段的拒绝规则（上游 <c>assertNoRetiredHeaderFields</c>）。</summary>
public sealed class JsonlHeaderPolicyTests
{
    private const string Message = "session header uses retired policy baseline fields";

    /// <summary>一个常规的当前格式头（无退役字段）。</summary>
    private static SessionJsonObject Header(params (string Key, SessionJsonValue Value)[] extra) =>
        new(
        [
            new KeyValuePair<string, SessionJsonValue>("type", new SessionJsonString("session")),
            new KeyValuePair<string, SessionJsonValue>("version", SessionJsonNumber.Of(4)),
            new KeyValuePair<string, SessionJsonValue>("id", new SessionJsonString("s")),
            new KeyValuePair<string, SessionJsonValue>("createdAt", SessionJsonNumber.Of(1)),
            new KeyValuePair<string, SessionJsonValue>("isSeeded", SessionJsonBoolean.False),
            new KeyValuePair<string, SessionJsonValue>("delegationDepth", SessionJsonNumber.Of(0)),
            .. extra.Select(entry => new KeyValuePair<string, SessionJsonValue>(entry.Key, entry.Value)),
        ]);

    /// <summary>干净的头放行。</summary>
    [Fact]
    public void AdmitsACleanHeader() => JsonlHeaderPolicy.AssertNoRetiredHeaderFields(Header());

    /// <summary>两个退役字段各自单独出现都要拒。</summary>
    /// <param name="field">字段名。</param>
    [Theory]
    [InlineData("sandboxMode")]
    [InlineData("approvalPolicy")]
    public void RefusesEachRetiredPolicyField(string field)
    {
        var error = Assert.Throws<SessionFormatException>(
            () => JsonlHeaderPolicy.AssertNoRetiredHeaderFields(
                Header((field, new SessionJsonString("whatever")))));

        Assert.Equal(Message, error.Message);
    }

    /// <summary>
    /// 值是什么都不影响结论：判据是"键在不在"，不是"值像不像"。
    /// </summary>
    /// <remarks>
    /// 上游写的是 <c>Object.hasOwn</c>——**自有**属性。一个继承来的同名键不算，
    /// 一个值为 <c>undefined</c> 的自有键**算**。本仓的值模型没有"自有/继承"之分
    /// （也不可能有 <c>undefined</c>），所以这条只钉前半：值是 <c>null</c> 也照样拒。
    /// 少了这条，实现很容易写成"值非空才拒"。
    /// </remarks>
    [Fact]
    public void RefusesOnPresenceNotOnValue()
    {
        Assert.Throws<SessionFormatException>(
            () => JsonlHeaderPolicy.AssertNoRetiredHeaderFields(
                Header(("sandboxMode", SessionJsonNull.Instance))));
    }

    /// <summary>不是对象就放行——"不是对象"由后面那道结构校验报，两条消息不同。</summary>
    [Fact]
    public void PassesNonObjectsThrough()
    {
        JsonlHeaderPolicy.AssertNoRetiredHeaderFields(null);
        JsonlHeaderPolicy.AssertNoRetiredHeaderFields(SessionJsonNull.Instance);
        JsonlHeaderPolicy.AssertNoRetiredHeaderFields(SessionJsonNumber.Of(4));
        JsonlHeaderPolicy.AssertNoRetiredHeaderFields(new SessionJsonString("session"));
        JsonlHeaderPolicy.AssertNoRetiredHeaderFields(new SessionJsonArray([SessionJsonNumber.Of(1)]));
    }
}
