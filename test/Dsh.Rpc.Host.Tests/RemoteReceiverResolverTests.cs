namespace Dsh.Rpc.Host.Tests;

using Dsh.Cordis;
using Dsh.Rpc;

/// <summary>
/// 接收方解析与绑定校验的判据（上游准入流水第 7–8 步：<c>resolveReceiverContext</c> 的 direct 一半
/// ＋ <c>validateBinding</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 这组要证明的核心：服务挂错位置必须被挡住。</b>
/// descriptor 说自己是 <c>llm/discoverModels</c>，而拿到的服务声明自己是 <c>session/create</c>——
/// **这种错配没有任何别的症状**：调用照样成功、结果照样返回，只是调用了错的服务。
/// </para>
/// </remarks>
public sealed class RemoteReceiverResolverTests
{
    private const string Endpoint = "llm/discoverModels";

    private static RemoteMethodDescriptor Descriptor(
        string service = "llm",
        string? @namespace = null,
        string method = "DiscoverModelsAsync") => new()
        {
            Service = service,
            Namespace = @namespace,
            Method = method,
        };

    /// <summary>一个正确声明的服务。</summary>
    private sealed class GoodService : IRemoteBoundService
    {
        public RemoteServiceBinding RemoteBinding { get; }

        public GoodService(string serviceKey = "llm", string @namespace = "llm")
        {
            RemoteBinding = new RemoteServiceBinding
            {
                // ⚠️ 必须指向 this —— 那是"这个绑定属于这个实例"的唯一证据。
                Service = this,
                ServiceKey = serviceKey,
                Namespace = @namespace,
            };
        }
    }

    /// <summary>一个**没有**声明绑定的服务。</summary>
    private sealed class UnboundService;

    [Fact]
    public void ResolvesAProvidedServiceAndValidatesIt()
    {
        var context = new Context();
        var service = new GoodService();
        context.Provide("llm", service);

        var resolved = RemoteReceiverResolver.Resolve<GoodService>(context, Descriptor(), Endpoint);

        Assert.Same(service, resolved);
    }

    [Fact]
    public void ThrowsWhenTheServiceIsNotProvided()
    {
        // ⚠️ 服务不在 ⇒ 抛，不返回 null。让调用方拿到 null 会把"服务没装"
        //    变成一次空引用，那在诊断上毫无价值。
        var context = new Context();

        var error = Assert.Throws<RemoteServiceUnavailableException>(() =>
            RemoteReceiverResolver.Resolve<GoodService>(context, Descriptor(), Endpoint));

        Assert.Equal("llm", error.Service);
        Assert.Equal(Endpoint, error.Endpoint);
    }

    [Fact]
    public void ThrowsWhenTheServiceDeclaresNoBinding()
    {
        // "忘了声明"与"声明的对不上"是两件事，诊断要能分开。
        var context = new Context();
        context.Provide("llm", new UnboundService());

        var error = Assert.Throws<RemoteBindingException>(() =>
            RemoteReceiverResolver.Resolve<UnboundService>(context, Descriptor(), Endpoint));

        Assert.Contains("has no visible Remote binding", error.Problem, StringComparison.Ordinal);
    }

    [Fact]
    public void ThrowsWhenTheBindingPointsAtAnotherInstance()
    {
        // ⚠️ 这一格是 C# 版本收紧的关键：绑定从别处抄来，引用不等就必须拒。
        //    值相等的 record 会让"抄绑定"看起来合法，所以比的是引用。
        var context = new Context();
        var other = new GoodService();
        var thief = new GoodService();
        // 把这个实例的绑定换成指向另一个实例的那份。
        var stolen = thief.RemoteBinding with { Service = other };
        context.Provide("llm", new StolenBindingService(stolen));

        var error = Assert.Throws<RemoteBindingException>(() =>
            RemoteReceiverResolver.Resolve<StolenBindingService>(context, Descriptor(), Endpoint));

        Assert.Contains("points at another instance", error.Problem, StringComparison.Ordinal);
    }

    [Fact]
    public void ThrowsWhenTheServiceKeyMismatchesTheDescriptor()
    {
        var context = new Context();
        context.Provide("llm", new GoodService(serviceKey: "session"));

        var error = Assert.Throws<RemoteBindingException>(() =>
            RemoteReceiverResolver.Resolve<GoodService>(context, Descriptor(), Endpoint));

        Assert.Contains("declares its key as \"session\"", error.Problem, StringComparison.Ordinal);
    }

    [Fact]
    public void ThrowsWhenTheNamespaceMismatchesTheDescriptor()
    {
        var context = new Context();
        context.Provide("llm", new GoodService(@namespace: "session"));

        var error = Assert.Throws<RemoteBindingException>(() =>
            RemoteReceiverResolver.Resolve<GoodService>(context, Descriptor(), Endpoint));

        Assert.Contains("declares namespace \"session\"", error.Problem, StringComparison.Ordinal);
    }

    [Fact]
    public void DefaultsTheNamespaceToTheServiceKey()
    {
        // descriptor 没写 namespace 时约定等于 Service——服务照这条约定声明就该通过。
        var context = new Context();
        context.Provide("llm", new GoodService(@namespace: "llm"));

        var resolved = RemoteReceiverResolver.Resolve<GoodService>(
            context, Descriptor(@namespace: null), Endpoint);

        Assert.NotNull(resolved);
    }

    [Fact]
    public void AcceptsAnExplicitNamespaceThatMatches()
    {
        var context = new Context();
        context.Provide("llm", new GoodService(serviceKey: "llm", @namespace: "models"));

        var resolved = RemoteReceiverResolver.Resolve<GoodService>(
            context, Descriptor(@namespace: "models"), Endpoint);

        Assert.NotNull(resolved);
    }

    [Fact]
    public void ReportsMissingBeforeMismatched()
    {
        // ⚠️ 校验顺序：先"在不在"、再"对不对"。反过来的话，"服务不在"会被报成
        //    "绑定不一致"，而那会让人去查 descriptor 而不是装配。
        var context = new Context();

        var error = Assert.Throws<RemoteServiceUnavailableException>(() =>
            RemoteReceiverResolver.Resolve<GoodService>(context, Descriptor(service: "absent"), Endpoint));

        Assert.Equal("absent", error.Service);
    }

    [Fact]
    public void ReadsABindingThroughTheInterfaceOnly()
    {
        // 没实现 IRemoteBoundService 的实例读不出绑定——返回 null 而不是抛。
        Assert.Null(Bindings.Of(new UnboundService()));

        var bound = new GoodService();
        Assert.Same(bound.RemoteBinding, Bindings.Of(bound));
    }

    /// <summary>一个持有"从别处抄来的"绑定的服务。</summary>
    private sealed class StolenBindingService(RemoteServiceBinding binding) : IRemoteBoundService
    {
        public RemoteServiceBinding RemoteBinding { get; } = binding;
    }
}
