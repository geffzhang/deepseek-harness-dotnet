namespace Dsh.TestSupport.Tests.Normalization;

using Dsh.TestSupport.Normalization;

/// <summary>
/// 关系保持的身份脱敏。
/// </summary>
/// <remarks>
/// 与 <see cref="SessionNormalizer"/> 的 legacy 模式对照着看：legacy 只保证"UUID 没了"，
/// 这里要保证"<c>{{session:1}}</c> 在主日志与子日志里指的是同一件事"。
/// 父会话引用子会话的链路能否断言，全看这一条。
/// </remarks>
public sealed class SessionIdentityRedactorTests
{
    private const string SessionA = "11111111-1111-4111-8111-111111111111";
    private const string SessionB = "22222222-2222-4222-8222-222222222222";

    [Fact]
    public void Redact_WhenParentAndChildShareSessionId_ShouldAssignTheSameToken()
    {
        var parent = Header(SessionA) + Record("turn/start", $$"""{"sessionId":"{{SessionA}}"}""");
        var child = Header(SessionB) + Record("turn/start", $$"""{"parentSessionId":"{{SessionA}}"}""");

        var redacted = SessionIdentityRedactor.RedactSessionSnapshotIds([parent, child]);

        Assert.Contains("\"id\":\"{{session:1}}\"", redacted[0], StringComparison.Ordinal);
        Assert.Contains("\"id\":\"{{session:2}}\"", redacted[1], StringComparison.Ordinal);
        // 关键断言：子日志里对父会话的引用拿到的是父会话那个 token。
        Assert.Contains("\"parentSessionId\":\"{{session:1}}\"", redacted[1], StringComparison.Ordinal);
    }

    [Fact]
    public void Redact_WhenIdentifierIsHumanReadable_ShouldLeaveItAlone()
    {
        // 把 name 也编上号，夹具就再也看不出那是哪个工具了——这是"收得太宽"的代价。
        var log = Header(SessionA) + Record("tool/registered", """{"name":"read_file","version":"3"}""");

        var redacted = SessionIdentityRedactor.RedactSessionSnapshotIds([log]);

        Assert.Contains("\"name\":\"read_file\"", redacted[0], StringComparison.Ordinal);
    }

    [Fact]
    public void Redact_WhenCommandIdIsOpaqueWithoutUuidShape_ShouldStillTokenizeIt()
    {
        // commandId / rpcId 是生成物而非人名，所以**无条件**收，哪怕不含 UUID。
        var log = Header(SessionA) + Record("command/started", """{"commandId":"cmd_7","rpcId":"rpc_7"}""");

        var redacted = SessionIdentityRedactor.RedactSessionSnapshotIds([log]);

        Assert.Contains("\"commandId\":\"{{command:1}}\"", redacted[0], StringComparison.Ordinal);
        Assert.Contains("\"rpcId\":\"{{rpc:1}}\"", redacted[0], StringComparison.Ordinal);
    }

    [Fact]
    public void Redact_WhenCanonicalTokenAlreadyPresent_ShouldNotRenumberAroundIt()
    {
        var log = Header(SessionA)
                  + Record("workflow/step", """{"runId":"{{workflow:5}}"}""")
                  + Record("workflow/step", $$"""{"runId":"{{SessionB}}"}""");

        var redacted = SessionIdentityRedactor.RedactSessionSnapshotIds([log]);

        Assert.Contains("\"runId\":\"{{workflow:5}}\"", redacted[0], StringComparison.Ordinal);
        // 已有编号 5 必须先占住，新 id 才不会拿到 5 撞号。
        Assert.Contains("\"runId\":\"{{workflow:6}}\"", redacted[0], StringComparison.Ordinal);
    }

    [Fact]
    public void Redact_WhenSessionIdSitsOutsideTheHeader_ShouldUseTheGenericIdKind()
    {
        // 上游只有**头部的 id** 算 session 类；正文里的 sessionId 走通用 id 类。
        // 看着反直觉，但它是可观察的：冲突时 token 类型不同，夹具读起来就不一样。
        var log = Header(SessionA) + Record("turn/start", $$"""{"sessionId":"{{SessionB}}"}""");

        var redacted = SessionIdentityRedactor.RedactSessionSnapshotIds([log]);

        Assert.Contains("\"id\":\"{{session:1}}\"", redacted[0], StringComparison.Ordinal);
        Assert.Contains("\"sessionId\":\"{{id:1}}\"", redacted[0], StringComparison.Ordinal);
    }

    [Fact]
    public void Redact_WhenMessageProseReferencesMessageId_ShouldTokenizeTheReference()
    {
        var log = Header(SessionA)
                  + Record("user/message", $$"""{"text":"replying as message {{SessionB}} now"}""");

        var redacted = SessionIdentityRedactor.RedactSessionSnapshotIds([log]);

        Assert.Contains("replying as message {{message:1}} now", redacted[0], StringComparison.Ordinal);
    }

    [Fact]
    public void Redact_WhenTrailingNewlineIsMissing_ShouldNotAddOne()
    {
        var log = (Header(SessionA) + Record("turn/start", """{"turn":1}""")).TrimEnd('\n');

        var redacted = SessionIdentityRedactor.RedactSessionSnapshotIds([log]);

        Assert.False(redacted[0].EndsWith('\n'));
    }

    private static string Header(string id) =>
        $$"""{"type":"session","version":4,"id":"{{id}}","createdAt":0}""" + "\n";

    private static string Record(string type, string dataJson) =>
        $$"""{"type":"{{type}}","data":{{dataJson}}}""" + "\n";
}
