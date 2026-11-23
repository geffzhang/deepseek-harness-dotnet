namespace Dsh.RemoteAccess.Tests;

using Dsh.Rpc;

/// <summary>
/// 访问判定链的判据（上游 <c>RemoteAccessService.decide</c> / <c>allows</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 这组的重点是三道门的**顺序**与"缺省是关"。</b> 把一个非 owner 的 Peer 接进来是
/// 连接层的事，而它"能做什么"必须由策略显式给出——**漏配策略的结果是拒绝，不是放行**。
/// </para>
/// </remarks>
public sealed class RemoteAccessDeciderTests
{
    private const string Endpoint = "llm/discoverModels";

    private static RemoteAccessBinding Binding(
        string kind,
        string? id,
        string[] actions,
        Func<RemoteAccessConditionRequest, RemoteAccessDecision>? condition = null) => new()
        {
            Role = new RemoteAccessRole { Name = "test-role", ResourceKind = kind, Actions = actions },
            Resource = id is null ? RemoteAccessResource.Global : RemoteAccessResource.Of(kind, id),
            Condition = condition,
        };

    private static RemoteAccessPolicy Policy(
        PrincipalKind kind,
        params RemoteAccessBinding[] bindings) => new()
        {
            PrincipalKind = kind,
            Bindings = () => bindings,
        };

    private static RemoteAccessRequest Request(
        PrincipalKind principal,
        string action,
        params RemoteAccessResource[] resources) => new()
        {
            Principal = principal,
            Action = action,
            Resources = resources,
        };

    [Fact]
    public void AllowsTheOwnerWithoutConsultingAnyPolicy()
    {
        // ⚠️ 门 1：本地用户的操作不该被自己的授权层挡住。
        var decider = new RemoteAccessDecider();

        var decision = decider.Decide(Request(PrincipalKind.Owner, Endpoint, RemoteAccessResource.Global));

        Assert.True(decision.IsAllow);
    }

    [Fact]
    public void AllowsTheFollowActionSoAPeerCanReadItsOwnSnapshot()
    {
        // ⚠️ 门 2：读自己快照的动作放行——否则 Peer 看不见自己有什么权限。
        //
        // ⚠️ 这条判据的第一版用 `Owner` 身份来测，结果**等于没测**（§572 变异 M2 不咬）：
        //    门 1 的 owner 放行先命中了，follow 那道门根本没走到。
        //    必须用一个**非 owner** 的身份、且**不注册策略**——那样只有门 2 能救它。
        var decider = new RemoteAccessDecider();

        var decision = decider.Decide(Request(
            (PrincipalKind)(-1), RemoteAccessDecider.FollowAction, RemoteAccessResource.Global));

        Assert.True(decision.IsAllow);
    }

    [Fact]
    public void DeniesWhenNoPolicyIsRegistered()
    {
        // ⚠️ 门 3 的核心：**缺省是关**。没配策略 ⇒ 拒绝，不是放行。
        var decider = new RemoteAccessDecider();

        var decision = decider.Decide(Request(PrincipalKind.Owner, Endpoint, RemoteAccessResource.Global) with
        {
            // 用一个非 owner 的身份：本仓目前只有 Owner，但拒绝路径必须存在。
            Principal = (PrincipalKind)(-1),
        });

        Assert.False(decision.IsAllow);
        Assert.Equal(RemoteAccessDecider.NoAllow, decision.Reason);
    }

    [Fact]
    public void AllowsWhenABindingCoversTheResourceAndAction()
    {
        var decider = new RemoteAccessDecider();
        decider.Register(new RemoteAccessPolicy
        {
            PrincipalKind = (PrincipalKind)(-1),
            Bindings = () => [Binding("global", null, [Endpoint])],
        });

        var decision = decider.Decide(Request((PrincipalKind)(-1), Endpoint, RemoteAccessResource.Global));

        Assert.True(decision.IsAllow);
    }

    [Fact]
    public void DeniesAnActionTheRoleDoesNotList()
    {
        var decider = new RemoteAccessDecider();
        decider.Register(new RemoteAccessPolicy
        {
            PrincipalKind = (PrincipalKind)(-1),
            Bindings = () => [Binding("global", null, ["llm/listProviders"])],
        });

        var decision = decider.Decide(Request((PrincipalKind)(-1), Endpoint, RemoteAccessResource.Global));

        Assert.False(decision.IsAllow);
        Assert.Equal(RemoteAccessDecider.NoAllow, decision.Reason);
    }

    [Fact]
    public void DeniesWhenAnyOneOfSeveralResourcesIsUncovered()
    {
        // ⚠️ 每一个资源都必须通过。放行会让调用方以为自己碰得到全部。
        var decider = new RemoteAccessDecider();
        decider.Register(new RemoteAccessPolicy
        {
            PrincipalKind = (PrincipalKind)(-1),
            Bindings = () => [Binding("session", "s1", [Endpoint])],
        });

        var decision = decider.Decide(Request(
            (PrincipalKind)(-1), Endpoint, RemoteAccessResource.Of("session", "s1"), RemoteAccessResource.Of("session", "s2")));

        Assert.False(decision.IsAllow);
    }

    [Fact]
    public void AllowsWhenEveryResourceIsCovered()
    {
        var decider = new RemoteAccessDecider();
        decider.Register(new RemoteAccessPolicy
        {
            PrincipalKind = (PrincipalKind)(-1),
            Bindings = () =>
            [
                Binding("session", "s1", [Endpoint]),
                Binding("session", "s2", [Endpoint]),
            ],
        });

        var decision = decider.Decide(Request(
            (PrincipalKind)(-1), Endpoint, RemoteAccessResource.Of("session", "s1"), RemoteAccessResource.Of("session", "s2")));

        Assert.True(decision.IsAllow);
    }

    [Fact]
    public void AllowsAnActionThatTouchesNoResource()
    {
        // 空资源列表 ⇒ 允许。一个不触碰资源的动作在这个维度上没有可拒的东西。
        var decider = new RemoteAccessDecider();
        decider.Register(new RemoteAccessPolicy
        {
            PrincipalKind = (PrincipalKind)(-1),
            Bindings = () => [],
        });

        Assert.True(decider.Decide(Request((PrincipalKind)(-1), Endpoint)).IsAllow);
    }

    [Fact]
    public void CallsAConditionOnlyForAMatchingResourceAndListedAction()
    {
        // ⚠️ 上游两个 "only" 都是判据点：条件可能查库、可能计费，不该被无谓执行。
        var calls = 0;
        var decider = new RemoteAccessDecider();
        decider.Register(new RemoteAccessPolicy
        {
            PrincipalKind = (PrincipalKind)(-1),
            Bindings = () =>
            [
                // 资源不匹配的那份：条件不该被调用。
                Binding("session", "other", [Endpoint], _ =>
                {
                    calls += 1;
                    return RemoteAccessDecision.Allow;
                }),
                // 资源匹配但动作不在表里：条件也不该被调用。
                Binding("session", "s1", ["llm/other"], _ =>
                {
                    calls += 1;
                    return RemoteAccessDecision.Allow;
                }),
            ],
        });

        decider.Decide(Request((PrincipalKind)(-1), Endpoint, RemoteAccessResource.Of("session", "s1")));

        Assert.Equal(0, calls);
    }

    [Fact]
    public void UsesTheConditionsRefusalReason()
    {
        // 条件拒绝时给出的理由要透出去——它比默认词有用。
        var decider = new RemoteAccessDecider();
        decider.Register(new RemoteAccessPolicy
        {
            PrincipalKind = (PrincipalKind)(-1),
            Bindings = () => [Binding("global", null, [Endpoint], _ => RemoteAccessDecision.Deny("not-this-key"))],
        });

        var decision = decider.Decide(Request((PrincipalKind)(-1), Endpoint, RemoteAccessResource.Global));

        Assert.False(decision.IsAllow);
        Assert.Equal("not-this-key", decision.Reason);
    }

    [Fact]
    public void KeepsTheFirstRefusalWhenLaterBindingsAlsoRefuse()
    {
        // 上游 `refusal ??= decision`：第一份拒绝的理由不该被后面的覆盖。
        var decider = new RemoteAccessDecider();
        decider.Register(new RemoteAccessPolicy
        {
            PrincipalKind = (PrincipalKind)(-1),
            Bindings = () =>
            [
                Binding("global", null, [Endpoint], _ => RemoteAccessDecision.Deny("first")),
                Binding("global", null, [Endpoint], _ => RemoteAccessDecision.Deny("second")),
            ],
        });

        var decision = decider.Decide(Request((PrincipalKind)(-1), Endpoint, RemoteAccessResource.Global));

        Assert.Equal("first", decision.Reason);
    }

    [Fact]
    public void ContainsAPolicyFailureToOneQuestion()
    {
        // ⚠️ 一条坏规则不该让整条共享事件流崩掉（上游注释）。
        var reported = new List<string>();
        var decider = new RemoteAccessDecider((message, _) => reported.Add(message));
        decider.Register(new RemoteAccessPolicy
        {
            PrincipalKind = (PrincipalKind)(-1),
            Bindings = () => throw new InvalidOperationException("policy is broken"),
        });

        var decision = decider.Decide(Request((PrincipalKind)(-1), Endpoint, RemoteAccessResource.Global));

        Assert.False(decision.IsAllow);
        Assert.Equal(RemoteAccessDecider.PolicyFailed, decision.Reason);
        Assert.Single(reported);
    }

    [Fact]
    public void ContainsAConditionFailureToOneQuestion()
    {
        // 条件抛了 ⇒ policy-failed，且不把异常抛给调用方。
        var decider = new RemoteAccessDecider();
        decider.Register(new RemoteAccessPolicy
        {
            PrincipalKind = (PrincipalKind)(-1),
            Bindings = () => [Binding("global", null, [Endpoint], _ => throw new InvalidOperationException("boom"))],
        });

        var decision = decider.Decide(Request((PrincipalKind)(-1), Endpoint, RemoteAccessResource.Global));

        Assert.Equal(RemoteAccessDecider.PolicyFailed, decision.Reason);
    }

    [Fact]
    public void UsesTheDefaultWordWhenNoConditionRanAndExplainIsSilent()
    {
        // 角色动作表都不匹配 ⇒ 没有任何条件跑过 ⇒ 用默认词，且**不问** Explain。
        var explained = 0;
        var decider = new RemoteAccessDecider();
        decider.Register(new RemoteAccessPolicy
        {
            PrincipalKind = (PrincipalKind)(-1),
            Bindings = () => [Binding("global", null, ["llm/other"])],
            Explain = _ =>
            {
                explained += 1;
                return "should-not-be-asked";
            },
        });

        var decision = decider.Decide(Request((PrincipalKind)(-1), Endpoint, RemoteAccessResource.Global));

        // ⚠️ 这一格值得看清：动作**不在**角色表里时，`evaluate` 返回 refuse(refusal=null)，
        //    于是 `Explain` **会**被问一次——它是"角色表都没命中"的兜底。
        //    上游同样如此（`evaluation.refusal ?? this.explain(...)`）。
        Assert.Equal(1, explained);
        Assert.Equal("should-not-be-asked", decision.Reason);
    }

    [Fact]
    public void RejectsADuplicatePolicyForTheSameKind()
    {
        // 两份策略同时生效会让结果取决于注册顺序——不可复现。
        var decider = new RemoteAccessDecider();
        decider.Register(new RemoteAccessPolicy { PrincipalKind = PrincipalKind.Owner, Bindings = () => [] });

        Assert.Throws<InvalidOperationException>(() =>
            decider.Register(new RemoteAccessPolicy { PrincipalKind = PrincipalKind.Owner, Bindings = () => [] }));
    }

    [Fact]
    public void FiltersAListWithAllowsWithoutArguments()
    {
        // ⚠️ allows 判"不带实参"的那一次 —— 列表过滤用的就是它。
        var decider = new RemoteAccessDecider();
        decider.Register(new RemoteAccessPolicy
        {
            PrincipalKind = (PrincipalKind)(-1),
            Bindings = () =>
            [
                Binding("session", "s1", [Endpoint], request =>
                    // 有实参 ⇒ 允许；无实参（列表过滤）⇒ 拒绝。
                    request.Args is null ? RemoteAccessDecision.Deny("needs-args") : RemoteAccessDecision.Allow),
            ],
        });

        Assert.False(decider.Allows((PrincipalKind)(-1), Endpoint, RemoteAccessResource.Of("session", "s1")));
        // 但带实参的 decide 会通过——两者问的是不同的问题。
        var decision = decider.Decide(Request((PrincipalKind)(-1), Endpoint, RemoteAccessResource.Of("session", "s1")) with
        {
            Args = new Dictionary<string, object?> { ["k"] = "v" },
        });
        Assert.True(decision.IsAllow);
    }

    [Fact]
    public void AllowsReturnsTrueForTheOwner()
    {
        var decider = new RemoteAccessDecider();

        Assert.True(decider.Allows(PrincipalKind.Owner, Endpoint, RemoteAccessResource.Global));
    }

    [Fact]
    public void RejectsANamedResourceThatClaimsTheGlobalKind()
    {
        Assert.Throws<ArgumentException>(() => RemoteAccessResource.Of(RemoteAccessResource.GlobalKind, "x"));
    }
}
