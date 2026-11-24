namespace Dsh.Acp.Tests;

using Dsh.Acp;

/// <summary>
/// ACP 标准协议错误与失败分类的判据（§614）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 这组钉的是「谁的错」这条分界线，不是「多严重」。</b>
/// 上游 `AcpSession` 里那台 `inflight` 状态机（14 个字段、65 处引用）本仓还没有，
/// 所以 `cancel()` 与 `onAgentError()` 没有可操作的对象。**但它们吐出来的错误属于哪一类，
/// 是一个纯函数问题**——那正是本片落下的部分。
/// </para>
/// <para>
/// <b>这条分界线有实际后果</b>：ACP 客户端通常对 <c>invalidParams</c> **不重试**
/// （改输入才有意义），对 <c>internalError</c> 可能重试或提示用户。
/// **把它们合成一类会让这两种处置都变错。**
/// </para>
/// </remarks>
public sealed class AcpProtocolErrorTests
{
    [Fact]
    public void InvalidParamsCarriesTheJsonRpcCode()
    {
        var error = AcpProtocolError.InvalidParams("unknown session: abc");

        Assert.Equal(-32602, error.Code);
        Assert.Equal("unknown session: abc", error.Message);
    }

    [Fact]
    public void InternalCarriesTheJsonRpcCode()
    {
        var error = AcpProtocolError.Internal("the ACP bridge has been disposed");

        Assert.Equal(-32603, error.Code);
        Assert.Equal("the ACP bridge has been disposed", error.Message);
    }

    [Fact]
    public void TheTwoCodesAreDistinct()
    {
        // ⚠️ 这条不是装饰：两个常量写错成同一个会让**所有分类判据都变成平凡绿**。
        Assert.NotEqual(AcpProtocolError.InvalidParamsCode, AcpProtocolError.InternalErrorCode);
    }

    [Fact]
    public void IsInvalidParamsTellsTheCallerWhichKind()
    {
        // ⚠️ 调用点判"该不该提示用户改输入"时用它，而不是比较魔法数字。
        Assert.True(AcpProtocolError.InvalidParams("x").IsInvalidParams);
        Assert.False(AcpProtocolError.Internal("x").IsInvalidParams);
    }

    [Fact]
    public void AnMcpConfigFailureIsTheCallersFault()
    {
        // ⚠️ 上游 `if (error instanceof AcpMcpConfigError) throw invalidParams(error.message)`：
        //    MCP 配置是**客户端在请求里给的**，给错了再调一次也一样。
        var error = AcpProtocolError.FromFailure(new AcpMcpConfigException("unknown MCP server: x"));

        Assert.True(error.IsInvalidParams);
        // ⚠️ **必须同时钉码**：只验 `IsInvalidParams` 的话，把两个常量写成同一个
        //    也会绿——那时 `IsInvalidParams` 对两类错误都返回 true，判据失去分辨力。
        Assert.Equal(-32602, error.Code);
        Assert.Equal("unknown MCP server: x", error.Message);
    }

    [Fact]
    public void AnModelConfigFailureIsTheCallersFault()
    {
        // 同上：模型选择也是请求里给的。
        var error = AcpProtocolError.FromFailure(new AcpModelConfigException("model is not available"));

        Assert.True(error.IsInvalidParams);
        Assert.Equal(-32602, error.Code); // 同上：码与分类两者都要钉
    }

    [Fact]
    public void AnUnknownFailureIsTheHostsProblem()
    {
        // ⚠️ **未知异常一律算 `internalError`，不吞、不猜。**
        //    把它算成 `invalidParams` 会让客户端以为"改输入就能好"，
        //    而实际是宿主坏了——那会把一个需要人修的问题变成一次无意义的重试。
        var error = AcpProtocolError.FromFailure(new InvalidOperationException("something blew up"));

        Assert.False(error.IsInvalidParams);
        Assert.Equal(-32603, error.Code);
        Assert.Equal("something blew up", error.Message);
    }

    [Fact]
    public void AnAlreadyClassifiedErrorPassesThroughUnchanged()
    {
        // ⚠️ 幂等：一个已经是协议错误的异常不该被再包一层。
        //    再包会换掉码——一个 `invalidParams` 经过两级 catch 会变成 `internalError`，
        //    而那是"越靠近边界越不准"的典型后果。
        var original = AcpProtocolError.InvalidParams("cwd must be an absolute path: rel");

        var passed = AcpProtocolError.FromFailure(original);

        Assert.Same(original, passed);
    }

    [Fact]
    public void TheDetailIsCarriedVerbatim()
    {
        // ⚠️ 上游把 detail 原样塞进 message。这一层只做透传，
        //    **不加工**（不加前缀、不截断）——调用点负责让它协议安全。
        const string detail = "session cwd does not match: /a/b";
        var error = AcpProtocolError.InvalidParams(detail);

        Assert.Equal(detail, error.Message);
    }

    [Fact]
    public void NullArgumentsAreRejected()
    {
        Assert.Throws<ArgumentNullException>(() => AcpProtocolError.InvalidParams(null!));
        Assert.Throws<ArgumentNullException>(() => AcpProtocolError.Internal(null!));
        Assert.Throws<ArgumentNullException>(() => AcpProtocolError.FromFailure(null!));
    }
}
