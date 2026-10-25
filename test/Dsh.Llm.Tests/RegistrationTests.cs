namespace Dsh.Llm.Tests;

using Dsh.Ai;
using Dsh.Cordis;

/// <summary>适配器注册表：全或无、原子替换、释放后拒绝。</summary>
public sealed class RegistrationTests
{
    [Fact]
    public void Runtime_ShouldProvideItselfAsLlmService()
    {
        using var fixture = new LlmFixture();
        Assert.Same(fixture.Runtime, fixture.Context.GetService(LlmRuntime.ServiceName, strict: false));
    }

    [Fact]
    public void ListProviders_ShouldReturnRegisteredRoutesInRegistrationOrder()
    {
        using var fixture = new LlmFixture();
        fixture.Runtime.RegisterAdapter(["z", "a", "m"], new ScriptedAdapter());

        Assert.Equal(
            new[] { "z", "a", "m" },
            fixture.Runtime.ListProviders().Select(provider => provider.Id).ToArray());
    }

    [Fact]
    public void RegisterAdapter_WhenRoutesAreEmpty_ShouldReject()
    {
        using var fixture = new LlmFixture();

        var error = Assert.Throws<LlmError>(
            () => fixture.Runtime.RegisterAdapter([], new ScriptedAdapter()));

        Assert.Equal(LlmServiceErrorCodes.InvalidAdapter, error.Code);
        Assert.Empty(fixture.Runtime.ListProviders());
    }

    [Fact]
    public void RegisterAdapter_WhenProviderNameIsEmpty_ShouldReject()
    {
        using var fixture = new LlmFixture();

        var error = Assert.Throws<LlmError>(
            () => fixture.Runtime.RegisterAdapter([""], new ScriptedAdapter()));

        Assert.Equal(LlmServiceErrorCodes.InvalidAdapter, error.Code);
    }

    [Fact]
    public void RegisterAdapter_WhenMetadataChangesTheId_ShouldReject()
    {
        using var fixture = new LlmFixture();
        var adapter = new ScriptedAdapter
        {
            ProviderInfoHook = provider => new LlmProviderInfo($"{provider}-renamed", provider),
        };

        var error = Assert.Throws<LlmError>(() => fixture.Runtime.RegisterAdapter(["p"], adapter));

        Assert.Equal(LlmServiceErrorCodes.InvalidAdapter, error.Code);
        Assert.Contains("must preserve its id", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RegisterAdapter_WhenMetadataHasEmptyName_ShouldReject()
    {
        using var fixture = new LlmFixture();
        var adapter = new ScriptedAdapter
        {
            ProviderInfoHook = provider => new LlmProviderInfo(provider, string.Empty),
        };

        var error = Assert.Throws<LlmError>(() => fixture.Runtime.RegisterAdapter(["p"], adapter));

        Assert.Equal(LlmServiceErrorCodes.InvalidAdapter, error.Code);
    }

    [Fact]
    public void RegisterAdapter_WhenAnotherAdapterOwnsTheRoute_ShouldReject()
    {
        using var fixture = new LlmFixture();
        fixture.Runtime.RegisterAdapter(["taken"], new ScriptedAdapter());

        var error = Assert.Throws<LlmError>(
            () => fixture.Runtime.RegisterAdapter(["taken"], new ScriptedAdapter()));

        Assert.Equal(LlmServiceErrorCodes.DuplicateAdapter, error.Code);
    }

    [Fact]
    public void RegisterAdapter_WhenOneRouteConflicts_ShouldRegisterNone()
    {
        using var fixture = new LlmFixture();
        fixture.Runtime.RegisterAdapter(["taken"], new ScriptedAdapter());

        var error = Assert.Throws<LlmError>(
            () => fixture.Runtime.RegisterAdapter(["fresh", "taken"], new ScriptedAdapter()));

        Assert.Equal(LlmServiceErrorCodes.DuplicateAdapter, error.Code);

        // 全或无：冲突发生在第二个路由上，第一个也不能留下来。
        Assert.Equal(new[] { "taken" }, fixture.Runtime.ListProviders().Select(p => p.Id).ToArray());
    }

    [Fact]
    public void RegisterAdapter_WhenTheSameRouteAppearsTwice_ShouldReject()
    {
        using var fixture = new LlmFixture();

        var error = Assert.Throws<LlmError>(
            () => fixture.Runtime.RegisterAdapter(["dup", "dup"], new ScriptedAdapter()));

        Assert.Equal(LlmServiceErrorCodes.DuplicateAdapter, error.Code);
    }

    [Fact]
    public void RegisterAdapter_ShouldCaptureTheAdapterOwnedRetryPolicy()
    {
        using var fixture = new LlmFixture();
        var adapter = new ScriptedAdapter
        {
            RetryPolicyHook = _ => new ResolvedAlwaysRetryPolicy
            {
                Backoff = new ResolvedRetryBackoff(250, 5_000, 0.25),
            },
        };

        fixture.Runtime.RegisterAdapter(["p"], adapter);

        var policy = fixture.Runtime.ProviderRetryPolicy("p");
        Assert.Equal("always", policy.Mode);
        Assert.Equal(250, policy.Backoff.InitialDelayMs);
    }

    [Fact]
    public void RegisterAdapter_WhenTheAdapterDeclaresNoPolicy_ShouldUseTheResolvedDefaults()
    {
        using var fixture = new LlmFixture();
        fixture.Runtime.RegisterAdapter(["p"], new ScriptedAdapter());

        var policy = Assert.IsType<ResolvedNormalRetryPolicy>(fixture.Runtime.ProviderRetryPolicy("p"));
        Assert.Equal(RetryPolicies.DefaultMaxRetries, policy.MaxRetries);
        Assert.Equal(RetryPolicies.DefaultRetryableCodes, policy.RetryableCodes);
        Assert.Equal(500, policy.Backoff.InitialDelayMs);
    }

    [Fact]
    public void Replace_ShouldSwapTheRouteSetOfTheSameRegistration()
    {
        using var fixture = new LlmFixture();
        var handle = fixture.Runtime.RegisterAdapter(["old"], new ScriptedAdapter());

        handle.Replace(["new-a", "new-b"]);

        Assert.Equal(new[] { "new-a", "new-b" }, fixture.Runtime.ListProviders().Select(p => p.Id).ToArray());
    }

    [Fact]
    public void Replace_WhenACandidateConflicts_ShouldLeaveTheCurrentRoutesUntouched()
    {
        using var fixture = new LlmFixture();
        fixture.Runtime.RegisterAdapter(["taken"], new ScriptedAdapter());
        var handle = fixture.Runtime.RegisterAdapter(["mine"], new ScriptedAdapter());

        var error = Assert.Throws<LlmError>(() => handle.Replace(["mine", "taken"]));

        Assert.Equal(LlmServiceErrorCodes.DuplicateAdapter, error.Code);

        // 这是"交换"而不是"先删后加"的判据：失败之后 mine 还在。
        Assert.Equal(new[] { "taken", "mine" }, fixture.Runtime.ListProviders().Select(p => p.Id).ToArray());
    }

    [Fact]
    public void Replace_WithAnEmptySet_ShouldBeLegal()
    {
        using var fixture = new LlmFixture();
        var handle = fixture.Runtime.RegisterAdapter(["only"], new ScriptedAdapter());

        handle.Replace([]);

        Assert.Empty(fixture.Runtime.ListProviders());

        // 仍然活着：还能再换回来。这条是"空集合法"真正要保护的性质。
        handle.Replace(["back"]);
        Assert.Equal(new[] { "back" }, fixture.Runtime.ListProviders().Select(p => p.Id).ToArray());
    }

    [Fact]
    public void Dispose_ShouldRemoveEveryRouteAndRefuseLaterReplace()
    {
        using var fixture = new LlmFixture();
        var handle = fixture.Runtime.RegisterAdapter(["a", "b"], new ScriptedAdapter());

        handle.Dispose();

        Assert.Empty(fixture.Runtime.ListProviders());

        var error = Assert.Throws<LlmError>(() => handle.Replace(["c"]));
        Assert.Equal(LlmServiceErrorCodes.RegistrationDisposed, error.Code);

        // 被拒之后仍然不能有残留。
        Assert.Empty(fixture.Runtime.ListProviders());
    }

    [Fact]
    public async Task Registration_ShouldBeReleasedWhenItsFiberUnloads()
    {
        var context = new Context();
        var runtime = new LlmRuntime(context);
        var handle = runtime.RegisterAdapter(["p"], new ScriptedAdapter());

        await context.Fiber.DisposeAsync();
        Assert.Empty(runtime.ListProviders());

        // fiber 卸载同样把 released 置位，于是 replace 也必须被拒。
        var error = Assert.Throws<LlmError>(() => handle.Replace(["p"]));
        Assert.Equal(LlmServiceErrorCodes.RegistrationDisposed, error.Code);
    }

    [Fact]
    public void AdaptersUpdated_ShouldFireOnRegisterReplaceAndDispose()
    {
        using var fixture = new LlmFixture();
        var notifications = 0;
        fixture.Context.On(LlmRuntime.AdaptersUpdatedEvent, _ =>
        {
            notifications++;
            return null;
        });

        var handle = fixture.Runtime.RegisterAdapter(["p"], new ScriptedAdapter());
        Assert.Equal(1, notifications);

        handle.Replace(["q"]);
        Assert.Equal(2, notifications);

        handle.Dispose();
        Assert.Equal(3, notifications);
    }

    [Fact]
    public void AdaptersUpdated_WhenAListenerThrows_ShouldStillCommitAndReachLaterListeners()
    {
        using var fixture = new LlmFixture();
        var reachedSecond = false;

        fixture.Context.On(LlmRuntime.AdaptersUpdatedEvent, _ => throw new InvalidOperationException("boom"));
        fixture.Context.On(LlmRuntime.AdaptersUpdatedEvent, _ =>
        {
            reachedSecond = true;
            return null;
        });

        fixture.Runtime.RegisterAdapter(["p"], new ScriptedAdapter());

        // 提交没有被否决。
        Assert.Equal(new[] { "p" }, fixture.Runtime.ListProviders().Select(provider => provider.Id).ToArray());

        // 后面的监听器照样跑到 —— 普通 emit 在这里会停在前一个。
        Assert.True(reachedSecond);

        // 而且失败没有被吞掉。
        Assert.NotEmpty(fixture.Context.Logger.Errors);
    }

    [Fact]
    public void AdaptersUpdated_WhenAListenerRejectsAsynchronously_ShouldBeContained()
    {
        using var fixture = new LlmFixture();
        var reachedSecond = false;

        // emit 的监听器可以是异步的；它的拒绝不能变成"未观察的异常"——那既没进日志，
        // 也不会让任何测试变红。上游同样为这一支单独挂了一个 then(undefined, warn)。
        fixture.Context.On(
            LlmRuntime.AdaptersUpdatedEvent,
            _ => Task.FromException(new InvalidOperationException("async boom")));
        fixture.Context.On(LlmRuntime.AdaptersUpdatedEvent, _ =>
        {
            reachedSecond = true;
            return null;
        });

        fixture.Runtime.RegisterAdapter(["p"], new ScriptedAdapter());

        Assert.True(reachedSecond);
        Assert.NotEmpty(fixture.Context.Logger.Errors);
    }

    [Fact]
    public void ImageRequestPricing_ShouldDegradeToNullForUnknownProviders()
    {
        using var fixture = new LlmFixture();

        // 未注册的路由不抛：调用方在给可能早已卸载的持久历史计价。
        Assert.Null(fixture.Runtime.ImageRequestPricing("gone", "m"));
    }

    [Fact]
    public void ImageRequestPricing_ShouldAskTheOwningAdapter()
    {
        using var fixture = new LlmFixture();
        var pricing = new FakePricing();
        fixture.Runtime.RegisterAdapter(["p"], new ScriptedAdapter { Pricing = pricing });

        Assert.Same(pricing, fixture.Runtime.ImageRequestPricing("p", "m"));
    }

    private sealed class FakePricing : ILlmImageRequestPricing
    {
        public IReadOnlyList<LlmImageRequestPrice> PriceImages(IReadOnlyList<ImageBlock> images) =>
            [.. images.Select(_ => new LlmImageRequestPrice(0, "text"))];
    }
}
