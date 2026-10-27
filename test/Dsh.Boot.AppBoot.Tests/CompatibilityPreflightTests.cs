namespace Dsh.Boot.AppBoot.Tests;

using Dsh.Config;
using Dsh.Cosmokit;
using Dsh.Loader;

/// <summary>
/// <see cref="CompatibilityPreflight"/> 的准入判据（上游 <c>compatibility-preflight.spec.ts</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>这里只判"准入"这一层，不判"装出来的效果"。</b> 上游那份用例有 28 次执行，其中 15 次
/// 走的是**真启动**（<c>boot(...)</c> → 真 Loader → 真 <c>import</c> 一个 <c>.mjs</c>），
/// 断言的是"那个模块的 import 有没有发生"。本仓还没有 <c>boot</c>（§151 的计划里排在准入之后），
/// 那 15 次今天跑不了；能跑的是那个 <c>describe('manifest resolution')</c> 块的 13 次里的 12 次，
/// 加上上游没写、但这一层必须有的形状判据。
/// </para>
/// <para>
/// <b>判据都落在"这一行被写成什么样"上，不落在"日志里出现了某某"。</b> 只有两条例外，
/// 而那两条要的恰恰是"用户看到的那一行"：标签（<c>row "x"</c> 还是模块名）与整行语法，
/// 那两个是给人读的，只能逐字钉。
/// </para>
/// </remarks>
public sealed class CompatibilityPreflightTests : TempRoots
{
    /// <summary>夹具用的 dsh 运行时版本（要是一个能过 <c>SemVer</c> 的规范版本）。</summary>
    private const string Runtime = "1.2.3";

    /// <summary>一条"只要跑起来就会丢掉它"的 peer 声明（上游夹具同款）。</summary>
    private const string UnmetPeer = "^9.0.0";

    [Fact]
    public void DeniesARowWhosePeerRequirementIsUnmet()
    {
        var dir = NewRoot();
        WritePlugin(dir, "denied-plugin", peer: UnmetPeer);

        var written = new List<string>();
        var rows = Preflight(dir, [Row("row", "denied-plugin")], written);

        Assert.True(rows[0].Disabled is true, "the incompatible row must be disabled before it is imported");
        Assert.Contains("Plugin denied-plugin@1.0.0 is incompatible with dsh " + Runtime, string.Join("\n", written));
    }

    [Fact]
    public void AdmitsARowWhosePeerRequirementIsMet()
    {
        var dir = NewRoot();
        WritePlugin(dir, "allowed-plugin", peer: ">=1.0.0");

        var written = new List<string>();
        var rows = Preflight(dir, [Row("row", "allowed-plugin")], written);

        Assert.True(rows[0].Disabled is null, "a compatible row must not gain a disabled flag");
        Assert.Empty(written);
    }

    /// <summary>
    /// 判不了的一行**留给装载器**，不拒收。
    /// </summary>
    /// <remarks>
    /// 这条是整份文件最要紧的方向：把"我判不了"当成"我判它不行"，
    /// 会让一个拼错的模块名伪装成一次兼容性拒收——用户于是去升级一个根本没装上的插件。
    /// 三个探针各挡一句：路径形状但不在任何包里、Node 的带协议说明符、裸包名但没装。
    /// </remarks>
    [Fact]
    public void LeavesARowWithNoResolvableManifestToTheLoader()
    {
        var dir = NewRoot();
        File.WriteAllText(Path.Join(dir, "standalone.mjs"), "export function apply() { }\n");

        var written = new List<string>();
        var rows = Preflight(
            dir,
            [Row("outside", "./standalone.mjs"), Row("builtin", "node:fs"), Row("missing", "missing-package")],
            written);

        Assert.True(rows.All(row => row.Disabled is null), "no row here has a manifest, so none may be denied");
        Assert.Empty(written);
    }

    /// <summary>豁免是"精确的 name@version ＋ 精确的运行时"，两种对不上都不生效。</summary>
    [Fact]
    public void GrantsOnlyTheExactVersionOnTheRunningRuntime()
    {
        var granted = NewRoot();
        WritePlugin(granted, "denied-plugin", peer: UnmetPeer);
        Grant(granted, "denied-plugin@1.0.0", Runtime);
        Assert.True(Preflight(granted, [Row("row", "denied-plugin")], [])[0].Disabled is null,
            "an exact-name, exact-version, exact-runtime grant must admit the row");

        var otherVersion = NewRoot();
        WritePlugin(otherVersion, "denied-plugin", version: "2.0.0", peer: UnmetPeer);
        Grant(otherVersion, "denied-plugin@1.0.0", Runtime);
        Assert.True(Preflight(otherVersion, [Row("row", "denied-plugin")], [])[0].Disabled is true,
            "the grant names 1.0.0, so it must not admit 2.0.0");

        var otherRuntime = NewRoot();
        WritePlugin(otherRuntime, "denied-plugin", peer: UnmetPeer);
        Grant(otherRuntime, "denied-plugin@1.0.0", "9.9.9");
        Assert.True(Preflight(otherRuntime, [Row("row", "denied-plugin")], [])[0].Disabled is true,
            "the grant names 9.9.9, so it must not admit the running 1.2.3");
    }

    /// <summary>权限文件读不动时：一条都不授权，但 profile 照样要能起来。</summary>
    [Fact]
    public void StartsWithNoExemptionsAndAWarningWhenThePermissionFileIsUnparsable()
    {
        var dir = NewRoot();
        WritePlugin(dir, "denied-plugin", peer: UnmetPeer);
        File.WriteAllText(Path.Join(dir, ProfileCompatibility.FileName), "{ not json");

        var written = new List<string>();
        var rows = Preflight(dir, [Row("row", "denied-plugin")], written);

        Assert.True(rows[0].Disabled is true, "a damaged permission file authorizes nothing");
        Assert.Contains("is not valid JSON", string.Join("\n", written));
        Assert.Contains("is incompatible with dsh", string.Join("\n", written));
    }

    /// <summary>
    /// 标签要么是 <c>row "id"</c>、要么是模块名。
    /// </summary>
    /// <remarks>
    /// <b>这一条逐字钉住整行</b>，因为它是给人读的：预设声明常常不带 id（装载器的类型要求带，
    /// 但预设是另一套写入方），那时只能拿模块名当标签。两行都必须能一眼认出是哪一行。
    /// </remarks>
    [Fact]
    public void LabelsADeniedRowByItsIdOrByItsModuleWhenTheRowOmitsTheId()
    {
        var dir = NewRoot();
        WritePlugin(dir, "denied-plugin", peer: UnmetPeer);

        var withId = new List<string>();
        Preflight(dir, [Row("row", "./node_modules/denied-plugin/index.mjs")], withId);
        Assert.True(withId.Count == 1, $"exactly one denial line expected, got {withId.Count}");
        Assert.StartsWith("dsh: disabling profile plugin row \"row\": Plugin denied-plugin@1.0.0 ", withId[0]);

        var withoutId = new List<string>();
        Preflight(dir, [new EntryOptions { Name = "denied-plugin" }], withoutId);
        Assert.True(withoutId.Count == 1, $"exactly one denial line expected, got {withoutId.Count}");
        Assert.StartsWith("dsh: disabling profile plugin denied-plugin: Plugin denied-plugin@1.0.0 ", withoutId[0]);
    }

    /// <summary>组形状的行被拒收时，<c>group</c> 也要清掉。</summary>
    /// <remarks>
    /// 不清的后果不是报错，是"禁用了一个外壳"：装载器仍会按 <c>group: true</c> 把它当树载体挂上去，
    /// 于是里面的子行照样加载。
    /// </remarks>
    [Fact]
    public void DeniesAGroupShapedRowAndClearsItsGroupFlag()
    {
        var dir = NewRoot();
        WritePlugin(dir, "denied-plugin", peer: UnmetPeer);

        var rows = Preflight(
            dir,
            [Row("row", "denied-plugin") with { Group = true, Config = new List<EntryOptions>() }],
            []);

        Assert.True(rows[0].Disabled is true, "the group-shaped row must be denied");
        Assert.True(rows[0].Group is false, "a denied group must stop being a tree carrier");
    }

    /// <summary>组的子行被拒收，组本身不动。</summary>
    [Fact]
    public void DeniesANestedGroupChildWithoutDisablingTheGroup()
    {
        var dir = NewRoot();
        WritePlugin(dir, "denied-plugin", peer: UnmetPeer);
        WritePlugin(dir, "allowed-plugin", peer: ">=1.0.0");

        var rows = Preflight(
            dir,
            [Row("group", "cordis:group") with
            {
                Group = true,
                Config = new List<EntryOptions>
                {
                    Row("allowed", "allowed-plugin"),
                    Row("denied", "denied-plugin"),
                },
            }],
            []);

        Assert.True(rows[0].Disabled is null, "a group with one bad child is still a valid group");
        var children = Assert.IsAssignableFrom<IReadOnlyList<EntryOptions>>(rows[0].Config);
        Assert.True(children[0].Disabled is null, "the compatible sibling must keep loading");
        Assert.True(children[1].Disabled is true, "the incompatible child must be denied");
    }

    /// <summary>返回的是一份"脱离"的副本：值与入参相同，但列表是另外一些。</summary>
    /// <remarks>
    /// <para>
    /// <b>这是上游 <c>structuredClone(entries)</c> 的那一半语义。</b> 准入要往行上写
    /// <c>disabled</c>，而那份行列表可能属于调用方缓存的一份解析结果——就地改它，
    /// 下一次（热重载）复核看到的就已经是改过的值，于是被拒收的行再也回不来。
    /// </para>
    /// <para>
    /// <b>判据只能打在"哪些东西是新的"上。</b> 行本身是不可变 record，改一次换一个实例，
    /// 所以"拒收没有波及入参"靠的是引用；值相等则另有一条
    /// （<see cref="LeavesANonProfileCompositionUntouched"/> 与各条准入判据）。
    /// </para>
    /// </remarks>
    [Fact]
    public void ReturnsADetachedCopyOfTheRows()
    {
        var dir = NewRoot();
        WritePlugin(dir, "allowed-plugin", peer: ">=1.0.0");

        var children = new List<EntryOptions> { Row("allowed", "allowed-plugin") };
        var input = new List<EntryOptions>
        {
            Row("group", "cordis:group") with { Group = true, Config = children },
        };

        var rows = Preflight(dir, input, []);

        Assert.False(ReferenceEquals(rows, input), "the returned list must not be the caller's list");
        Assert.False(ReferenceEquals(rows[0].Config, children), "a group's child list must be copied too");
        var copied = Assert.IsAssignableFrom<IReadOnlyList<EntryOptions>>(rows[0].Config);
        Assert.True(copied.Count == 1 && copied[0].Id == "allowed", "the copy must carry the same rows");
    }

    /// <summary>入参那份行不会被就地改写。</summary>
    [Fact]
    public void LeavesTheCallersRowsUntouched()
    {
        var dir = NewRoot();
        WritePlugin(dir, "denied-plugin", peer: UnmetPeer);

        var children = new List<EntryOptions> { Row("denied", "denied-plugin") };
        var group = Row("group", "cordis:group") with { Group = true, Config = children };
        var input = new List<EntryOptions> { group };

        var rows = Preflight(dir, input, []);

        Assert.True(rows[0].Disabled is null && rows[0].Group is true, "the denial must land on the copy");
        Assert.True(ReferenceEquals(input[0].Config, children), "the caller's group must keep its child list");
        Assert.True(children[0].Disabled is null, "the caller's child must not be rewritten in place");
    }

    /// <summary>已经关掉的行不再判定；但一个"关掉的组"仍然要判（见 <c>Deny</c> 清 group 的理由）。</summary>
    [Fact]
    public void SkipsAnAlreadyDisabledRowButKeepsJudgingADisabledGroup()
    {
        var dir = NewRoot();
        WritePlugin(dir, "denied-plugin", peer: UnmetPeer);

        var plain = new List<string>();
        var plainRows = Preflight(dir, [Row("off", "denied-plugin") with { Disabled = true }], plain);
        Assert.True(plainRows[0].Disabled is true, "an already-disabled row stays disabled");
        Assert.Empty(plain);

        var grouped = new List<string>();
        var groupRows = Preflight(
            dir,
            [Row("off-group", "denied-plugin") with { Disabled = true, Group = true, Config = new List<EntryOptions>() }],
            grouped);
        Assert.True(grouped.Count == 1, "a disabled row that is still a tree carrier must be judged");
        Assert.True(groupRows[0].Group is false, "and its group flag must be cleared");
    }

    /// <summary>清单读不出来（这里是"<c>package.json</c> 是个目录"）：拒收，不是放行。</summary>
    /// <remarks>
    /// 与 <see cref="LeavesARowWithNoResolvableManifestToTheLoader"/> 是一对：
    /// **读不出来**和**找不到**是两个方向。前者说明这一行声明了 dsh 要求而没人能验它，
    /// 后者说明这一行压根没有清单可判。
    /// </remarks>
    [Fact]
    public void RefusesARowWhoseManifestCannotBeRead()
    {
        var dir = NewRoot();
        WritePlugin(dir, "denied-plugin");
        var packageDir = Path.Join(dir, "node_modules", "denied-plugin");
        File.Delete(Path.Join(packageDir, "package.json"));
        Directory.CreateDirectory(Path.Join(packageDir, "package.json"));

        var written = new List<string>();
        var rows = Preflight(dir, [Row("row", "./node_modules/denied-plugin/index.mjs")], written);

        Assert.True(rows[0].Disabled is true, "an unreadable manifest must refuse the row");
        Assert.Contains("cannot be validated", string.Join("\n", written));
    }

    /// <summary>符号链接成环（上游 ELOOP）：也拒收。</summary>
    /// <remarks>
    /// 建不了文件链接的机器上这条自跳——但**跳过的判据不算判据**，所以同一件事的另一半
    /// （不存在 ⇒ 放行）由 <see cref="LeavesARowWithNoResolvableManifestToTheLoader"/> 在现场跑着。
    /// </remarks>
    [Fact]
    public void RefusesARowWhoseModulePathLoops()
    {
        var dir = NewRoot();
        WritePlugin(dir, "denied-plugin");
        var loop = Path.Join(dir, "node_modules", "denied-plugin", "loop.mjs");
        try
        {
            File.CreateSymbolicLink(loop, loop);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            Assert.Skip("this machine cannot create file links");
        }

        var written = new List<string>();
        var rows = Preflight(dir, [Row("row", "./node_modules/denied-plugin/loop.mjs")], written);

        Assert.True(rows[0].Disabled is true, "a looping module path cannot be validated, so the row is refused");
        Assert.Contains("cannot be validated", string.Join("\n", written));
    }

    /// <summary>原生 Include：整行拒收，因为那个文件不归我们改写。</summary>
    [Fact]
    public void DeniesANativeIncludeThatReachesAnIncompatiblePluginAndKeepsAnUnrelatedOne()
    {
        var dir = NewRoot();
        WritePlugin(dir, "denied-plugin", peer: UnmetPeer);
        WritePlugin(dir, "allowed-plugin", peer: ">=1.0.0");
        var deniedList = Path.Join(dir, "denied.cordis.yml");
        var allowedList = Path.Join(dir, "allowed.cordis.yml");
        File.WriteAllText(deniedList, "- id: denied\n  name: denied-plugin\n");
        File.WriteAllText(allowedList, "- id: allowed\n  name: allowed-plugin\n");

        var written = new List<string>();
        var rows = Preflight(
            dir,
            [
                Include("denied-include", deniedList),
                Include("allowed-include", allowedList),
            ],
            written);

        Assert.True(rows[0].Disabled is true, "the Include whose file reaches a denied plugin must be denied whole");
        Assert.True(rows[1].Disabled is null, "an unrelated Include must keep loading");
        Assert.Contains("never rewritten", string.Join("\n", written));
    }

    /// <summary>两个 Include 互相指向：走查停下，两边都不拒收。</summary>
    [Fact]
    public void StopsAtARecursiveIncludeInsteadOfRecursingForever()
    {
        var dir = NewRoot();
        var inner = Path.Join(dir, "inner.cordis.yml");
        var outer = Path.Join(dir, "outer.cordis.yml");
        File.WriteAllText(inner, $"- id: nested\n  name: cordis:include\n  config: {{ path: {Quote(outer)} }}\n");
        File.WriteAllText(outer, $"- id: outer\n  name: cordis:include\n  config: {{ path: {Quote(inner)} }}\n");

        var rows = Preflight(dir, [Include("cycle", inner)], []);

        Assert.True(rows[0].Disabled is null, "a cycle is not a compatibility conflict");
    }

    /// <summary>Include 的文件顶层不是一串行：走查没有意见。</summary>
    [Fact]
    public void LeavesAnIncludeWhoseFileIsNotAnEntryListUndecided()
    {
        var dir = NewRoot();
        WritePlugin(dir, "denied-plugin", peer: UnmetPeer);
        var mapping = Path.Join(dir, "mapping.cordis.yml");
        File.WriteAllText(mapping, "id: nested\nname: denied-plugin\n");

        var rows = Preflight(dir, [Include("row", mapping)], []);

        Assert.True(rows[0].Disabled is null, "a file that is not an entry list carries no rows to judge");
    }

    /// <summary>
    /// Include 自带的 <c>patches</c> 先作用，再判；打空的补丁要留下一条告警。
    /// </summary>
    /// <remarks>
    /// <b>顺序不能反。</b> 先判后打补丁会让"被补丁禁用的行"照样被判成不兼容，
    /// 于是用户写了 <c>disabled: true</c> 还是会被拒收并收到一条他无法消除的告警。
    /// </remarks>
    [Fact]
    public void AppliesTheIncludesOwnPatchesBeforeJudging()
    {
        var dir = NewRoot();
        WritePlugin(dir, "allowed-plugin", peer: ">=1.0.0");
        var list = Path.Join(dir, "patched.cordis.yml");
        File.WriteAllText(list, "- id: nested\n  name: allowed-plugin\n");

        var written = new List<string>();
        var rows = Preflight(
            dir,
            [Include("outer", list) with
            {
                Config = new Dictionary<string, object?>
                {
                    ["path"] = list,
                    ["patches"] = new List<object?>
                    {
                        new Dictionary<string, object?> { ["id"] = "absent", ["disabled"] = true },
                    },
                },
            }],
            written);

        Assert.True(rows[0].Disabled is null, "an ignored patch changes no row, so the Include stays admitted");
        Assert.Contains("absent", string.Join("\n", written));
    }

    /// <summary>Include 的 <c>path</c> 不是字面量的 YAML/JSON 文件：没有意见。</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("number")]
    [InlineData("module")]
    public void IgnoresANativeIncludeWhosePathIsNotALiteralYamlOrJsonFile(string? shape)
    {
        var dir = NewRoot();
        object? config = shape switch
        {
            null => null,
            "number" => new Dictionary<string, object?> { ["path"] = 7 },
            _ => new Dictionary<string, object?> { ["path"] = "./plugin.mjs" },
        };

        var rows = Preflight(dir, [Row("row", "cordis:include") with { Config = config }], []);

        Assert.True(rows[0].Disabled is null, $"a {shape ?? "absent"} config carries no literal file to judge");
    }

    /// <summary>文件不存在：没有 <c>initial</c> 就放行，有 <c>initial</c> 就判那批行。</summary>
    [Fact]
    public void IgnoresAnAbsentLiteralIncludeWithoutInitialEntriesAndReadsThemWhenProvided()
    {
        var dir = NewRoot();
        WritePlugin(dir, "denied-plugin", peer: UnmetPeer);
        var missing = Path.Join(dir, "missing.cordis.yml");

        var plain = Preflight(dir, [Include("row", missing)], []);
        Assert.True(plain[0].Disabled is null, "an absent file without initial entries has nothing to judge");

        var written = new List<string>();
        var withInitial = Preflight(
            dir,
            [Include("row", missing) with
            {
                Config = new Dictionary<string, object?>
                {
                    ["path"] = missing,
                    ["initial"] = new List<object?>
                    {
                        new Dictionary<string, object?> { ["id"] = "denied", ["name"] = "denied-plugin" },
                    },
                },
            }],
            written);

        Assert.True(withInitial[0].Disabled is true, "the initial entries are the rows that will be written");
        Assert.Contains("never rewritten", string.Join("\n", written));
    }

    /// <summary>空组合返回空补丁；打空的补丁要留一条告警。</summary>
    [Fact]
    public void ReturnsNoPatchesForAProfileCompositionWithNoRows()
    {
        var dir = NewRoot();
        var profile = ProfileIn(dir);
        var written = new List<string>();

        Assert.Empty(CompatibilityPreflight.PrepareProfilePatches(profile, [], BaseUrl(dir), write: written.Add));

        var unmatched = new List<PatchOptions>
        {
            new() { Id = "absent", Overrides = new EntryOptionsPatch { Disabled = Optional<bool?>.Of(true) } },
        };
        Assert.Empty(CompatibilityPreflight.PrepareProfilePatches(profile, unmatched, BaseUrl(dir), write: written.Add));
        Assert.Contains("absent", string.Join("\n", written));
    }

    /// <summary>看起来像文件名、但没有 <c>./</c> 前缀的一行：仍然交给装载器。</summary>
    /// <remarks>
    /// <para>
    /// <b>这条判的是"路径形状"那三个前缀条件本身。</b> <c>mystery.mjs</c> 作裸包名走不通
    /// （<c>node_modules/mystery.mjs</c> 不存在），而它**不是**绝对路径、也不以 <c>./</c> 或
    /// <c>file:</c> 开头，于是走查到此为止——哪怕它旁边确实有一个同名文件、
    /// 而那个目录的清单确实声明了一个满足不了的要求。
    /// </para>
    /// <para>
    /// 上游同样是这三个前缀（<c>!isAbsolute &amp;&amp; !startsWith('.') &amp;&amp; !startsWith('file:')</c>）：
    /// 装载器对裸名的解析规则与我们这套目录扫描不是一回事，替它猜会猜错。
    /// </para>
    /// </remarks>
    [Fact]
    public void LeavesANameThatLooksLikeAFileToTheLoader()
    {
        var dir = NewRoot();
        WritePlugin(dir, "denied-plugin", peer: UnmetPeer);
        File.WriteAllText(
            Path.Join(dir, "package.json"),
            "{\"name\":\"fixture\",\"version\":\"1.0.0\",\"engines\":{\"dsh\":\"^9.0.0\"}}");
        File.WriteAllText(Path.Join(dir, "mystery.mjs"), "export function apply() { }\n");

        var written = new List<string>();
        var rows = Preflight(dir, [Row("row", "mystery.mjs")], written);

        Assert.True(rows[0].Disabled is null, "a bare-looking name never resolves through the path walk");
        Assert.Empty(written);
    }

    /// <summary>装了包表、但包表不认识这个名字：**照样**按路径走查。</summary>
    /// <remarks>
    /// <b>这条是"包表问不到就收工"那个缺陷的判据。</b> 上游那句
    /// <c>if (pkg !== undefined) return readManifest(...)</c> 之后没有 return，
    /// 所以相对模块名在装了包表的宿主里仍然会被判；提前收工的后果是它永远被放行，
    /// 而 <c>./node_modules/x/index.mjs</c> 正是测试与本机 profile 里最常见的一种写法。
    /// </remarks>
    [Fact]
    public void WalksThePathEvenWhenThePackageTableDoesNotKnowTheName()
    {
        var dir = NewRoot();
        WritePlugin(dir, "denied-plugin", peer: UnmetPeer);

        var written = new List<string>();
        var rows = CompatibilityPreflight.PrepareProfileEntries(
            ProfileIn(dir),
            [Row("row", "./node_modules/denied-plugin/index.mjs")],
            BaseUrl(dir),
            manifests: (_, _) => null,
            write: written.Add);

        Assert.True(rows[0].Disabled is true, "an unknown name must still be resolved through the path walk");
        Assert.Contains("denied-plugin@1.0.0", string.Join("\n", written));
    }

    /// <summary>一个**存在**的、内容恰好是一串行的 <c>.mjs</c>：Include 指向它也没有意见。</summary>
    /// <remarks>
    /// <b>这条是扩展名那道的唯一判据。</b> 指向一个不存在的 <c>.mjs</c> 时，"筛掉"与"没筛掉"
    /// 结局一样（都是"文件读不到 ⇒ 没有意见"），所以那条路判不出来。这里让文件真的存在、
    /// 内容真的是一串被拒的行：没有扩展名这道筛，这一行就会被拒收。
    /// </remarks>
    [Fact]
    public void IgnoresAnExistingModuleAnIncludePointsAt()
    {
        var dir = NewRoot();
        WritePlugin(dir, "denied-plugin", peer: UnmetPeer);
        var module = Path.Join(dir, "plugin.mjs");
        File.WriteAllText(module, "- id: nested\n  name: denied-plugin\n");

        var rows = Preflight(dir, [Include("row", module)], []);

        Assert.True(rows[0].Disabled is null, "a module pointed at by an Include is resolved by that plugin");
    }

    /// <summary>组合出一行时，返回的是"一条插入补丁"。</summary>
    /// <remarks>
    /// <para>
    /// 这不是形状偏好：返回改过的原补丁层会让每一条按 id 覆盖的补丁在**空根**上打空，
    /// 于是用户的覆盖层静默失效（<c>patch: entry … not found</c>）。
    /// </para>
    /// <para>
    /// <b>入参给两层，其中一层是按 id 覆盖的。</b> 只给一层插入补丁的话，"返回原补丁层"
    /// 与"返回那一条插入补丁"长得一模一样（都是 1 条、都没有 id），判据打不到两者的差别
    /// ——§151 的变异 M13 就是这样第一次跑绿的。
    /// </para>
    /// </remarks>
    [Fact]
    public void ReturnsOneInsertionPatchForAComposedProfileRoot()
    {
        var dir = NewRoot();
        WritePlugin(dir, "allowed-plugin", peer: ">=1.0.0");
        var profile = ProfileIn(dir);

        var written = new List<string>();
        var patches = CompatibilityPreflight.PrepareProfilePatches(
            profile,
            [
                new PatchOptions { Insert = [Row("row", "allowed-plugin")] },
                new PatchOptions { Id = "row", Overrides = new EntryOptionsPatch { Disabled = Optional<bool?>.Of(true) } },
            ],
            BaseUrl(dir),
            write: written.Add);

        Assert.True(patches.Count == 1, $"exactly one insertion patch expected, got {patches.Count}");
        Assert.True(patches[0].Id is null && patches[0].Name is null, "the insertion patch targets the root");
        var inserted = Assert.IsAssignableFrom<IReadOnlyList<EntryOptions>>(patches[0].Insert);
        Assert.True(inserted.Count == 1 && inserted[0].Id == "row", "every composed row must be inside that patch");
        Assert.True(inserted[0].Disabled is true, "the override layer must be composed in, not carried along");
    }

    /// <summary>是 profile 组合就必须给解析基准。</summary>
    [Fact]
    public void RequiresAResolutionBaseForAProfileComposition()
    {
        var dir = NewRoot();
        var profile = ProfileIn(dir);

        var error = Assert.Throws<InvalidOperationException>(
            () => CompatibilityPreflight.PrepareProfileEntries(profile, [Row("row", "allowed-plugin")], null));

        Assert.Contains("requires a resolution base", error.Message);
    }

    /// <summary>不是 profile 组合：原样返回，一条都不判。</summary>
    /// <remarks>
    /// 预设、测试与嵌入式宿主走的都是这条：准入只对 profile 有意见，
    /// 因为只有 profile 有那份"哪些版本被豁免"的文件可读。
    /// </remarks>
    [Fact]
    public void LeavesANonProfileCompositionUntouched()
    {
        var dir = NewRoot();
        WritePlugin(dir, "denied-plugin", peer: UnmetPeer);
        var input = new List<EntryOptions> { Row("row", "denied-plugin") };

        var written = new List<string>();
        var rows = CompatibilityPreflight.PrepareProfileEntries(null, input, null, write: written.Add);

        Assert.True(rows[0].Disabled is null, "a non-profile composition is never denied");
        Assert.Empty(written);

        var patches = new List<PatchOptions> { new() { Id = "absent" } };
        Assert.True(
            ReferenceEquals(patches, CompatibilityPreflight.PrepareProfilePatches(null, patches, BaseUrl(dir))),
            "a non-profile caller gets its own patch list back");
    }

    /// <summary>包名切分（上游 <c>barePackageName</c>）。</summary>
    [Theory]
    [InlineData("lodash", "lodash")]
    [InlineData("lodash/fp", "lodash")]
    [InlineData("@scope/pkg", "@scope/pkg")]
    [InlineData("@scope/pkg/sub/path", "@scope/pkg")]
    [InlineData("@scope", null)]
    [InlineData("./x.mjs", null)]
    [InlineData("/abs/x.mjs", null)]
    [InlineData("node:fs", null)]
    [InlineData("#alias", null)]
    [InlineData("", null)]
    public void SplitsAModuleNameIntoItsPackageName(string request, string? expected)
    {
        Assert.True(
            PackageNames.BarePackageName(request) == expected,
            $"BarePackageName({Quote(request)}) = {Quote(PackageNames.BarePackageName(request) ?? "<null>")}, expected {Quote(expected ?? "<null>")}");
    }

    /// <summary>基准目录的两种形状（目录 URL / 文件 URL）各取各的目录。</summary>
    /// <remarks>
    /// <b>这两种都会真的传进来。</b> profile 的根基准是
    /// <c>pathToFileURL(dirname(config)).href + '/'</c>（目录），
    /// 而一个 Include 给子行的基准是 <c>pathToFileURL(file).href</c>（文件）。
    /// 文件那种若被当成目录，相对名会解析到文件**里面**去——不报错，只是找不到。
    /// </remarks>
    [Fact]
    public void ResolvesAgainstADirectoryUrlAndAFileUrlEach()
    {
        var dir = NewRoot();

        Assert.True(
            CompatibilityPreflight.ResolveAgainst("./x.mjs", BaseUrl(dir)) == Path.Join(dir, "x.mjs"),
            "a directory base resolves the child beside it");

        var file = Path.Join(dir, "cordis.yml");
        Assert.True(
            CompatibilityPreflight.ResolveAgainst("./x.mjs", CompatibilityPreflight.FileUrlOf(file))
                == Path.Join(dir, "x.mjs"),
            "a file base resolves the child beside that file");
    }

    /// <summary>把一批行跑一遍准入，收集诊断。</summary>
    private static IReadOnlyList<EntryOptions> Preflight(
        string dir,
        IReadOnlyList<EntryOptions> rows,
        List<string> written) =>
        CompatibilityPreflight.PrepareProfileEntries(ProfileIn(dir), rows, BaseUrl(dir), write: written.Add);

    /// <summary>夹具里的 profile 事实。</summary>
    private static ProfileContext ProfileIn(string dir) => new()
    {
        Name = "preflight",
        Dir = dir,
        PatchPath = Path.Join(dir, "cordis.patch.yml"),
        InstallAnchor = Path.Join(dir, "package.json"),
        Cwd = dir,
        Home = dir,
        StartedBundles = [],
        Overlays = [],
        RuntimeVersion = Runtime,
    };

    /// <summary>一棵树的解析基准（上游 <c>pathToFileURL(dir).href + '/'</c>）。</summary>
    private static string BaseUrl(string dir) => CompatibilityPreflight.FileUrlOf(dir) + "/";

    /// <summary>造一行。</summary>
    private static EntryOptions Row(string id, string name) => new() { Id = id, Name = name };

    /// <summary>造一行原生 Include。</summary>
    private static EntryOptions Include(string id, string path) =>
        Row(id, "cordis:include") with { Config = new Dictionary<string, object?> { ["path"] = path } };

    /// <summary>造一个"装好了的插件"（清单 ＋ 入口文件）。</summary>
    /// <remarks>
    /// 入口文件是必需的：准入走查要 <c>realpath</c> 它，一个不存在的文件会被读成
    /// "这一行没有清单可判"（那正是 <see cref="LeavesARowWithNoResolvableManifestToTheLoader"/> 判的）。
    /// </remarks>
    private static void WritePlugin(
        string dir,
        string name,
        string version = "1.0.0",
        string? peer = null)
    {
        var packageDir = Path.Join(dir, "node_modules", name);
        Directory.CreateDirectory(packageDir);

        var peers = peer is null ? string.Empty : $",\"peerDependencies\":{{\"@deepseek-ai/dsh-test\":{Quote(peer)}}}";
        File.WriteAllText(
            Path.Join(packageDir, "package.json"),
            $"{{\"name\":{Quote(name)},\"version\":{Quote(version)},\"type\":\"module\"{peers}}}");
        File.WriteAllText(Path.Join(packageDir, "index.mjs"), "export function apply() { }\n");
    }

    /// <summary>写一份权限文件。</summary>
    private static void Grant(string dir, string key, string runtime) =>
        File.WriteAllText(
            Path.Join(dir, ProfileCompatibility.FileName),
            $"{{\"{key}\":[{Quote(runtime)}]}}");

    /// <summary>一个字符串的 JSON 形式（写夹具用，判据里不出现）。</summary>
    private static string Quote(string text) => JsJsonText.Quote(text);
}
