namespace Dsh.Ptc.Runtime.Tests;

using Dsh.Cordis;
using Dsh.Cosmokit;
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

    [Fact]
    public void T2556AConfinedRuntimeRejectsAMissingPolicy()
    {
        var runtime = new ProbeRuntime(SandboxMode.ReadOnly);

        var failure = Assert.Throws<InvalidOperationException>(() => runtime.Resolve(
            new PtcRunRequest("return 1;", [], Cwd: Path.GetFullPath("."))));

        Assert.Equal("run requires a resolved sandbox policy", failure.Message);
    }

    [Fact]
    public void T2557AConfinedRuntimeUsesThePolicyWorkspaceAndKeepsTheBudget()
    {
        var runtime = new ProbeRuntime(
            SandboxMode.WorkspaceWrite, new PtcRuntimeTimeout(1000, 500));
        var policy = new SandboxExecutionPolicy(
            SandboxMode.WorkspaceWrite, Path.GetFullPath("."), new SessionId("s"));
        var request = new PtcRunRequest(
            "return 1;", [], SandboxPolicy: policy, TimeoutMs: Optional<double?>.Of(12.5));

        var spec = runtime.Resolve(request);

        Assert.Same(request, spec.Request);
        Assert.Equal(policy.WorkspaceRoot, spec.Cwd);
        Assert.Equal(12.5, spec.TimeoutMs);
    }

    [Fact]
    public void T2558AnUnconfinedRuntimeRejectsAPolicyButAcceptsAnExplicitCwd()
    {
        var runtime = new ProbeRuntime(null);
        var policy = new SandboxExecutionPolicy(
            SandboxMode.ReadOnly, Path.GetFullPath("."), new SessionId("s"));

        var failure = Assert.Throws<InvalidOperationException>(() => runtime.Resolve(
            new PtcRunRequest("return 1;", [], SandboxPolicy: policy)));
        Assert.Equal("runtime does not support confinement but received a sandbox policy", failure.Message);

        var cwd = Path.GetFullPath(".");
        var spec = runtime.Resolve(new PtcRunRequest("return 1;", [], Cwd: cwd));
        Assert.Equal(cwd, spec.Cwd);
    }

    [Fact]
    public void T2559ARuntimeWithoutPerCallTimeoutRejectsAnExplicitBudget()
    {
        var runtime = new ProbeRuntime(null);
        var request = new PtcRunRequest(
            "return 1;", [], Cwd: Path.GetFullPath("."), TimeoutMs: Optional<double?>.Of(10));

        var failure = Assert.Throws<InvalidOperationException>(() => runtime.Resolve(request));

        Assert.Equal("per-call timeout is unsupported", failure.Message);
    }

    [Fact]
    public void T2560AnUnsetBudgetTakesTheDefaultCappedByTheMaximum()
    {
        var runtime = new ProbeRuntime(null, new PtcRuntimeTimeout(1000, 500));
        var spec = runtime.Resolve(new PtcRunRequest(
            "return 1;", [], Cwd: Path.GetFullPath(".")));

        Assert.Equal(500, spec.TimeoutMs);
    }

    [Fact]
    public void T2561AnExplicitBudgetIsCappedButNullAndBadValuesAreDistinguished()
    {
        var runtime = new ProbeRuntime(null, new PtcRuntimeTimeout(1000, 500));
        var cwd = Path.GetFullPath(".");

        var capped = runtime.Resolve(new PtcRunRequest(
            "return 1;", [], Cwd: cwd, TimeoutMs: Optional<double?>.Of(900)));
        Assert.Equal(500, capped.TimeoutMs);

        var none = runtime.Resolve(new PtcRunRequest(
            "return 1;", [], Cwd: cwd, TimeoutMs: Optional<double?>.Of(null)));
        Assert.Null(none.TimeoutMs);

        foreach (var bad in new[] { 0, -1, double.NaN, double.PositiveInfinity })
        {
            var rejection = Assert.Throws<InvalidOperationException>(() => runtime.Resolve(
                new PtcRunRequest(
                    "return 1;", [], Cwd: cwd, TimeoutMs: Optional<double?>.Of(bad))));
            Assert.Equal("timeoutMs must be a positive finite number", rejection.Message);
        }
    }

    private sealed class ProbeRuntime(
        SandboxMode? mode,
        PtcRuntimeTimeout? timeout = null) : PtcRuntime(new Context())
    {
        public override string Language => "typescript";

        public override string Isolation => "probe";

        public override SandboxMode? SandboxMode => mode;

        public override PtcRuntimeTimeout? Timeout => timeout;

        public override PtcRunSpec Resolve(PtcRunRequest request) => ResolveWithPolicy(request);

        public override Task<PtcRunResult> RunAsync(PtcRunSpec spec) =>
            throw new NotSupportedException("this probe only resolves");
    }
}
