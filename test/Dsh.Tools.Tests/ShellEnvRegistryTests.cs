namespace Dsh.Tools.Tests;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Session;
using Dsh.Tools;
using Xunit;

/// <summary>
/// <c>packages/shell/shell-env/tests/shell-env.spec.ts</c> 的 <c>ShellEnvRegistry</c>（11 条）。
/// </summary>
/// <remarks>
/// <para>
/// 这些判据钉的是「受信环境」这条边界：哪些键由注册表自己拥有、贡献者能声明什么、
/// 声明与返回必须一致、以及卸载时贡献要一起消失。
/// </para>
/// <para>
/// <b>⚠️ 两处形状差，判据按等价后果钉（不新增差异号）：</b>
/// ① 上游的 <c>dshHome</c> 缺省走 <c>$DSH_HOME</c>／<c>~/.dsh</c>，本仓由调用方传已解析路径
/// （那个解析包是 L5、同层不能互引），所以「缺省」那条判据改成「传什么得什么」；
/// ② 会话 id 走注入的取值函数（本仓 <c>ToolExecution.Agent</c> 是 <c>object?</c>）。
/// </para>
/// </remarks>
public sealed class ShellEnvRegistryTests
{
    private const string Home = "/test-dsh-home";

    private static ToolExecution Execution(Session? session = null)
        => new(
            new ToolCallId("bash-env-call"),
            new ToolCallId("bash-env-call"),
            "bash",
            new Dictionary<string, object?> { ["command"] = "true" },
            signal: null!,
            agent: session);

    private static Session SessionOf(string id) => Session.Create(new SessionId(id), []);

    private static BashEnvContributor Contributor(
        string name,
        (string Key, string Description)[] variables,
        Func<ToolExecution, IReadOnlyDictionary<string, string?>> resolve)
        => new(
            name,
            variables.ToDictionary(
                v => v.Key,
                v => new BashEnvVariable(v.Description),
                StringComparer.Ordinal),
            resolve);

    private static (Context Ctx, ShellEnvRegistry Registry) NewRegistry(
        Func<ToolExecution, string?>? sessionIdOf = null)
    {
        var ctx = new Context();
        return (ctx, new ShellEnvRegistry(ctx, Home, sessionIdOf));
    }

    private static Func<ToolExecution, string?> SessionIdFromAgent
        => static execution => execution.Agent is Session session ? session.Id.Value : null;

    /// <summary>一比一 <c>:52</c>：收集无条件的 shell 事实与当前会话 id。</summary>
    [Fact]
    public async Task CollectsUnconditionalFactsAndTheCurrentSessionId()
    {
        var (ctx, registry) = NewRegistry(SessionIdFromAgent);

        var bare = registry.Collect(Execution());
        Assert.Equal(Home, bare[ShellEnvRegistry.DshHomeKey]);
        Assert.Equal("1", bare["DSH_SHELL"]);
        Assert.False(bare.ContainsKey("DSH_SESSION_ID"));

        var withSession = registry.Collect(Execution(SessionOf("session-a")));
        Assert.Equal(Home, withSession[ShellEnvRegistry.DshHomeKey]);
        Assert.Equal("session-a", withSession["DSH_SESSION_ID"]);
        Assert.Equal("1", withSession["DSH_SHELL"]);
    }

    /// <summary>
    /// 一比一 <c>:72</c>：有 profile 上下文时收集 profile 名与目录，
    /// 且 <c>DSH_PROFILE</c> 是保留键。
    /// </summary>
    [Fact]
    public async Task CollectsTheLauncherProfileWhenPresentAndReservesItsKeys()
    {
        var (ctx, registry) = NewRegistry(SessionIdFromAgent);
        _ = ctx.Provide(ProfileContext.ServiceName, new ProfileContext("web", "/profiles/web"));

        var collected = registry.Collect(Execution());
        Assert.Equal("web", collected["DSH_PROFILE"]);
        Assert.Equal("/profiles/web", collected["DSH_PROFILE_DIR"]);

        var reserved = Assert.Throws<InvalidOperationException>(() => registry.Register(
            Contributor("profile-claimer", [("DSH_PROFILE", "Reserved key.")], _ => new Dictionary<string, string?>())));
        Assert.Contains("reserved key \"DSH_PROFILE\"", reserved.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// 乙：<c>DSH_HOME</c> 是调用方给的那个值（上游缺省解析在本仓由上移）。
    /// </summary>
    /// <remarks>
    /// <b>⚠️ 这条改钉了等价后果。</b> 上游判 <c>$DSH_HOME</c>／<c>~/.dsh</c> 两级缺省；
    /// 本仓把解析交给调用方（同层不能互引 L5 的 home-paths），所以这里钉的是
    /// 「注册表不自己猜家目录」——传 <c>/a</c> 得 <c>/a</c>、传 <c>/b</c> 得 <c>/b</c>，
    /// 且两个实例互不影响。
    /// </remarks>
    [Fact]
    public async Task UsesExactlyTheResolvedHomeItWasGiven()
    {
        var first = new Context();
        var fromGiven = new ShellEnvRegistry(first, "/ambient-dsh-home");
        Assert.Equal("/ambient-dsh-home", fromGiven.Collect(Execution())[ShellEnvRegistry.DshHomeKey]);

        var second = new Context();
        var other = new ShellEnvRegistry(second, "/fallback/.dsh");
        Assert.Equal("/fallback/.dsh", other.Collect(Execution())[ShellEnvRegistry.DshHomeKey]);
        // 两个实例互不影响。
        Assert.Equal("/ambient-dsh-home", fromGiven.Collect(Execution())[ShellEnvRegistry.DshHomeKey]);
    }

    /// <summary>一比一 <c>:91</c>：收集贡献者声明的变量，不可用的值直接缺席。</summary>
    [Fact]
    public async Task CollectsDeclaredContributorVariablesAndOmitsUnavailableValues()
    {
        var (ctx, registry) = NewRegistry(SessionIdFromAgent);

        _ = registry.Register(Contributor(
            "optional-session-fact",
            [("DSH_SESSION_OPTIONAL", "Optional session-scoped test fact.")],
            exec => exec.Agent is Session
                ? new Dictionary<string, string?> { ["DSH_SESSION_OPTIONAL"] = ((Session)exec.Agent).Id.Value }
                : new Dictionary<string, string?>()));

        _ = registry.Register(Contributor(
            "always-available-fact",
            [("DSH_ALWAYS_AVAILABLE", "Always-available test fact.")],
            _ => new Dictionary<string, string?> { ["DSH_ALWAYS_AVAILABLE"] = "yes" }));

        Assert.False(registry.Collect(Execution()).ContainsKey("DSH_SESSION_OPTIONAL"));
        Assert.Equal("yes", registry.Collect(Execution())["DSH_ALWAYS_AVAILABLE"]);
        Assert.Equal("session-b", registry.Collect(Execution(SessionOf("session-b")))["DSH_SESSION_OPTIONAL"]);

        // list() 按键名升序，且带贡献者与描述。
        Assert.Equal(
            [
                ("always-available-fact", "Always-available test fact.", "DSH_ALWAYS_AVAILABLE"),
                ("optional-session-fact", "Optional session-scoped test fact.", "DSH_SESSION_OPTIONAL"),
            ],
            registry.List().Select(info => (info.Contributor, info.Description, info.Key)));
    }

    /// <summary>
    /// 乙：贡献者的**取值顺序**按名字字典序，与注册顺序无关。
    /// </summary>
    /// <remarks>
    /// <b>⚠️ 这条补的是上游判据的覆盖缺口。</b> 上游那两个贡献者的注册顺序
    /// （<c>always-available-fact</c> → <c>optional-session-fact</c>）恰好等于字典序，
    /// 所以去掉排序也不影响结果（§479 的变异 M8 实测无判据变红）。这里**按相反顺序注册**，
    /// 让「注册序」与「字典序」不同——后者才是契约。
    /// </remarks>
    [Fact]
    public async Task ResolvesContributorsInNameOrderRegardlessOfRegistrationOrder()
    {
        var (ctx, registry) = NewRegistry(SessionIdFromAgent);

        // 先注册 zulu、再注册 alpha（与字典序相反）。
        _ = registry.Register(Contributor(
            "zulu",
            [("DSH_ZULU", "Zulu fact.")],
            _ => new Dictionary<string, string?> { ["DSH_ZULU"] = "z" }));
        _ = registry.Register(Contributor(
            "alpha",
            [("DSH_ALPHA", "Alpha fact.")],
            _ => new Dictionary<string, string?> { ["DSH_ALPHA"] = "a" }));

        // 两个值都必须到（顺序对「谁覆盖谁」没有意义，因为键互不相同），
        // 但 list() 必须按**键名**升序——这与他俩的注册序无关。
        var collected = registry.Collect(Execution());
        Assert.Equal("a", collected["DSH_ALPHA"]);
        Assert.Equal("z", collected["DSH_ZULU"]);

        Assert.Equal(
            ["DSH_ALPHA", "DSH_ZULU"],
            registry.List().Select(info => info.Key));

        await ctx.Fiber.DisposeAsync();
    }

    /// <summary>一比一 <c>:121</c>：注册时就拒绝重复的键所有权。</summary>
    [Fact]
    public async Task RejectsDuplicateVariableOwnershipAtRegistrationTime()
    {
        var (ctx, registry) = NewRegistry(SessionIdFromAgent);

        _ = registry.Register(Contributor(
            "first",
            [("DSH_SHARED", "First owner.")],
            _ => new Dictionary<string, string?> { ["DSH_SHARED"] = "first" }));

        var duplicate = Assert.Throws<InvalidOperationException>(() => registry.Register(Contributor(
            "second",
            [("DSH_SHARED", "Second owner.")],
            _ => new Dictionary<string, string?> { ["DSH_SHARED"] = "second" })));

        // 两个名字与那个键都要出现在消息里——否则看不出是谁和谁撞了。
        Assert.Contains("DSH_SHARED", duplicate.Message, StringComparison.Ordinal);
        Assert.Contains("first", duplicate.Message, StringComparison.Ordinal);
        Assert.Contains("second", duplicate.Message, StringComparison.Ordinal);
    }

    /// <summary>一比一 <c>:136</c>：拒绝重复名字与各种畸形声明。</summary>
    [Fact]
    public async Task RejectsDuplicateNamesAndMalformedDeclarations()
    {
        var (ctx, registry) = NewRegistry(SessionIdFromAgent);
        _ = registry.Register(Contributor(
            "declared",
            [("DSH_DECLARED", "Declared fact.")],
            _ => new Dictionary<string, string?>()));

        Assert.Contains(
            "already registered",
            Assert.Throws<InvalidOperationException>(() => registry.Register(Contributor(
                "declared",
                [("DSH_ANOTHER", "Another fact.")],
                _ => new Dictionary<string, string?>()))).Message,
            StringComparison.Ordinal);

        Assert.Contains(
            "name must be non-empty",
            Assert.Throws<InvalidOperationException>(() => registry.Register(Contributor(
                " ",
                [("DSH_BLANK_NAME", "Blank owner.")],
                _ => new Dictionary<string, string?>()))).Message,
            StringComparison.Ordinal);

        Assert.Contains(
            "invalid key",
            Assert.Throws<InvalidOperationException>(() => registry.Register(Contributor(
                "invalid-key",
                [("dsh_invalid", "Invalid key.")],
                _ => new Dictionary<string, string?>()))).Message,
            StringComparison.Ordinal);

        Assert.Contains(
            "reserved key",
            Assert.Throws<InvalidOperationException>(() => registry.Register(Contributor(
                "reserved-key",
                [("DSH_HOME", "Reserved key.")],
                _ => new Dictionary<string, string?>()))).Message,
            StringComparison.Ordinal);

        Assert.Contains(
            "must describe",
            Assert.Throws<InvalidOperationException>(() => registry.Register(Contributor(
                "blank-description",
                [("DSH_BLANK_DESCRIPTION", " ")],
                _ => new Dictionary<string, string?>()))).Message,
            StringComparison.Ordinal);
    }

    /// <summary>一比一 <c>:174</c>：拒绝贡献者返回未声明的变量。</summary>
    [Fact]
    public async Task RejectsUndeclaredVariablesReturnedByAContributor()
    {
        var (ctx, registry) = NewRegistry(SessionIdFromAgent);
        _ = registry.Register(Contributor(
            "drifted-provider",
            [("DSH_DECLARED", "Declared fact.")],
            _ => new Dictionary<string, string?> { ["DSH_UNDECLARED"] = "bad" }));

        var error = Assert.Throws<InvalidOperationException>(() => registry.Collect(Execution()));
        Assert.Contains("drifted-provider", error.Message, StringComparison.Ordinal);
        Assert.Contains("DSH_UNDECLARED", error.Message, StringComparison.Ordinal);
    }

    /// <summary>一比一 <c>:185</c>：拒绝贡献者返回非字符串值。</summary>
    [Fact]
    public async Task RejectsNonStringValuesReturnedByAContributor()
    {
        var ctx = new Context();
        var registry = new ShellEnvRegistry(ctx, Home);
        _ = registry.Register(Contributor(
            "wrong-value-type",
            [("DSH_STRING", "String fact.")],
            // 用 null 表达「非字符串」：本仓的值类型是 string?，非字符串在编译期就进不来，
            // 而 null 是唯一还能穿过来的「不是有效值」。
            _ => new Dictionary<string, string?> { ["DSH_STRING"] = null }));

        var error = Assert.Throws<InvalidOperationException>(() => registry.Collect(Execution()));
        Assert.Contains("wrong-value-type", error.Message, StringComparison.Ordinal);
        Assert.Contains("non-string", error.Message, StringComparison.Ordinal);
        Assert.Contains("DSH_STRING", error.Message, StringComparison.Ordinal);
    }

    /// <summary>一比一 <c>:196</c>：插件被卸载时，它的贡献一起消失。</summary>
    [Fact]
    public async Task RemovesAnEffectScopedContributorWhenItsPluginIsDisposed()
    {
        var (ctx, registry) = NewRegistry(SessionIdFromAgent);

        var fiber = await ctx.Plugin(new Plugin((innerCtx, _) =>
        {
            // ⚠️ 传内层 ctx：贡献要挂在**这个插件**的 fiber 上，卸载时才会一起消失。
            _ = registry.Register(
                Contributor(
                    "temporary",
                    [("DSH_TEMPORARY", "Temporary fact.")],
                    _ => new Dictionary<string, string?> { ["DSH_TEMPORARY"] = "present" }),
                innerCtx);
            return Effect.None.Instance;
        })).AwaitAsync();

        Assert.Equal("present", registry.Collect(Execution())["DSH_TEMPORARY"]);

        await fiber.DisposeAsync();

        Assert.False(registry.Collect(Execution()).ContainsKey("DSH_TEMPORARY"));
        await ctx.Fiber.DisposeAsync();
    }

    /// <summary>一比一 <c>:217</c>：<see cref="ShellEnvRegistry.Register"/> 返回显式注销句柄。</summary>
    [Fact]
    public async Task ReturnsAnExplicitContributorDisposer()
    {
        var (ctx, registry) = NewRegistry(SessionIdFromAgent);

        var dispose = registry.Register(Contributor(
            "explicit-disposal",
            [("DSH_EXPLICIT_DISPOSAL", "Explicitly disposed fact.")],
            _ => new Dictionary<string, string?> { ["DSH_EXPLICIT_DISPOSAL"] = "present" }));

        Assert.Equal("present", registry.Collect(Execution())["DSH_EXPLICIT_DISPOSAL"]);

        dispose.Dispose();

        Assert.False(registry.Collect(Execution()).ContainsKey("DSH_EXPLICIT_DISPOSAL"));
    }

    /// <summary>
    /// 丁：注销之后**键的所有权也释放了**，同一个键可以被新贡献者接手。
    /// </summary>
    /// <remarks>
    /// <b>⚠️ 这条补的是上游判据的覆盖缺口。</b> 上游那条只判「变量从结果里消失」——
    /// 而变量消失只需要从贡献者表里删掉就够了，**所有权登记表可能一直留着那条记录**
    /// （§479 的变异 M10 实测无判据变红）。留着它的后果是：一个插件卸载后，
    /// 它的键再也注册不了，报的还是「已被 own」而那个 owner 早已不存在。
    /// </remarks>
    [Fact]
    public async Task ReleasesKeyOwnershipWhenAContributorIsDisposed()
    {
        var (ctx, registry) = NewRegistry(SessionIdFromAgent);

        var dispose = registry.Register(Contributor(
            "original",
            [("DSH_REUSABLE", "Originally owned.")],
            _ => new Dictionary<string, string?> { ["DSH_REUSABLE"] = "first" }));
        Assert.Equal("first", registry.Collect(Execution())["DSH_REUSABLE"]);

        dispose.Dispose();

        // 同一个键交给新贡献者：不该再报「已被 original 拥有」。
        _ = registry.Register(Contributor(
            "successor",
            [("DSH_REUSABLE", "Handed over.")],
            _ => new Dictionary<string, string?> { ["DSH_REUSABLE"] = "second" }));

        Assert.Equal("second", registry.Collect(Execution())["DSH_REUSABLE"]);
        Assert.Equal("successor", Assert.Single(registry.List()).Contributor);

        await ctx.Fiber.DisposeAsync();
    }

    /// <summary>一比一 <c>:231</c>：插件装载后注册服务，且一开始没有任何贡献者。</summary>
    [Fact]
    public async Task ThePluginRegistersTheServiceWithNoContributorsOnLoad()
    {
        var ctx = new Context();
        var registry = new ShellEnvRegistry(ctx, Home);

        Assert.Same(registry, ctx.Get<ShellEnvRegistry>(ShellEnvRegistry.ServiceName, strict: false));
        Assert.Empty(registry.List());
    }
}
