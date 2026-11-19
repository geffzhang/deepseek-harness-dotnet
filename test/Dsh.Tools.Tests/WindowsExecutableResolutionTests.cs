namespace Dsh.Tools.Tests;

/// <summary>
/// Windows 可执行文件解析（上游 <c>packages/subprocess/subprocess-local/src/runner-launch.ts</c>
/// 的 <c>resolveWindowsExecutable</c>／<c>windowsPathDirectories</c>／<c>windowsFileNameStart</c>／
/// <c>windowsSearchPathJoin</c>／<c>windowsExecutableNames</c>／<c>windowsEnvironmentValue</c>；
/// 判据 <c>tests/spawn-runner.spec.ts</c> 的
/// <c>resolves Windows executables with target-cwd and PATH search semantics</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 判据来源是那一条 <c>it</c>，但只取它的<strong>纯逻辑前大半</strong>。</b>
/// 上游那条 <c>it</c> 后半段用 <c>mkdtempSync</c> 造真文件／真目录／悬空符号链接，测的是默认
/// <c>executableCandidateExists</c>（真 <c>stat</c>／<c>lstat</c>）。那一段依赖真文件系统与
/// POSIX 符号链接权限，**本片不声明它的后果**，如实留后。
/// </para>
/// <para>
/// <b>⚠️ 注入缝是生产签名自带的。</b> 上游把 <c>exists</c> 写在参数表里、注释明说
/// 「injectable non-directory candidate probe used by tests」；本仓照搬成
/// <see cref="Func{T,TResult}"/> 参数。于是这些判据零进程、零文件系统、零平台依赖——
/// 在 Linux 主机上也能逐条跑完全部 Windows 路径场景。
/// </para>
/// <para>
/// <b>⚠️ 最强的一条判据是「探测序列逐位相等」。</b> 上游把每次 <c>exists</c> 的入参
/// <c>probed</c> 记下来并 <c>toEqual</c> 整个数组——它钉的不是「最终找到了哪个」，
/// 而是**先试了什么、后试了什么**。只断言最终结果的话，搜索顺序错了也照样绿。
/// </para>
/// </remarks>
public sealed class WindowsExecutableResolutionTests
{
    private static readonly IReadOnlyDictionary<string, string?> NoEnvironment =
        new Dictionary<string, string?>(StringComparer.Ordinal);

    /// <summary>把候选收集起来只是为了断言「探过哪些」，返回值恒 <see langword="false"/>。</summary>
    private static Func<string, bool> Probe(List<string> probed, Func<string, bool> decide)
    {
        return candidate =>
        {
            probed.Add(candidate);
            return decide(candidate);
        };
    }

    /// <summary>
    /// 一比一：<c>resolves Windows executables with target-cwd and PATH search semantics</c>
    /// 的**探测序列**那一段。
    /// </summary>
    /// <remarks>
    /// 这一段是整条判据最有力的部分：<c>Path</c>（小写 z）要能认出来、<c>"C:\semi;colon"</c>
    /// 要算一个目录、<c>relative</c> 要相对 target cwd 而非 runner cwd。
    /// </remarks>
    [Fact]
    public void ProbesTheCurrentDirectoryThenEachPathEntryInOrder()
    {
        var probed = new List<string>();
        var exists = Probe(probed, candidate => candidate == @"C:\tools\git\bin\bash.exe");

        var resolved = WindowsExecutableResolution.Resolve(
            "bash",
            @"C:\target",
            new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["Path"] = @"relative;""C:\semi;colon"";""C:\tools\git\bin"";C:\later",
            },
            exists);

        Assert.Equal(@"C:\tools\git\bin\bash.exe", resolved);

        Assert.Equal(
            [
                @"C:\target\bash.com",
                @"C:\target\bash.exe",
                @"C:\target\relative\bash.com",
                @"C:\target\relative\bash.exe",
                @"C:\semi;colon\bash.com",
                @"C:\semi;colon\bash.exe",
                @"C:\tools\git\bin\bash.com",
                @"C:\tools\git\bin\bash.exe",
            ],
            probed);
    }

    /// <summary>一比一：命令里带路径时**只探那一个目录**，不走 PATH。</summary>
    [Fact]
    public void ACommandWithAPathSkipsThePathSearch()
    {
        var probed = new List<string>();

        var resolved = WindowsExecutableResolution.Resolve(
            @"local.exe",
            @"C:\target",
            NoEnvironment,
            Probe(probed, candidate => candidate == @"C:\target\local.exe"));

        Assert.Equal(@"C:\target\local.exe", resolved);
        Assert.Equal([@"C:\target\local.exe"], probed);
    }

    /// <summary>
    /// 一比一：<c>NoDefaultCurrentDirectoryInExePath</c> 在场时**不探当前目录**。
    /// </summary>
    /// <remarks>
    /// <b>⚠️ 必须断言探测序列，不能只断言最终结果。</b> 首轮判据只判「解析到 <c>C:\bin\tool.com</c>」——
    /// 变异「总搜当前目录」实测 GREEN：多探的那两轮当前目录候选都不命中，最终结果照样正确。
    /// 上游那条判据从不断言"找到就够"，它断的是**探过哪些**。这里照这个纪律补
    /// <c>probed</c>——策略变量在场时序列里**一个当前目录候选都不该有**。
    /// </remarks>
    [Fact]
    public void TheCurrentDirectoryIsSkippedWhenThePolicyVariableIsPresent()
    {
        var probed = new List<string>();
        var resolved = WindowsExecutableResolution.Resolve(
            "tool",
            @"C:\target",
            new Dictionary<string, string?>(StringComparer.Ordinal) { [@"PATH"] = @"C:\bin" },
            Probe(probed, candidate => candidate == @"C:\bin\tool.com"),
            new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["NoDefaultCurrentDirectoryInExePath"] = "1",
            });

        Assert.Equal(@"C:\bin\tool.com", resolved);
        Assert.Equal([@"C:\bin\tool.com"], probed);
    }

    /// <summary>一比一：<c>D:relative</c> 这种盘符相对 PATH 项原样挂 <c>.exe</c>。</summary>
    [Fact]
    public void ADriveRelativePathEntryStaysDriveRelativeOnAnotherDrive()
    {
        var resolved = WindowsExecutableResolution.Resolve(
            "tool",
            @"C:\target",
            new Dictionary<string, string?>(StringComparer.Ordinal) { [@"PATH"] = @"D:relative" },
            candidate => candidate == @"D:relative\tool.exe");

        Assert.Equal(@"D:relative\tool.exe", resolved);
    }

    /// <summary>一比一：<c>tool.</c> 的候选是 <c>tool.com</c>／<c>tool.exe</c>，不是 <c>tool..com</c>。</summary>
    [Fact]
    public void ATrailingDotDoesNotDoubleTheSeparator()
    {
        var probed = new List<string>();

        var resolved = WindowsExecutableResolution.Resolve(
            "tool.",
            @"C:\target",
            NoEnvironment,
            Probe(probed, candidate => candidate == @"C:\target\tool.exe"));

        Assert.Equal(@"C:\target\tool.exe", resolved);
        Assert.Equal([@"C:\target\tool.com", @"C:\target\tool.exe"], probed);
    }

    /// <summary>一比一：<c>.\missing</c> 探不到就是 <see langword="null"/>。</summary>
    [Fact]
    public void AnUnresolvableRelativeCommandYieldsNull()
    {
        var resolved = WindowsExecutableResolution.Resolve(
            @".\missing",
            @"C:\target",
            NoEnvironment,
            _ => false);

        Assert.Null(resolved);
    }

    /// <summary>一比一：<c>;;C:\bin</c> 里的空段被跳过。</summary>
    /// <remarks>
    /// <b>⚠️ 必须断言探测序列。</b> 空段若被保留，<c>SearchPathJoin("", …)</c> 与"当前目录"那个根
    /// 拼出同一个候选，于是序列里会**多出两轮** <c>C:\target\tool.*</c>。首轮判据只判最终结果，
    /// 变异实测 GREEN——多探的候选不命中，结果照样对。
    /// </remarks>
    [Fact]
    public void EmptyPathSegmentsAreSkipped()
    {
        var probed = new List<string>();
        var resolved = WindowsExecutableResolution.Resolve(
            "tool",
            @"C:\target",
            new Dictionary<string, string?>(StringComparer.Ordinal) { [@"PATH"] = @";;C:\bin" },
            Probe(probed, candidate => candidate == @"C:\bin\tool.exe"));

        Assert.Equal(@"C:\bin\tool.exe", resolved);
        // 当前目录一轮 ＋ C:\bin 一轮；空段一个都不占。
        Assert.Equal(
            [
                @"C:\target\tool.com",
                @"C:\target\tool.exe",
                @"C:\bin\tool.com",
                @"C:\bin\tool.exe",
            ],
            probed);
    }

    /// <summary>一比一：<c>"";C:\bin</c> 里的空引号段同样被跳过。</summary>
    [Fact]
    public void AnEmptyQuotedSegmentIsSkipped()
    {
        var probed = new List<string>();
        var resolved = WindowsExecutableResolution.Resolve(
            "tool",
            @"C:\target",
            new Dictionary<string, string?>(StringComparer.Ordinal) { [@"PATH"] = @""""";C:\bin" },
            Probe(probed, candidate => candidate == @"C:\bin\tool.exe"));

        Assert.Equal(@"C:\bin\tool.exe", resolved);
        Assert.Equal(
            [
                @"C:\target\tool.com",
                @"C:\target\tool.exe",
                @"C:\bin\tool.com",
                @"C:\bin\tool.exe",
            ],
            probed);
    }

    /// <summary>一比一：未闭合引号吃到串尾，成为一个相对 cwd 的目录。</summary>
    [Fact]
    public void AnUnterminatedQuoteIsTreatedAsOneDirectory()
    {
        var resolved = WindowsExecutableResolution.Resolve(
            "tool",
            @"C:\target",
            new Dictionary<string, string?>(StringComparer.Ordinal) { [@"PATH"] = @"""unterminated" },
            candidate => candidate == @"C:\target\unterminated\tool.exe");

        Assert.Equal(@"C:\target\unterminated\tool.exe", resolved);
    }

    /// <summary>一比一：UNC 路径自带完整根，不挂 cwd。</summary>
    [Fact]
    public void UncPathsCarryTheirOwnRoot()
    {
        var resolved = WindowsExecutableResolution.Resolve(
            @"\\server\share\tool",
            @"C:\target",
            NoEnvironment,
            candidate => candidate == @"\\server\share\tool.exe");

        Assert.Equal(@"\\server\share\tool.exe", resolved);
    }

    /// <summary>一比一：<c>\tools\tool</c> 挂到当前盘的根。</summary>
    [Fact]
    public void RootRelativePathsTakeTheCurrentDrive()
    {
        var resolved = WindowsExecutableResolution.Resolve(
            @"\tools\tool",
            @"C:\target",
            NoEnvironment,
            candidate => candidate == @"C:\tools\tool.exe");

        Assert.Equal(@"C:\tools\tool.exe", resolved);
    }

    /// <summary>一比一：<c>C:tools\tool</c> 同盘时相对 target cwd。</summary>
    /// <remarks>
    /// <b>⚠️ 还要覆盖 <c>C:tool</c> 这种「盘符后直接跟文件名」的形状。</b>
    /// 只有它才让「文件名起始点认冒号」这条判据显形：<c>C:tools\tool</c> 里 <c>\</c> 已经先截断，
    /// 认不认冒号结果一样（实测：两种写法 <c>FileNameStart</c> 都给 8）。
    /// </remarks>
    [Fact]
    public void ADriveRelativeCommandResolvesAgainstTheMatchingCwdDrive()
    {
        var resolved = WindowsExecutableResolution.Resolve(
            @"C:tools\tool",
            @"C:\target",
            NoEnvironment,
            candidate => candidate == @"C:\target\tools\tool.exe");

        Assert.Equal(@"C:\target\tools\tool.exe", resolved);

        // 盘符后直接跟文件名：目录部分是 `C:`、文件名是 `tool`。
        // 不认冒号的话文件名会被算成整串 `C:tool`，那个候选谁也打不开。
        var probed = new List<string>();
        var bare = WindowsExecutableResolution.Resolve(
            @"C:tool",
            @"C:\target",
            NoEnvironment,
            Probe(probed, candidate => candidate == @"C:\target\tool.exe"));

        Assert.Equal(@"C:\target\tool.exe", bare);
        Assert.Equal([@"C:\target\tool.com", @"C:\target\tool.exe"], probed);
    }

    /// <summary>
    /// 一比一：<c>missing</c>／<c>missing.cmd</c> 在关闭当前目录搜索、且 PATH 为空时都解析不到，
    /// 而且**一次探测都不发生**。
    /// </summary>
    /// <remarks>
    /// <b>⚠️ 「解析不到」有两层，两层都要钉。</b>
    /// </remarks>
    /// <list type="number">
    /// <item><description>
    /// <b>策略变量在场 ＋ PATH 为空 ⇒ 根列表为空 ⇒ 零探测。</b> 这不是"探了但没找到"，
    /// 是"根本没有地方可探"。首轮判据只判返回 <see langword="null"/>，两种情况都满足，
    /// 于是「总搜当前目录」那个变异漏过去了（实测 GREEN）。
    /// </description></item>
    /// <item><description>
    /// <b>要观察「带扩展名先试原名」，必须让根列表非空。</b> 所以第二段把策略变量撤掉，
    /// 让当前目录成为唯一的根，再逐位钉住两种名字形态的探测序列。
    /// </description></item>
    /// </list>
    [Fact]
    public void APathlessMissYieldsNullForBothNameShapes()
    {
        var noSearch = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["NoDefaultCurrentDirectoryInExePath"] = "1",
        };

        // 第一层：策略变量在场 + 空 PATH ⇒ 一个根都没有 ⇒ 零探测。
        var probedNone = new List<string>();
        Assert.Null(WindowsExecutableResolution.Resolve(
            "missing", @"C:\target", NoEnvironment, Probe(probedNone, _ => false), noSearch));
        Assert.Empty(probedNone);

        // 第二层：撤掉策略变量，当前目录就是唯一的根，于是能看见两种名字形态的候选序列。
        var probedPlain = new List<string>();
        Assert.Null(WindowsExecutableResolution.Resolve(
            "missing", @"C:\target", NoEnvironment, Probe(probedPlain, _ => false)));
        Assert.Equal([@"C:\target\missing.com", @"C:\target\missing.exe"], probedPlain);

        var probedExtension = new List<string>();
        Assert.Null(WindowsExecutableResolution.Resolve(
            "missing.cmd", @"C:\target", NoEnvironment, Probe(probedExtension, _ => false)));
        // 带扩展名 ⇒ **先试原名**，再试 .com／.exe。
        Assert.Equal(
            [
                @"C:\target\missing.cmd",
                @"C:\target\missing.cmd.com",
                @"C:\target\missing.cmd.exe",
            ],
            probedExtension);
    }

    /// <summary>
    /// 补判据：环境变量查找按 <b>键排序后</b> 取第一个大小写不敏感匹配。
    /// </summary>
    /// <remarks>
    /// <b>上游用 <c>Object.keys(env).sort()</c>，排序是契约。</b> 同一个变量出现多个大小写变体时
    /// （<c>Path</c>／<c>PATH</c>／<c>path</c>），取字典序第一个。不排序会让结果依赖字典的枚举顺序——
    /// 而 <see cref="Dictionary{TKey,TValue}"/> 的枚举顺序在 .NET 里没有承诺。
    /// </remarks>
    [Fact]
    public void EnvironmentLookupTakesTheLowestOrdinalCandidateAmongCasingVariants()
    {
        // `PATH` (0x50) < `Path` (0x50,0x61…) < `path` (0x70)：字典序第一个是 `PATH`。
        var environment = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["path"] = "from-lower",
            ["Path"] = "from-mixed",
            ["PATH"] = "from-upper",
        };

        Assert.Equal(
            "from-upper",
            WindowsExecutableResolution.EnvironmentValue(environment, "PATH"));
    }

    /// <summary>
    /// 补判据：环境变量存在但值为 <see langword="null"/> 时，<b>查找本身</b>返回
    /// <see langword="null"/>，但 PATH 的两级回退**仍然继续**。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 首轮判据写错、实现对（实测拿到的）。</b> 我最初断言「显式 <c>PATH = null</c> 会命中并
    /// 停止回退，于是只剩当前目录一个根」——实测红，实际探测序列里后面还有 runner 的 PATH。
    /// 回去读上游：
    /// </para>
    /// <code>
    /// const path = windowsEnvironmentValue(env, 'PATH')
    ///   ?? windowsEnvironmentValue(currentEnv, 'PATH') ?? ''
    /// </code>
    /// <para>
    /// <c>windowsEnvironmentValue</c> 在**找到键**时返回 <c>env[key]</c>（值可能是 <c>undefined</c>），
    /// 而 <c>??</c> 对 <c>undefined</c> 是**继续回退**。所以上游语义是：
    /// 「值为 null/undefined」与「键不存在」在**查找**上可区分（前者仍返回 undefined），
    /// 但在**回退链**上二者后果相同——都会落到下一级。
    /// </para>
    /// <para>
    /// 本仓实现与上游一致（返回 <c>null</c> 时调用方的 <c>??</c> 继续回退），是判据写错了。
    /// 这条现在钉的是真实语义：探测序列里**当前目录之后接着 runner 的 PATH**。
    /// </para>
    /// </remarks>
    [Fact]
    public void ANullValuedVariableStillFallsThroughOnThePathChain()
    {
        var withNull = new Dictionary<string, string?>(StringComparer.Ordinal) { ["PATH"] = null };
        var withoutPath = new Dictionary<string, string?>(StringComparer.Ordinal);

        // 查找层面：两者都返回 null（"值缺席"与"键缺席"在返回值上不可分）。
        Assert.Null(WindowsExecutableResolution.EnvironmentValue(withNull, "PATH"));
        Assert.Null(WindowsExecutableResolution.EnvironmentValue(withoutPath, "PATH"));

        // 后果层面：`??` 继续回退，所以探测序列里当前目录之后**还有** runner 的 PATH。
        var probed = new List<string>();
        WindowsExecutableResolution.Resolve(
            "tool",
            @"C:\target",
            withNull,
            Probe(probed, _ => false),
            new Dictionary<string, string?>(StringComparer.Ordinal) { ["PATH"] = @"C:\runner\bin" });

        Assert.Equal(
            [
                @"C:\target\tool.com",
                @"C:\target\tool.exe",
                @"C:\runner\bin\tool.com",
                @"C:\runner\bin\tool.exe",
            ],
            probed);
    }
}
