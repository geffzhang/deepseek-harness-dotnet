namespace Dsh.Ptc.Runtime.Tests;

using Dsh.Sandbox;
using Dsh.Session;

/// <summary>
/// PtcRunRequest 的策略字段是强契约，不是 object 口袋（C313 前置）。
/// </summary>
public sealed class PtcRunRequestContractTests
{
    [Fact]
    public void T2554ThePolicyFieldHasTheExecutionPolicyType()
    {
        var property = typeof(PtcRunRequest).GetProperty(nameof(PtcRunRequest.SandboxPolicy));

        Assert.NotNull(property);
        Assert.Equal(typeof(SandboxExecutionPolicy), property.PropertyType);
    }

    [Fact]
    public void T2555ARequestKeepsThePolicyIdentityAndAllThreeFields()
    {
        var policy = new SandboxExecutionPolicy(
            SandboxMode.WorkspaceWrite,
            Path.GetFullPath("."),
            new SessionId("s"));

        var request = new PtcRunRequest("return 1;", [], SandboxPolicy: policy);

        var sent = Assert.IsType<SandboxExecutionPolicy>(request.SandboxPolicy);
        Assert.Same(policy, sent);
        Assert.Equal(SandboxMode.WorkspaceWrite, sent.Mode);
        Assert.Equal(policy.WorkspaceRoot, sent.WorkspaceRoot);
        Assert.Equal(policy.SessionId, sent.SessionId);
    }
}
