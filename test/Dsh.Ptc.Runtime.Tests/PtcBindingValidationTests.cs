namespace Dsh.Ptc.Runtime.Tests;

using System.Text.Json.Nodes;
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

    [Theory]
    [InlineData("$name")]
    [InlineData("")]
    [InlineData("while")]
    [InlineData("lambda")]
    [InlineData("console")]
    public void T2567RejectsUnusableBindingGlobals(string global)
    {
        var failure = Assert.Throws<InvalidOperationException>(() => Resolve(Namespace(global)));
        Assert.Contains($"\"{global}\"", failure.Message);
    }

    [Fact]
    public void T2568AcceptsArbitraryOwnMemberNamesAndRejectsDuplicateGlobals()
    {
        var functions = new Dictionary<string, PtcBindingFunction>(StringComparer.Ordinal)
        {
            ["__proto__"] = _ => Task.FromResult<JsonNode?>(JsonValue.Create("own")),
            ["constructor"] = _ => Task.FromResult<JsonNode?>(JsonValue.Create("own")),
            ["toString"] = _ => Task.FromResult<JsonNode?>(JsonValue.Create("own")),
        };
        var ns = new PtcBindingNamespace("tools", functions);

        var validated = new ProbeRuntime().Validate(new PtcRunRequest(
            "return 1;", [ns], Cwd: Path.GetFullPath(".")));

        Assert.Same(ns, validated["tools"]);
        Assert.Equal(3, validated["tools"].Functions.Count);
        Assert.True(validated["tools"].Functions.ContainsKey("__proto__"));
        var failure = Assert.Throws<InvalidOperationException>(() => Resolve(ns, ns));
        Assert.Equal("duplicate binding global \"tools\"", failure.Message);
    }

    [Theory]
    [InlineData("$name")]
    [InlineData("while")]
    [InlineData("console")]
    [InlineData("tools")]
    public void T2569RejectsUnusableErrorClassNames(string name)
    {
        var ns = new PtcBindingNamespace(
            "tools",
            new Dictionary<string, PtcBindingFunction>(StringComparer.Ordinal),
            new PtcBindingErrorClass(name, "detail"));

        var failure = Assert.Throws<InvalidOperationException>(() => Resolve(ns));

        Assert.Contains($"\"{name}\"", failure.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("name")]
    [InlineData("__member__")]
    public void T2570RejectsUnusableErrorMemberProperties(string member)
    {
        var ns = new PtcBindingNamespace(
            "tools",
            new Dictionary<string, PtcBindingFunction>(StringComparer.Ordinal),
            new PtcBindingErrorClass("ToolError", member));

        var failure = Assert.Throws<InvalidOperationException>(() => Resolve(ns));
        Assert.Equal($"binding error member property \"{member}\" is not usable", failure.Message);
    }

    [Fact]
    public void T2571RejectsTwoInjectedConstructorsWithTheSameName()
    {
        var first = new PtcBindingNamespace(
            "first",
            new Dictionary<string, PtcBindingFunction>(StringComparer.Ordinal),
            new PtcBindingErrorClass("ToolError", "member"));
        var second = new PtcBindingNamespace(
            "second",
            new Dictionary<string, PtcBindingFunction>(StringComparer.Ordinal),
            new PtcBindingErrorClass("ToolError", "member"));

        var failure = Assert.Throws<InvalidOperationException>(() => Resolve(first, second));

        Assert.Equal("duplicate injected global \"ToolError\"", failure.Message);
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

        public IReadOnlyDictionary<string, PtcBindingNamespace> Validate(PtcRunRequest request) => ValidateBindings(request);

        public override Task<PtcRunResult> RunAsync(PtcRunSpec spec) =>
            throw new NotSupportedException("this probe only resolves");
    }
}
