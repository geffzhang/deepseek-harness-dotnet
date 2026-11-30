namespace Dsh.Ptc.Runtime.Tests;

using Dsh.Cordis;
using Dsh.Sandbox;
using Dsh.Session;

/// <summary>
/// 绑定标识符校验进入 provider 共用闸门；四张排除表不再只是静态判据里的零件。
/// </summary>
public sealed class PtcBindingValidationTests
{
    [Fact]
    public void T2562AReservedBindingGlobalIsRejectedBeforeExecution()
    {
        var failure = Assert.Throws<InvalidOperationException>(() => Resolve(Namespace("console")));

        Assert.Equal("reserved binding global \"console\"", failure.Message);
    }

    [Fact]
    public void T2563ADuplicateBindingGlobalIsRejected()
    {
        var failure = Assert.Throws<InvalidOperationException>(() => Resolve(
            Namespace("tools"), Namespace("tools")));

        Assert.Equal("duplicate binding global \"tools\"", failure.Message);
    }

    [Fact]
    public void T2564AnErrorClassCannotTakeABindingGlobalSlot()
    {
        var ns = new PtcBindingNamespace(
            "tools",
            new Dictionary<string, PtcBindingFunction>(StringComparer.Ordinal),
            new PtcBindingErrorClass("console", "detail"));

        var failure = Assert.Throws<InvalidOperationException>(() => Resolve(ns));

        Assert.Equal("reserved binding global \"console\"", failure.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("message")]
    [InlineData("__dict__")]
    public void T2565AnUnusableErrorMemberIsRejected(string member)
    {
        var ns = new PtcBindingNamespace(
            "tools",
            new Dictionary<string, PtcBindingFunction>(StringComparer.Ordinal),
            new PtcBindingErrorClass("ToolError", member));

        Assert.Throws<InvalidOperationException>(() => Resolve(ns));
    }

    [Fact]
    public void T2566AValidPortableBindingTablePasses()
    {
        var ns = new PtcBindingNamespace(
            "tools",
            new Dictionary<string, PtcBindingFunction>(StringComparer.Ordinal),
            new PtcBindingErrorClass("ToolError", "detail"));

        var spec = Resolve(ns);

        Assert.Equal(Path.GetFullPath("."), spec.Cwd);
    }

    private static PtcRunSpec Resolve(params PtcBindingNamespace[] bindings) =>
        new ProbeRuntime().Resolve(new PtcRunRequest(
            "return 1;", bindings, Cwd: Path.GetFullPath(".")));

    private static PtcBindingNamespace Namespace(string global) =>
        new(global, new Dictionary<string, PtcBindingFunction>(StringComparer.Ordinal));

    private sealed class ProbeRuntime : PtcRuntime
    {
        public ProbeRuntime() : base(new Context())
        {
        }

        public override string Language => "typescript";

        public override string Isolation => "probe";

        public override SandboxMode? SandboxMode => null;

        public override PtcRunSpec Resolve(PtcRunRequest request) => ResolveWithPolicy(request);

        public override Task<PtcRunResult> RunAsync(PtcRunSpec spec) =>
            throw new NotSupportedException("this probe only resolves");
    }
}
