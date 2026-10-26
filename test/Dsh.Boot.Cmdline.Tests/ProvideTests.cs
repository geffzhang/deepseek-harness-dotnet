namespace Dsh.Boot.Cmdline.Tests;

using Dsh.Cordis;

/// <summary><see cref="Cmdline.Provide"/>：三个事实怎么落到服务上，快照凭什么算快照。</summary>
/// <remarks>
/// <b>"快照"这条是唯一会静默坏掉的：</b>传引用照样能跑，所有用例都绿——
/// 直到某天宿主在 <c>Provide</c> 之后复用了那个 <c>List</c>（加载配置时拼参数是最常见的写法），
/// 于是应用读到的命令行变成了别人的。所以断言必须落在"改完之后读到的值"上，
/// 不能落在"提供时值是对的"上。
/// </remarks>
[Collection(CmdlineInternalsCollection.Name)]
public sealed class ProvideTests : CmdlineTestBase
{
    [Fact]
    public void TheSnapshotIgnoresALaterMutationOfTheHostsList()
    {
        var ctx = new Context();
        var args = new List<string> { "--resume", "abc" };
        Cmdline.Provide(ctx, Host(args));

        args.Add("--tampered");
        args[0] = "--rewritten";

        var snapshot = ctx.Get<ICmdlineArgs>(CmdlineServices.Args, strict: false);
        Assert.NotNull(snapshot);
        Assert.Equal(["--resume", "abc"], snapshot.Get());
    }

    [Fact]
    public void TheSnapshotCannotBeMutatedThroughACast()
    {
        var ctx = new Context();
        Cmdline.Provide(ctx, Host(["--resume", "abc"]));
        var snapshot = ctx.Get<ICmdlineArgs>(CmdlineServices.Args, strict: false);
        Assert.NotNull(snapshot);

        var view = snapshot.Get();

        // 数组即使包成 IReadOnlyList 也能被转型回去改——所以快照不能是数组。
        Assert.False(view is string[], "the snapshot must not be a bare array");
        Assert.Throws<NotSupportedException>(() => ((IList<string>)view).Add("--tampered"));
    }

    [Fact]
    public void TheExitRequestIsAlwaysProvided()
    {
        var ctx = new Context();
        Cmdline.Provide(ctx, Host([]));

        var exit = ctx.Get<AppExit>(CmdlineServices.Exit, strict: false);

        Assert.NotNull(exit);
        exit(7);
        Assert.Equal([7], Exits);
    }

    [Fact]
    public void ReadinessIsProvidedWhenTheHostSuppliesIt()
    {
        // 不对称是上游的：没有命令行参数的嵌入宿主提供空列表（那仍是一条命令行），
        // 但没有 stdio 应用就没有"就绪"，于是那个服务根本不提供。
        //
        // ⚠️ **"没提供"这半边在这里断言不了**：本仓没有"服务是否已登记"的查询，
        // 而 `provide(name, null)` 与"不提供"从 Get 读出来是同一个 null。
        // 它真正的后果是 `ExitOnStdinEnd` 直接报错——那条由
        // `ExitOnStdinEndTests.FailsLoudWithoutStartupReadiness` 判，不在这里重复一句假的断言。
        var ctx = new Context();
        var hostReady = new ImmediateReady();
        Cmdline.Provide(ctx, Host([], hostReady));

        // 判据是**同一个实例**，不是"有个非空值"：换成一个包装/副本会让启动器的
        // 提交语义与应用的观察分家（后者永远看不到前者那次提交）。
        Assert.Same(hostReady, ctx.Get<IAppReady>(CmdlineServices.Ready, strict: false));
    }

    [Fact]
    public void TheEmptyInvocationStillYieldsAnEmptySnapshot()
    {
        var ctx = new Context();
        Cmdline.Provide(ctx, Host([]));

        var snapshot = ctx.Get<ICmdlineArgs>(CmdlineServices.Args, strict: false);

        Assert.NotNull(snapshot);
        Assert.Empty(snapshot.Get());
    }
}
