namespace Dsh.Tools.Tests;

using Dsh.Rpc;

/// <summary>
/// 手写 descriptor 与实现一致性的守卫判据（差异账 <c>N030</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 这组判据要证明的不是"守卫能通过"，而是"守卫能抓到错"。</b>
/// 一个只会返回空列表的守卫也能让"一致"的用例全绿，所以每条"应当报错"的判据
/// 都必须先确认它真的报了、而且报的是那个具体问题。
/// </para>
/// <para>
/// <b>⚠️ 最后一组判据钉的是"判据自己的边界"</b>——守卫**判不出**类型与 codec 是否匹配。
/// 这条不是遗漏，是 <c>N030</c> 里如实登记的残余风险。写出来是为了让后来的人
/// 不会误以为"守卫绿了就等于契约对了"。
/// </para>
/// </remarks>
public sealed class RemoteDescriptorGuardTests
{
    /// <summary>一个形状正确的样例服务。</summary>
    private sealed class WellFormedService
    {
        [RemoteMethod]
        public string Echo(string text, int count) => text + count;

        [RemoteMethod("renamed")]
        public string Original(string value) => value;

        [RemoteMethod]
        public IAsyncEnumerable<string> Watch(string topic, CancellationToken cancellationToken) =>
            Empty(topic, cancellationToken);

        private static async IAsyncEnumerable<string> Empty(
            string topic,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            _ = topic;
            await Task.CompletedTask;
            yield break;
        }
    }

    private static RemoteMethodDescriptor EchoDescriptor() => new()
    {
        Service = "sample",
        Method = "Echo",
        Parameters =
        [
            new RemoteParameterDescriptor { Name = "text" },
            new RemoteParameterDescriptor { Name = "count", Wire = "n" },
        ],
    };

    [Fact]
    public void AcceptsADescriptorThatMatchesTheImplementation()
    {
        var violations = RemoteDescriptorGuard.Check(typeof(WellFormedService), EchoDescriptor());

        Assert.Empty(violations);
    }

    [Fact]
    public void ReportsAMissingMethod()
    {
        var descriptor = EchoDescriptor() with { Method = "Missing" };

        var violation = Assert.Single(RemoteDescriptorGuard.Check(typeof(WellFormedService), descriptor));

        // 报的是"方法不存在"，不是一堆参数错位——校验顺序有意如此。
        Assert.Contains("no public instance method 'Missing'", violation.Problem, StringComparison.Ordinal);
    }

    [Fact]
    public void ReportsAParameterCountMismatch()
    {
        // 方法有两个参数，描述符只声明一个。
        var descriptor = EchoDescriptor() with
        {
            Parameters = [new RemoteParameterDescriptor { Name = "text" }],
        };

        var violation = Assert.Single(RemoteDescriptorGuard.Check(typeof(WellFormedService), descriptor));

        Assert.Contains("takes 2 parameter(s)", violation.Problem, StringComparison.Ordinal);
        Assert.Contains("declares 1 business", violation.Problem, StringComparison.Ordinal);
    }

    [Fact]
    public void ReportsAWrongParameterNameEvenWhenTheCountMatches()
    {
        // ⚠️ 这条是最容易发生的脱节：个数没变，但方法改了参数名、描述符没改。
        var descriptor = EchoDescriptor() with
        {
            Parameters =
            [
                new RemoteParameterDescriptor { Name = "text" },
                new RemoteParameterDescriptor { Name = "total" },   // 真名是 count
            ],
        };

        var violation = Assert.Single(RemoteDescriptorGuard.Check(typeof(WellFormedService), descriptor));

        Assert.Contains("parameter 1 is named 'count'", violation.Problem, StringComparison.Ordinal);
        Assert.Contains("but the descriptor calls it 'total'", violation.Problem, StringComparison.Ordinal);
    }

    [Fact]
    public void AcceptsAWireAliasWhileStillCheckingTheSourceName()
    {
        // Wire 可以不同，但 Name 必须是源码名——两者不是一回事。
        var ok = RemoteDescriptorGuard.Check(typeof(WellFormedService), EchoDescriptor());
        Assert.Empty(ok);

        var broken = EchoDescriptor() with
        {
            Parameters =
            [
                new RemoteParameterDescriptor { Name = "text" },
                new RemoteParameterDescriptor { Name = "n" },       // 把 wire 名当成了源码名
            ],
        };

        Assert.Single(RemoteDescriptorGuard.Check(typeof(WellFormedService), broken));
    }

    [Fact]
    public void TreatsImplementationAsTheMemberNameWhenItDiffers()
    {
        // exportName 与实现名不同的情形：Implementation 指向真方法。
        var descriptor = new RemoteMethodDescriptor
        {
            Service = "sample",
            Method = "renamed",
            Implementation = "Original",
            Parameters = [new RemoteParameterDescriptor { Name = "value" }],
        };

        Assert.Empty(RemoteDescriptorGuard.Check(typeof(WellFormedService), descriptor));
    }

    [Fact]
    public void AccountsForTheCancellationParameterSlot()
    {
        var descriptor = new RemoteMethodDescriptor
        {
            Service = "sample",
            Method = "Watch",
            IsStream = true,
            Parameters = [new RemoteParameterDescriptor { Name = "topic" }],
            HasCancellationParameter = true,
        };

        Assert.Empty(RemoteDescriptorGuard.Check(typeof(WellFormedService), descriptor));

        // 少算了取消位 ⇒ 个数对不上。
        var missing = descriptor with { HasCancellationParameter = false };
        Assert.Contains(
            "takes 2 parameter(s)",
            Assert.Single(RemoteDescriptorGuard.Check(typeof(WellFormedService), missing)).Problem,
            StringComparison.Ordinal);
    }

    [Fact]
    public void ReportsAMarkedMethodWithoutADescriptor()
    {
        // ⚠️ 最隐蔽的一种：方法声称要暴露，却没有调用契约 ⇒ 线上不可达，但开发者以为可达。
        var problems = RemoteDescriptorGuard.CheckType(typeof(WellFormedService), [EchoDescriptor()]);

        Assert.Contains(
            problems,
            problem => problem.Contains("WellFormedService.Watch carries [RemoteMethod] but has no descriptor", StringComparison.Ordinal));
        Assert.Contains(
            problems,
            problem => problem.Contains("WellFormedService.Original carries [RemoteMethod]", StringComparison.Ordinal));
    }

    [Fact]
    public void ReportsADescriptorForAnUnmarkedMethod()
    {
        var stray = new RemoteMethodDescriptor
        {
            Service = "sample",
            Method = "Echo",
            Parameters =
            [
                new RemoteParameterDescriptor { Name = "text" },
                new RemoteParameterDescriptor { Name = "count" },
            ],
        };

        var problems = RemoteDescriptorGuard.CheckType(typeof(WellFormedService), [stray]);

        // Echo 有标注，所以不该报"没有标注"；报的应该是那两个没描述符的方法。
        Assert.DoesNotContain(problems, problem => problem.Contains("Echo has a descriptor but", StringComparison.Ordinal));
        Assert.Contains(problems, problem => problem.Contains("Watch carries [RemoteMethod]", StringComparison.Ordinal));
    }


    [Fact]
    public void ReportsADescriptorWhoseMethodIsNotMarked()
    {
        // ⚠️ 这条才是反向扫描的判决点：描述符指向一个**没有** [RemoteMethod] 的方法。
        //    多出现在方法改名之后——描述符还指着旧名字，而旧方法已经不再标注。
        var stray = new RemoteMethodDescriptor
        {
            Service = "sample",
            Method = "RenamedAway",       // 既不存在、也没标注
            Parameters = [],
        };

        var problems = RemoteDescriptorGuard.CheckType(typeof(WellFormedService), [stray]);

        // 先报「方法不存在」；反向扫描不会再叠加一条（方法根本不在表里）。
        Assert.Contains(
            problems,
            problem => problem.Contains("no public instance method 'RenamedAway'", StringComparison.Ordinal));
    }

    [Fact]
    public void ReportsADescriptorForAMethodThatExistsButIsUnmarked()
    {
        // 方法确实存在、但没标注 —— 反向扫描的判决点在这里。
        var stray = new RemoteMethodDescriptor
        {
            Service = "sample",
            Method = "NotMarked",
            Parameters = [new RemoteParameterDescriptor { Name = "value" }],
        };

        var problems = RemoteDescriptorGuard.CheckType(typeof(PartiallyMarkedService), [stray]);

        Assert.Contains(
            problems,
            problem => problem.Contains("NotMarked is not marked [RemoteMethod]", StringComparison.Ordinal));
    }

    /// <summary>一个方法有标注、另一个同名族方法没有——用于反向扫描判据。</summary>
    private sealed class PartiallyMarkedService
    {
        [RemoteMethod]
        public string Marked(string value) => value;

        public string NotMarked(string value) => value;
    }


    [Fact]
    public void ReportsAMisnamedTrailingCancellationParameter()
    {
        // ⚠️ 取消位在末尾，但那个参数既不叫 signal 也不叫 cancellationToken。
        //    上游把这一位记成 `parameter: 'signal'`，本仓允许两种合法名，
        //    其余名字一律报——否则调用方会以为那个参数是业务参数。
        var descriptor = new RemoteMethodDescriptor
        {
            Service = "sample",
            Method = "Watch",
            IsStream = true,
            Parameters = [new RemoteParameterDescriptor { Name = "topic" }],
            HasCancellationParameter = true,
        };

        var violation = Assert.Single(RemoteDescriptorGuard.Check(typeof(OddlyNamedSignalService), descriptor));

        Assert.Contains("cancellation parameter of 'Watch' is named 'stop'", violation.Problem, StringComparison.Ordinal);
    }

    /// <summary>末尾参数是取消语义，但名字不在允许的两种之内。</summary>
    private sealed class OddlyNamedSignalService
    {
        [RemoteMethod]
        public IAsyncEnumerable<string> Watch(string topic, CancellationToken stop) =>
            EmptyWatch(topic, stop);

        private static async IAsyncEnumerable<string> EmptyWatch(
            string topic,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken stop)
        {
            _ = topic;
            await Task.CompletedTask;
            yield break;
        }
    }

    // ── 判据自己的边界（如实登记，不是遗漏）────────────────────────────────

    [Fact]
    public void CannotDetectATypeCodecMismatch()
    {
        // ⚠️ 方法第二个参数是 int，描述符说成什么都行——守卫判不出。
        //    这是 N030 里明确登记的残余风险：类型与 codec 的对应关系是另一层语义。
        var descriptor = EchoDescriptor() with
        {
            Parameters =
            [
                new RemoteParameterDescriptor { Name = "text", Wire = "text" },
                new RemoteParameterDescriptor { Name = "count", Wire = "count" },
            ],
        };

        // 名字、个数、顺序全对 ⇒ 守卫通过。但"count 应该是 int 还是 string"它不知道。
        Assert.Empty(RemoteDescriptorGuard.Check(typeof(WellFormedService), descriptor));
    }
}
