namespace Dsh.LaunchEnvironment.Tests;

using Dsh.Cordis;

/// <summary>
/// <see cref="LaunchEnvironmentSnapshot"/> 与 <see cref="LaunchEnvironment"/> 的行为测试
/// （上游 <c>packages/util/launch-environment/tests/launch-environment.spec.ts</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>上游 15 次执行全部对上：</b> <c>launchedThroughSsh</c> 的两张 <c>it.each</c>（6 ＋ 2 行）→
/// 两条 <c>[Theory]</c>；<c>createLaunchEnvironmentSnapshot</c> 的 5 条 → 5 个 <c>[Fact]</c>；
/// <c>launchEnvironmentOf</c> 的 2 条 → 2 个 <c>[Fact]</c>。
/// </para>
/// <para>
/// <b>另补 3 条自有，各补一个"上游判据碰不到、但改坏了不会有人红"的面：</b>
/// ① Windows 的名字折叠（上游那条靠运行平台分支，在 Windows 上只有一支是活的——本仓把它写成
/// "同一个变量名的两种大小写写在同一层里"，两支都有观测量）；② 同一层给两次时**整份替换**
/// （上游 <c>bySource.set</c>，合并与替换在"值都一样"的夹具下同形）；③ 服务键的字面量（`C219`）。
/// </para>
/// <para>
/// ⚠️ 有一条用例要改进程环境变量，所以整类进 <see cref="LaunchEnvironmentStateCollection"/>。
/// </para>
/// </remarks>
[Collection(LaunchEnvironmentStateCollection.Name)]
public sealed class LaunchEnvironmentTests
{
    /// <summary>三层各写一份同名变量，用来判"谁赢"与"报的是哪一层"。</summary>
    private static readonly LaunchEnvironmentSnapshot Layered = LaunchEnvironmentSnapshot.Create(
    [
        new LaunchEnvironmentLayer(
            LaunchEnvironmentSource.Process,
            Map(("SHARED", "from-process"), ("ONLY_PROCESS", "p"))),
        new LaunchEnvironmentLayer(
            LaunchEnvironmentSource.ProjectEnv,
            Map(("SHARED", "from-project"), ("ONLY_PROJECT", "j")),
            "/work/.env"),
        new LaunchEnvironmentLayer(
            LaunchEnvironmentSource.UserEnv,
            Map(("SHARED", "from-user"), ("ONLY_USER", "u")),
            "/home/.dsh/.env"),
    ]);

    /// <summary>服务键的字面量就是跨包契约（自有，见 <c>C219</c>）。</summary>
    /// <remarks>
    /// <b>这条判据只值一行字，但它挡的是一种没有症状的错。</b> 启动器用它 <c>provide</c>、
    /// 插件用它 <c>get</c>；键写歪一个字，两边都不报错，`launchEnvironmentOf` 永远走"宿主没给"
    /// 那条回落，于是所有开关读到的都是进程环境。字面量在这里是**规格**，不是实现细节。
    /// </remarks>
    [Fact]
    public void UsesTheUpstreamServiceKey()
    {
        Assert.Equal("launchEnvironment", LaunchEnvironment.ServiceKey);
    }

    /// <summary>SSH 标记只有进程层算数；文件层写的标记一律不算。</summary>
    /// <param name="name">标记名。</param>
    /// <param name="source">把它写进哪一层。</param>
    /// <remarks>
    /// <b>这条的判据是"从哪一层读"，不是"读到了什么"。</b> 三层写的是同一个值，
    /// 所以只有"按来源判"的实现会给出 5 假 1 真；按值判的实现要么全真要么全假。
    /// </remarks>
    [Theory]
    [InlineData("SSH_CONNECTION", LaunchEnvironmentSource.Process)]
    [InlineData("SSH_CONNECTION", LaunchEnvironmentSource.ProjectEnv)]
    [InlineData("SSH_CONNECTION", LaunchEnvironmentSource.UserEnv)]
    [InlineData("SSH_TTY", LaunchEnvironmentSource.Process)]
    [InlineData("SSH_TTY", LaunchEnvironmentSource.ProjectEnv)]
    [InlineData("SSH_TTY", LaunchEnvironmentSource.UserEnv)]
    public void ClassifiesSshMarkersOnlyFromTheProcessLayer(string name, LaunchEnvironmentSource source)
    {
        var snapshot = LaunchEnvironmentSnapshot.Create(
            [new LaunchEnvironmentLayer(source, Map((name, "ssh-marker")))]);

        Assert.Equal(source == LaunchEnvironmentSource.Process, LaunchEnvironment.LaunchedThroughSsh(snapshot));
    }

    /// <summary>缺席与空串都算"本地"——文件层里那些过期的标记不算数。</summary>
    /// <param name="emptyMarkers">进程层里放空串还是干脆不放。</param>
    /// <remarks>
    /// <b>"存在"不够，必须非空。</b> 有些工具把标记清成空串而不是删掉；把它读成"在 SSH 里"
    /// 会让一次本地运行被当成远端。判据同时钉住"文件层无效"，否则"只看非空"也照样绿。
    /// </remarks>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void KeepsAbsentOrEmptyInheritedMarkersLocal(bool emptyMarkers)
    {
        var process = emptyMarkers
            ? Map(("SSH_CONNECTION", ""), ("SSH_TTY", ""))
            : new Dictionary<string, string>(StringComparer.Ordinal);

        var snapshot = LaunchEnvironmentSnapshot.Create(
        [
            new LaunchEnvironmentLayer(LaunchEnvironmentSource.Process, process),
            new LaunchEnvironmentLayer(
                LaunchEnvironmentSource.ProjectEnv, Map(("SSH_CONNECTION", "stale-connection"))),
            new LaunchEnvironmentLayer(LaunchEnvironmentSource.UserEnv, Map(("SSH_TTY", "stale-tty"))),
        ]);

        Assert.False(LaunchEnvironment.LaunchedThroughSsh(snapshot));
    }

    /// <summary>跨层解析：最可信的赢，并报出它来自哪一层。</summary>
    [Fact]
    public void ResolvesAcrossEveryLayerMostTrustedFirstAndReportsTheWinningSource()
    {
        Assert.Equal(
            new LaunchEnvironmentEntry("from-process", LaunchEnvironmentSource.Process),
            Layered.Get("SHARED"));
        Assert.Equal(
            new LaunchEnvironmentEntry("j", LaunchEnvironmentSource.ProjectEnv, "/work/.env"),
            Layered.Get("ONLY_PROJECT"));
        Assert.Equal(
            new LaunchEnvironmentEntry("u", LaunchEnvironmentSource.UserEnv, "/home/.dsh/.env"),
            Layered.Get("ONLY_USER"));
        Assert.Null(Layered.Get("ABSENT"));
    }

    /// <summary>按层过滤，但不改它们之间的信任顺序。</summary>
    /// <remarks>
    /// <b>两半都要断。</b> 只断"没列的那层读不到"会让"按传入顺序取"的实现照样绿；
    /// 只断"重排不影响"会让"根本不过滤"的实现照样绿。
    /// </remarks>
    [Fact]
    public void FiltersLayersWithoutChangingTheirTrustOrder()
    {
        // 一个不该来自项目目录的路由字段：靠"不列它"排除，重排做不到。
        Assert.Null(Layered.GetFrom(
            "ONLY_PROJECT",
            [LaunchEnvironmentSource.Process, LaunchEnvironmentSource.UserEnv]));

        Assert.Equal(
            new LaunchEnvironmentEntry("from-process", LaunchEnvironmentSource.Process),
            Layered.GetFrom("SHARED", [LaunchEnvironmentSource.UserEnv, LaunchEnvironmentSource.Process]));

        Assert.Null(Layered.GetFrom("SHARED", []));
    }

    /// <summary>每一层都被复制过：之后改源字典改不动快照。</summary>
    /// <remarks>
    /// <b>改的是"加一个键"与"改一个值"两件事。</b> 只改值的话，即使快照共享同一个字典，
    /// 也该看到新值——那是红；但只判"后来加的那个键查不到"会放过"值被就地改掉"。
    /// </remarks>
    [Fact]
    public void CopiesEachLayerSoALaterMutationCannotChangeIt()
    {
        var values = Map(("KEY", "first"));
        var snapshot = LaunchEnvironmentSnapshot.Create(
            [new LaunchEnvironmentLayer(LaunchEnvironmentSource.Process, values)]);

        values["KEY"] = "second";
        values["LATE"] = "added";

        Assert.Equal(
            new LaunchEnvironmentEntry("first", LaunchEnvironmentSource.Process),
            snapshot.Get("KEY"));
        Assert.Null(snapshot.Get("LATE"));
    }

    /// <summary>空串是一个"有值"，它算不算有效由各自主人自己判。</summary>
    /// <remarks>
    /// <b>这一层不许替调用方做"空串就是没设"的判断。</b> 遥测开关、代理变量、SSH 标记对空串的
    /// 态度各不相同（前两个的判据就在这里分叉），在这一层统一成"没有"会让那三处的判据全部失真。
    /// </remarks>
    [Fact]
    public void KeepsAnEmptyValueAsAPresentValue()
    {
        var snapshot = LaunchEnvironmentSnapshot.Create(
            [new LaunchEnvironmentLayer(LaunchEnvironmentSource.Process, Map(("EMPTY", "")))]);

        Assert.Equal(new LaunchEnvironmentEntry("", LaunchEnvironmentSource.Process), snapshot.Get("EMPTY"));
    }

    /// <summary>构造顺序不影响解析：信任顺序是常量。</summary>
    [Fact]
    public void OrdersLookupsCanonicallyRegardlessOfConstructionOrder()
    {
        var reversed = LaunchEnvironmentSnapshot.Create(
        [
            new LaunchEnvironmentLayer(LaunchEnvironmentSource.UserEnv, Map(("K", "u")), "/u"),
            new LaunchEnvironmentLayer(LaunchEnvironmentSource.Process, Map(("K", "p"))),
        ]);

        Assert.Equal(new LaunchEnvironmentEntry("p", LaunchEnvironmentSource.Process), reversed.Get("K"));
    }

    /// <summary>启动器提供了快照就原样返回它（同一个实例，不是复制）。</summary>
    [Fact]
    public void ReturnsTheLauncherSnapshotWhenOneWasProvided()
    {
        var ctx = new Context();
        ctx.Provide(LaunchEnvironment.ServiceKey, Layered);

        Assert.Same(Layered, LaunchEnvironment.Of(ctx));
    }

    /// <summary>宿主没提供快照：退回"继承来的环境"这一层。</summary>
    /// <remarks>
    /// <b>退回的必须是进程环境，不是空快照。</b> 退回空快照时所有开关都读成"没设置"，
    /// 症状是"明明导出了变量却不生效"——而那种症状没有任何报错。
    /// </remarks>
    [Fact]
    public void FallsBackToTheInheritedEnvironmentAsTheOnlyLayer()
    {
        const string Name = "DSH_LAUNCH_ENV_SPEC_FALLBACK";
        Environment.SetEnvironmentVariable(Name, "ambient");
        try
        {
            var snapshot = LaunchEnvironment.Of(new Context());

            Assert.Equal(
                new LaunchEnvironmentEntry("ambient", LaunchEnvironmentSource.Process),
                snapshot.Get(Name));
        }
        finally
        {
            Environment.SetEnvironmentVariable(Name, null);
        }
    }

    /// <summary>Windows 上大小写折叠成同一个键，其它平台逐字（自有，上游靠平台分支只活一支）。</summary>
    /// <remarks>
    /// <b>同一层里写两种大小写，两支都有观测量。</b> Windows 折成一个键 ⇒ 后到的覆盖先到的；
    /// 其它平台是两个键 ⇒ 各查各的。§159 记过：这条在本机（Windows）只跑折叠那一支，
    /// POSIX 那一支是文档——**它在这里不是判据**，真要在 POSIX 上判得在那边跑一次。
    /// </remarks>
    [Fact]
    public void FoldsNamesOnWindowsAndKeepsThemExactElsewhere()
    {
        var snapshot = LaunchEnvironmentSnapshot.Create(
        [
            new LaunchEnvironmentLayer(
                LaunchEnvironmentSource.Process,
                Map(("PATH_MARKER", "upper"), ("path_marker", "lower"))),
        ]);

        Assert.Equal(OperatingSystem.IsWindows() ? "lower" : "upper", snapshot.Get("PATH_MARKER")?.Value);
        Assert.Equal("lower", snapshot.Get("path_marker")?.Value);
    }

    /// <summary>同一层给两次：后到的那整份替换前一份（自有，上游 <c>bySource.set</c>）。</summary>
    /// <remarks>
    /// <b>替换与合并在"两份值一样"的夹具下同形。</b> 所以这里让两份内容**不相交**：
    /// 替换 ⇒ 前一份的键查不到；合并 ⇒ 查得到。路径也跟着后者走，否则会报一个不存在的来源文件。
    /// </remarks>
    [Fact]
    public void ReplacesAWholeLayerWhenTheSameSourceIsGivenTwice()
    {
        var snapshot = LaunchEnvironmentSnapshot.Create(
        [
            new LaunchEnvironmentLayer(LaunchEnvironmentSource.Process, Map(("FIRST", "1")), "/first.env"),
            new LaunchEnvironmentLayer(LaunchEnvironmentSource.Process, Map(("SECOND", "2")), "/second.env"),
        ]);

        Assert.Null(snapshot.Get("FIRST"));
        Assert.Equal(
            new LaunchEnvironmentEntry("2", LaunchEnvironmentSource.Process, "/second.env"),
            snapshot.Get("SECOND"));
    }

    private static Dictionary<string, string> Map(params (string Name, string Value)[] values)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, value) in values) map[name] = value;
        return map;
    }
}

/// <summary>碰进程环境变量的测试类都进这一个集合（串行）。</summary>
/// <remarks>
/// <see cref="Environment.SetEnvironmentVariable(string, string?)"/> 是进程级状态：两个类并行时
/// 另一个会读到本类刚设的值。与 `Dsh.HomePaths.Tests` 的集合同一个理由。
/// </remarks>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class LaunchEnvironmentStateCollection
{
    /// <summary>集合名。</summary>
    public const string Name = "launch-environment-state";
}
