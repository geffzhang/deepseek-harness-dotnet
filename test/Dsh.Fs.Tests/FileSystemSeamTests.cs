namespace Dsh.Fs.Tests;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Infra;

/// <summary>
/// 文件系统接缝的判据（上游 <c>packages/fs/fs/tests/service.spec.ts</c> 的 13 条 <c>it</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>强度分层，写在前面免得自欺：</b>
/// </para>
/// <list type="number">
/// <item><description>
/// <b>有牙（打的是我们的代码）</b>：<c>T2251</c>（两个默认值 ＋ 服务注册在 <c>fs</c> 名下）、
/// <c>T2252</c>（同上下文第二个后端被拒）、<c>T2253</c>（随 fiber 撤下）、
/// <c>T2257</c>（默认拒绝观察 ＋ 取消优先）、<c>T2261</c>（品牌不做校验）、
/// <c>T2262</c>／<c>T2263</c>（错误继承与原因链）。这几条的每个断言都能被 <c>src</c> 的变异打红。
/// </description></item>
/// <item><description>
/// <b>契约形状（打的是假后端）</b>：<c>T2254</c>–<c>T2256</c>、<c>T2258</c>–<c>T2260</c>。
/// 上游把它们放在这个 spec 里，验的是"这个接缝能被实现、实现出来的形状可用"；
/// 真正的语义在后面几片（<c>fs-local</c> 1271 行 / 2125 行判据）。**不假装它们与上面那组同强度。**
/// </description></item>
/// </list>
/// <para>
/// <b>服务名一律写字面量 <c>"fs"</c>，不用 <see cref="FileSystem.ServiceName"/>。</b>
/// 上游判据写的是 <c>ctx.fs</c>——那是固定的属性名，不是从常量读出来的。用常量的话，
/// "把服务名改错"这个变异会被夹具一起跟着改掉，判据永远绿（§585 第二型：断言必然成立）。
/// </para>
/// </remarks>
public sealed class FileSystemSeamTests
{
    /// <summary>装载假后端，并按上游 <c>ctx.fs</c> 的方式取回它。</summary>
    /// <returns>上下文与后端实例。</returns>
    /// <exception cref="InvalidOperationException">服务不在场（装载没生效）。</exception>
    private static async Task<(Context Ctx, FakeFileSystem Fs)> LoadAsync()
    {
        var ctx = new Context();
        await ctx.Plugin(FakeFileSystem.Plugin).AwaitAsync();
        var fs = ctx.Get<FileSystem>("fs") as FakeFileSystem
            ?? throw new InvalidOperationException("the fs service is not the fake backend");
        return (ctx, fs);
    }

    // ── 有牙的那一组 ─────────────────────────────────────────────────────────

    [Fact]
    public async Task T2251RegistersAsFsAndServesThePrimitives()
    {
        var (ctx, fs) = await LoadAsync();

        // ⚠️ 两个默认值都是"我没有这个能力"，不是"默认最松/最严"。
        //    把任一格改成"尽力而为"的空实现，这条就红。
        Assert.Null(fs.SandboxMode);
        Assert.Null(fs.ProcessPathFromHostPath("/host/file"));

        fs.Files["a.txt"] = "hi";
        var target = await fs.ResolveAsync("a.txt");
        Assert.Equal("a.txt", target.TargetKey.Value);
        Assert.Equal("a.txt", target.DisplayPath);

        var info = await fs.StatAsync(target);
        Assert.NotNull(info);
        Assert.Equal(FsEntryType.File, info.Type);
        Assert.Equal("hi", await fs.ReadTextAsync(target));

        // 服务真的挂在字面量 "fs" 名下，而且就是这一个实例。
        Assert.Same(fs, ctx.Get<FileSystem>("fs"));
    }

    [Fact]
    public async Task T2252RejectsASecondImplementationInTheSameContext()
    {
        var ctx = new Context();
        await ctx.Plugin(FakeFileSystem.Plugin).AwaitAsync();
        var first = ctx.Get<FileSystem>("fs");
        Assert.NotNull(first);

        // ⚠️ 断言"构造期就抛"，而不是"第二个装载失败"。
        //    本仓的 fiber 会把插件构造函数里的异常连同 Provide 一起回滚、且不写日志（§642），
        //    所以从装载那一侧观察只能看到"什么都没变"——那个观察面区分不了
        //    "被拒了"与"根本没加载"。直接构造才能钉住**拒绝本身**，与上游
        //    `rejects.toThrow()` 观察的是同一件事（第二个后端进不来）。
        var duplicate = Assert.Throws<InvalidOperationException>(() => new FakeFileSystem(ctx));
        Assert.Contains("fs", duplicate.Message, StringComparison.Ordinal);

        // 拒绝之后原来的那个还在（不是"两个都没了"）。
        Assert.Same(first, ctx.Get<FileSystem>("fs"));
    }

    [Fact]
    public async Task T2253RemovesTheServiceWithTheProvidingFiber()
    {
        var ctx = new Context();
        var fiber = await ctx.Plugin(FakeFileSystem.Plugin).AwaitAsync();
        Assert.NotNull(ctx.Get<FileSystem>("fs", strict: false));

        await fiber.DisposeAsync();

        Assert.Null(ctx.Get<FileSystem>("fs", strict: false));
    }

    [Fact]
    public async Task T2254StreamTextYieldsTheSameTextReadTextReturns()
    {
        var (_, fs) = await LoadAsync();
        fs.Files["a.txt"] = "one\ntwo";
        var target = await fs.ResolveAsync("a.txt");

        var streamed = new System.Text.StringBuilder();
        await foreach (var chunk in await fs.StreamTextAsync(target))
        {
            _ = streamed.Append(chunk);
        }

        Assert.Equal(await fs.ReadTextAsync(target), streamed.ToString());
        Assert.Equal("one\ntwo", streamed.ToString());
    }

    [Fact]
    public async Task T2255ReadByteRangeReturnsTheWindowShorterAtTheEndAndEmptyPastIt()
    {
        var (_, fs) = await LoadAsync();
        fs.Files["a.bin"] = "hello";
        var target = await fs.ResolveAsync("a.bin");

        Assert.Equal("ell"u8.ToArray(), await fs.ReadByteRangeAsync(target, new FsByteRange(1, 3)));

        // 窗口跨过文件末尾 ⇒ 短的那个（不是补零、也不是失败）。
        Assert.Equal("lo"u8.ToArray(), await fs.ReadByteRangeAsync(target, new FsByteRange(3, 10)));

        // 偏移已在末尾之后 ⇒ 空，且**不是**失败。
        Assert.Empty(await fs.ReadByteRangeAsync(target, new FsByteRange(9, 2)));
    }

    [Fact]
    public async Task T2256ReadBytesReturnsRawContentAndEnforcesTheByteCap()
    {
        var (_, fs) = await LoadAsync();
        fs.Files["a.bin"] = "hi";
        var target = await fs.ResolveAsync("a.bin");

        Assert.Equal("hi"u8.ToArray(), await fs.ReadBytesAsync(target, null, 2));

        // 帽是**包含性**的：2 字节内容在 maxBytes=1 下必须失败，而不是截断。
        // ⚠️ 断言写**字面量**而不是 `FsErrorCodes.TooLarge`：后者与被测走的是同一个常量，
        //    改常量会让两边一起变、"码对不对"这件事永远绿（§585 第四型）。
        var tooLarge = await Assert.ThrowsAsync<FsError>(() => fs.ReadBytesAsync(target, null, 1));
        Assert.Equal("FS_TOO_LARGE", tooLarge.Code);
    }

    [Fact]
    public async Task T2257RejectsWatchingWhenTheProviderDoesNotImplementObservation()
    {
        var (_, fs) = await LoadAsync();
        var target = await fs.ResolveAsync("a.txt");
        var controller = new AbortController();

        var unsupported = await Assert.ThrowsAsync<FsError>(
            () => fs.WatchAsync(target, static _ => { }, controller.Signal));

        // ⚠️ 字面量，理由同 T2256：码是协议，判据不能与实现共用同一个常量。
        Assert.Equal("FS_IO_ERROR", unsupported.Code);
        Assert.Equal("FsError", unsupported.Name);

        // ⚠️ **取消优先于"不支持"。** 上游顺序是先 `signal.throwIfAborted()` 再拒绝；
        //    反过来的话，一个已经取消的调用会被告知"换个后端就能观察"，而它其实只是取消晚了一步。
        var aborted = new AbortController();
        var reason = new OperationCanceledException("caller canceled");
        _ = aborted.Abort(reason);
        var thrown = await Assert.ThrowsAsync<OperationCanceledException>(
            () => fs.WatchAsync(target, static _ => { }, aborted.Signal));
        Assert.Same(reason, thrown);
    }

    [Fact]
    public async Task T2258ListDirReturnsChildEntryTargetsWithoutReadingContent()
    {
        var (_, fs) = await LoadAsync();
        var entries = await fs.ListDirAsync(await fs.ResolveAsync("skills"));

        // 整条记录相等：名字、种类、已解析子目标、版本、大小都要在。
        var only = Assert.Single(entries);
        Assert.Equal(
            new FsDirEntry(
                "alpha.md",
                FsEntryType.File,
                new FsTarget(FsTargetKey.Of("skills/alpha.md"), "skills/alpha.md"),
                FsVersion.Of("v1"),
                2),
            only);

        // ⚠️ "不读文件内容"在假后端上是**结构性**的：列举只查表、不调 ReadText。
        //    所以真正的观察面是"子目标能被后续操作直接用"，而不是文件表里有没有内容。
        Assert.False(fs.Files.ContainsKey("skills/alpha.md"));
    }

    [Fact]
    public async Task T2259StatReturnsNullForAnAbsentTarget()
    {
        var (_, fs) = await LoadAsync();

        Assert.Null(await fs.StatAsync(await fs.ResolveAsync("missing.txt")));
    }

    [Fact]
    public async Task T2260LstatReturnsPathMetadataBeforeResolvingATarget()
    {
        var (_, fs) = await LoadAsync();
        fs.Files["a.txt"] = "hi";

        Assert.Equal(
            new FsPathInfo(FsVersion.Of("v1"), FsPathEntryType.File, 2),
            await fs.LstatAsync("a.txt"));
        Assert.Null(await fs.LstatAsync("missing.txt"));

        // 路径形状而不是目标形状：lstat 拿的是**未解析**的路径，这里不需要先 ResolveAsync。
        // 上面两次调用都没有碰 Resolve，正是这一格的证据。
    }

    [Fact]
    public void T2261BrandFactoriesAreIdentityAtRuntimeAndValidateNothing()
    {
        Assert.Equal("k", FsTargetKey.Of("k").Value);
        Assert.Equal("v", FsVersion.Of("v").Value);

        // 值相等性就是身份（两个键相等当且仅当串相等）。
        Assert.Equal(FsTargetKey.Of("k"), FsTargetKey.Of("k"));
        Assert.NotEqual(FsTargetKey.Of("k"), FsTargetKey.Of("k2"));

        // ⚠️ **不做任何校验、也不做任何归一化**，这是照抄上游的 factory
        //    （*"no validation is performed"*）。三格分别是：空串合法、大小写原样、
        //    空白与换行原样。加一句 ThrowIfNullOrEmpty 或一次 Trim 就会红。
        Assert.Equal(string.Empty, FsTargetKey.Of(string.Empty).Value);
        Assert.Equal("V1", FsVersion.Of("V1").Value);
        Assert.Equal(" a\nb ", FsTargetKey.Of(" a\nb ").Value);
    }

    [Fact]
    public void T2262CarriesAStableCodeAndTheHarnessErrorIdentity()
    {
        var error = new FsError("nope", FsErrorCodes.NotFound);

        Assert.Equal("FS_NOT_FOUND", error.Code);
        Assert.Equal("FsError", error.Name);

        // ⚠️ IS-A 是**可观察行为**（§654）：上游 `instanceof Error`，本仓用基类。
        //    错误链、重试策略、RPC 结果映射都按"是不是 HarnessError"分支——
        //    只带一个 Code 属性不满足契约。
        _ = Assert.IsAssignableFrom<HarnessError>(error);
        _ = Assert.IsAssignableFrom<Exception>(error);
    }

    [Fact]
    public void T2263ChainsAnUnderlyingCause()
    {
        var root = new InvalidOperationException("EACCES");
        var error = new FsError("cannot read", FsErrorCodes.Aborted, root);

        // 原封不动地转发同一个实例，不是"再包一层同样的消息"。
        Assert.Same(root, error.InnerException);
        Assert.Equal("FS_ABORTED", error.Code);
        Assert.Equal("cannot read", error.Message);
    }

    // ── §663 从已删除的旧词表判据里迁移过来的两条 ─────────────────────────────

    [Fact]
    public async Task T2288ContainsTreatsPathSegmentsNotRawPrefixes()
    {
        // ⚠️ 这条**不在上游 spec 里**，是 §466 那一版（`Dsh.Tools/FileSystemServiceTests.cs`）
        //    自己加的；§663 删掉那份重复词表时把它迁过来。它钉的是一条安全相关的规则：
        //    用裸 `StartsWith` 判包含，会让 `skills` 包含 `skills-evil/x` ——
        //    把相邻目录误判成子目录，是一个典型的越界读入口。
        var (_, fs) = await LoadAsync();
        var parent = new FsTarget(FsTargetKey.Of("skills"), "skills");

        Assert.True(fs.Contains(parent, parent));
        Assert.True(fs.Contains(parent, new FsTarget(FsTargetKey.Of("skills/a"), "skills/a")));
        Assert.False(fs.Contains(parent, new FsTarget(FsTargetKey.Of("skills-evil/a"), "skills-evil/a")));

        // 正对照：上面那条"不含"是因为段不对，不是因为前缀整体不匹配。
        Assert.False(fs.Contains(parent, new FsTarget(FsTargetKey.Of("other"), "other")));
    }

    [Fact]
    public void T2289TheTwoBrandsAreDistinctTypesThatStillCompareByValue()
    {
        // 品牌的存在理由是"把版本当键传编译不过"（上游靠 TS 名义品牌，本仓靠两个
        // readonly record struct）。运行期能观察到的部分是：同名不同型互不相等，
        // 而各自与自己按值相等。
        var key = FsTargetKey.Of("same");
        var version = FsVersion.Of("same");

        Assert.Equal(key, FsTargetKey.Of("same"));
        Assert.Equal(version, FsVersion.Of("same"));
        Assert.NotEqual<object>(key, version);

        // 运行时身份就是把那个串原样带着走。
        Assert.Equal("same", key.Value);
        Assert.Equal("same", version.Value);
    }
}
