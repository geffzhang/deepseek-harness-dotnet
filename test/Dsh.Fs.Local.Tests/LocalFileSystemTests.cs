namespace Dsh.Fs.Local.Tests;

using System.Text;

using Dsh.Cordis;
using Dsh.Infra;
using Dsh.TestSupport.Fixtures;

/// <summary>
/// 本地后端的接线判据（上游 <c>packages/fs/fs-local/tests/filesystem.spec.ts</c> 里
/// 属于"服务这一层"的那些 <c>it</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>本片只判「接线」。</b> <c>fsio.ts</c> 那一层的语义（版本派生、行尾、字面量编辑、
/// 原子写的边界）由 §470–§474 的 65 条判据在 <see cref="Dsh.Fs.Local"/> 自己的测试里守着；
/// 这里验的是十三个方法有没有被正确接上，外加三件只有服务层才有的东西：配置校验、
/// 逐目标锁、写意图/版本守卫的前置判定。
/// </para>
/// <para>
/// <b>平台相关的那几条上游判据没有移植，逐条写明理由：</b>
/// ① 符号链接别名（805/817）——Windows 建符号链接要特权，判据在 CI 上会变成"看运气"；
/// ② <c>mtime</c> 还原后版本仍变（150）——依赖文件系统的时间戳粒度与创建时间语义；
/// ③ watch 一族（<c>watch.spec.ts</c>）——<see cref="FileSystemWatcher"/> 的事件投递是
/// 内核异步的，"等一次事件"必然写成 sleep，属 §617 那类不许有的时序假设。
/// 三条都在 `05-roadmap.md` §664 记成待补项，而不是假装覆盖了。
/// </para>
/// </remarks>
public sealed class LocalFileSystemTests
{
    /// <summary>起一个挂在临时目录上的后端。</summary>
    /// <param name="fixture">临时目录夹具。</param>
    /// <param name="diffBasisMaxBytes">覆盖差异基线上限；<see langword="null"/> 表示用默认。</param>
    private static async Task<FileSystem> MountAsync(
        FileSystemFixture fixture,
        long? diffBasisMaxBytes = null)
    {
        var ctx = new Context();
        var config = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["cwd"] = fixture.Root,
        };
        if (diffBasisMaxBytes is { } limit)
        {
            config["diffBasisMaxBytes"] = limit;
        }

        await ctx.Plugin(LocalFileSystem.Plugin, config).AwaitAsync();

        return ctx.Get<FileSystem>("fs")
            ?? throw new InvalidOperationException("the local backend is not registered as fs");
    }

    // ── 注册与配置 ───────────────────────────────────────────────────────────

    [Fact]
    public async Task T2290RegistersAsFsWithTheConfiguredCwd()
    {
        using var fixture = FileSystemFixture.Create("fs-local");
        _ = fixture.WriteText("a.txt", "hi");
        var fs = await MountAsync(fixture);

        // 相对路径按配置里的 cwd 解析（不需要 opts.cwd）。
        var target = await fs.ResolveAsync("a.txt");
        Assert.Equal("hi", await fs.ReadTextAsync(target));

        // 服务名是字面量 "fs"（上游写的是 ctx.fs 这个固定属性名）。
        var ctx = new Context();
        await ctx.Plugin(LocalFileSystem.Plugin, new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["cwd"] = fixture.Root,
        }).AwaitAsync();
        Assert.NotNull(ctx.Get<FileSystem>("fs", strict: false));
    }

    [Fact]
    public void T2291MapsOnlyAbsoluteHostPathsIntoTheProcessNamespace()
    {
        using var fixture = FileSystemFixture.Create("fs-local");
        var ctx = new Context();
        var fs = new LocalFileSystem(ctx, new LocalFileSystemConfig(fixture.Root));

        var absolute = fixture.PathOf("a.txt");
        Assert.Equal(Path.GetFullPath(absolute), fs.ProcessPathFromHostPath(absolute));

        // ⚠️ 相对路径映射不进来：返回 null 与"原样返回"必须区分开，
        //    后者会让调用方以为沙箱里的进程能打开一个相对路径。
        Assert.Null(fs.ProcessPathFromHostPath("relative/a.txt"));
        Assert.Null(fs.ProcessPathFromHostPath(string.Empty));
    }

    [Fact]
    public void T2292RejectsUnusableDiffBasisLimits()
    {
        using var fixture = FileSystemFixture.Create("fs-local");

        // 上游三条：非正整数、超范围。C# 的类型系统已经挡掉小数（参数是 long），
        // 所以这里剩两档——这是**如实缩减**，不是漏了。
        _ = Assert.Throws<InvalidOperationException>(
            () => new LocalFileSystem(new Context(), new LocalFileSystemConfig(fixture.Root, 0)));
        _ = Assert.Throws<InvalidOperationException>(
            () => new LocalFileSystem(new Context(), new LocalFileSystemConfig(fixture.Root, -1)));
        _ = Assert.Throws<InvalidOperationException>(
            () => new LocalFileSystem(new Context(), new LocalFileSystemConfig(fixture.Root, long.MaxValue)));

        // 正对照：默认值与一个合法值都能装起来。
        _ = new LocalFileSystem(new Context(), new LocalFileSystemConfig(fixture.Root));
        _ = new LocalFileSystem(new Context(), new LocalFileSystemConfig(fixture.Root, 1024));
    }

    // ── 身份与投影 ───────────────────────────────────────────────────────────

    [Fact]
    public async Task T2293ResolveHonorsOptsCwdButIgnoresItForAnAbsolutePath()
    {
        using var fixture = FileSystemFixture.Create("fs-local");
        var fs = await MountAsync(fixture);
        _ = fixture.WriteText("sub/b.txt", "inner");

        // opts.cwd 覆盖配置里的 cwd。
        var relative = await fs.ResolveAsync("b.txt", new FsResolveOptions(fixture.PathOf("sub")));
        Assert.Equal("inner", await fs.ReadTextAsync(relative));

        // 绝对路径不受 opts.cwd 影响。
        var absolutePath = fixture.PathOf("sub/b.txt");
        var absolute = await fs.ResolveAsync(absolutePath, new FsResolveOptions(fixture.Root));
        Assert.Equal(Path.GetFullPath(absolutePath), absolute.TargetKey.Value.Replace('/', Path.DirectorySeparatorChar));
    }

    [Fact]
    public async Task T2294ResolveHonorsAPreAbortedSignal()
    {
        using var fixture = FileSystemFixture.Create("fs-local");
        var fs = await MountAsync(fixture);

        var controller = new AbortController();
        _ = controller.Abort(new OperationCanceledException("caller canceled"));

        var error = await Assert.ThrowsAsync<FsError>(
            () => fs.ResolveAsync("a.txt", new FsResolveOptions(Signal: controller.Signal)));
        Assert.Equal("FS_ABORTED", error.Code);
    }

    [Fact]
    public async Task T2295ProjectsProcessPathsFileUrlsAndCanonicalContainment()
    {
        using var fixture = FileSystemFixture.Create("fs-local");
        var fs = await MountAsync(fixture);
        _ = fixture.WriteText("skills/a.md", "x");
        _ = fixture.WriteText("skills-evil/b.md", "y");

        var skills = await fs.ResolveAsync("skills");
        var child = await fs.ResolveAsync("skills/a.md");
        var evil = await fs.ResolveAsync("skills-evil/b.md");

        Assert.Equal(Path.GetFullPath(fixture.PathOf("skills")), fs.ProcessPath(skills).Replace('/', Path.DirectorySeparatorChar));
        Assert.StartsWith("file:///", fs.FileUrl(skills), StringComparison.Ordinal);
        Assert.Contains("skills", fs.FileUrl(skills), StringComparison.Ordinal);

        Assert.True(fs.Contains(skills, skills));
        Assert.True(fs.Contains(skills, child));

        // ⚠️ 相邻目录不算子目录：那是"段"语义，不是前缀语义。
        Assert.False(fs.Contains(skills, evil));
    }

    // ── 元数据 ───────────────────────────────────────────────────────────────

    [Fact]
    public async Task T2296ReportsFileMetadataDirectoryTypeAndNullForAbsent()
    {
        using var fixture = FileSystemFixture.Create("fs-local");
        var fs = await MountAsync(fixture);
        _ = fixture.WriteText("a.txt", "hello");

        var file = await fs.StatAsync(await fs.ResolveAsync("a.txt"));
        Assert.NotNull(file);
        Assert.Equal(FsEntryType.File, file.Type);
        Assert.Equal(5, file.Size);

        var directory = await fs.StatAsync(await fs.ResolveAsync("."));
        Assert.NotNull(directory);
        Assert.Equal(FsEntryType.Directory, directory.Type);

        Assert.Null(await fs.StatAsync(await fs.ResolveAsync("missing.txt")));
    }

    [Fact]
    public async Task T2297LstatReportsPathMetadataAndRejectsAnEmptyPath()
    {
        using var fixture = FileSystemFixture.Create("fs-local");
        var fs = await MountAsync(fixture);
        _ = fixture.WriteText("a.txt", "hi");

        var info = await fs.LstatAsync("a.txt");
        Assert.NotNull(info);
        Assert.Equal(FsPathEntryType.File, info.Type);
        Assert.Equal(2, info.Size);

        Assert.Null(await fs.LstatAsync("missing.txt"));

        // ⚠️ 空路径是**非法**而不是"缺席"：一个空路径从来不是"文件不在"。
        var error = await Assert.ThrowsAsync<FsError>(() => fs.LstatAsync("   "));
        Assert.Equal("FS_NOT_FOUND", error.Code);
    }

    // ── 读 ───────────────────────────────────────────────────────────────────

    [Fact]
    public async Task T2298ReadsWholeTextStreamsTheSameTextAndRejectsNonText()
    {
        using var fixture = FileSystemFixture.Create("fs-local");
        var fs = await MountAsync(fixture);
        _ = fixture.WriteText("a.txt", "one\ntwo");
        var target = await fs.ResolveAsync("a.txt");

        Assert.Equal("one\ntwo", await fs.ReadTextAsync(target));

        var streamed = new StringBuilder();
        await foreach (var chunk in await fs.StreamTextAsync(target))
        {
            _ = streamed.Append(chunk);
        }

        Assert.Equal("one\ntwo", streamed.ToString());

        // 二进制（NUL 采样）与非普通文件都必须拒绝，而不是返回坏文本。
        _ = fixture.WriteBytes("b.bin", [0x68, 0x00, 0x69]);
        var binaryTarget = await fs.ResolveAsync("b.bin");
        var binary = await Assert.ThrowsAsync<FsError>(() => fs.ReadTextAsync(binaryTarget));
        Assert.Equal("FS_NOT_TEXT", binary.Code);

        var directoryTarget = await fs.ResolveAsync(".");
        var directory = await Assert.ThrowsAsync<FsError>(() => fs.ReadTextAsync(directoryTarget));
        Assert.Equal("FS_NOT_REGULAR_FILE", directory.Code);
    }

    [Fact]
    public async Task T2299ReadsRawBytesAndEnforcesTheInclusiveCap()
    {
        using var fixture = FileSystemFixture.Create("fs-local");
        var fs = await MountAsync(fixture);
        _ = fixture.WriteBytes("a.bin", [0x00, 0x01, 0x02]);
        var target = await fs.ResolveAsync("a.bin");

        // 原始字节：不解码、不做 NUL 拒绝。
        Assert.Equal(new byte[] { 0x00, 0x01, 0x02 }, await fs.ReadBytesAsync(target, null, 3));

        // 帽是**闭区间**的：正好 3 字节在 maxBytes=3 下必须成功。
        Assert.Equal(3, (await fs.ReadBytesAsync(target, null, 3)).Length);

        var tooLarge = await Assert.ThrowsAsync<FsError>(() => fs.ReadBytesAsync(target, null, 2));
        Assert.Equal("FS_TOO_LARGE", tooLarge.Code);
    }

    [Fact]
    public async Task T2300ReadsAWindowShorteningAtTheEndAndEmptyPastIt()
    {
        using var fixture = FileSystemFixture.Create("fs-local");
        var fs = await MountAsync(fixture);
        _ = fixture.WriteText("a.bin", "hello");
        var target = await fs.ResolveAsync("a.bin");

        Assert.Equal("ell"u8.ToArray(), await fs.ReadByteRangeAsync(target, new FsByteRange(1, 3)));
        Assert.Equal("lo"u8.ToArray(), await fs.ReadByteRangeAsync(target, new FsByteRange(3, 10)));

        // 偏移落在末尾之后是**空**，不是错误。
        Assert.Empty(await fs.ReadByteRangeAsync(target, new FsByteRange(9, 2)));

        // 长度为 0 直接给空，不去碰内容。
        Assert.Empty(await fs.ReadByteRangeAsync(target, new FsByteRange(0, 0)));
    }

    [Fact]
    public async Task T2301ListsChildrenInStableOrderWithResolvedTargets()
    {
        using var fixture = FileSystemFixture.Create("fs-local");
        var fs = await MountAsync(fixture);
        _ = fixture.WriteText("skills/b.md", "bb");
        _ = fixture.WriteText("skills/a.md", "a");
        _ = Directory.CreateDirectory(fixture.PathOf("skills/nested"));

        var entries = await fs.ListDirAsync(await fs.ResolveAsync("skills"));

        Assert.Equal(["a.md", "b.md", "nested"], entries.Select(entry => entry.Name));
        Assert.Equal(FsEntryType.File, entries[0].Type);
        Assert.Equal(FsEntryType.Directory, entries[2].Type);
        Assert.Equal(1, entries[0].Size);

        // 子目标已解析：拿它直接读，不需要再 resolve。
        Assert.Equal("a", await fs.ReadTextAsync(entries[0].Target));

        var missingTarget = await fs.ResolveAsync("nope");
        var missing = await Assert.ThrowsAsync<FsError>(() => fs.ListDirAsync(missingTarget));
        Assert.Equal("FS_NOT_FOUND", missing.Code);

        var notDirectory = await Assert.ThrowsAsync<FsError>(() => fs.ListDirAsync(entries[0].Target));
        Assert.Equal("FS_NOT_DIRECTORY", notDirectory.Code);
    }

    // ── 写 ───────────────────────────────────────────────────────────────────

    [Fact]
    public async Task T2302CreateIfAbsentCreatesAndRejectsAnExistingFile()
    {
        using var fixture = FileSystemFixture.Create("fs-local");
        var fs = await MountAsync(fixture);

        var created = await fs.WriteTextAsync(
            await fs.ResolveAsync("new.txt"),
            "fresh",
            FsWriteIntent.CreateIfAbsent.Instance);

        Assert.Equal(FsWriteOperation.Create, created.Operation);
        Assert.Null(created.Before);
        Assert.Equal("fresh", created.After);
        Assert.Equal("fresh", File.ReadAllText(fixture.PathOf("new.txt")));

        // 已存在 ⇒ 盲覆盖被拒（必须先读）。
        var existingTarget = await fs.ResolveAsync("new.txt");
        var refused = await Assert.ThrowsAsync<FsError>(
            () => fs.WriteTextAsync(existingTarget, "clobber", FsWriteIntent.CreateIfAbsent.Instance));
        Assert.Equal("FS_NOT_OBSERVED", refused.Code);

        // ⚠️ 这一支的判定归**下层**（`LocalFsWrite` 的受保护创建），适配器里那道重复的
        //    前置检查在 §664 删掉了：两处写同一条规则时，判据分不清是谁在守
        //    （实测：删掉适配器那段，本判据照样绿）。这里保留整条链的观察，
        //    外加措辞——"without reading it first"说的是"你没读过它"，不是"它已经在那儿了"。
        Assert.Contains("without reading it first", refused.Message, StringComparison.Ordinal);
        Assert.Equal("fresh", File.ReadAllText(fixture.PathOf("new.txt")));
    }

    [Fact]
    public async Task T2303ReplaceIfVersionGuardsTheObservedVersion()
    {
        using var fixture = FileSystemFixture.Create("fs-local");
        var fs = await MountAsync(fixture);
        _ = fixture.WriteText("a.txt", "v1");
        var target = await fs.ResolveAsync("a.txt");
        var observed = (await fs.StatAsync(target))!.Version;

        var replaced = await fs.WriteTextAsync(target, "v2", new FsWriteIntent.ReplaceIfVersion(observed));
        Assert.Equal(FsWriteOperation.Update, replaced.Operation);
        Assert.Equal("v1", replaced.Before);
        Assert.Equal("v2", File.ReadAllText(fixture.PathOf("a.txt")));

        // 用旧版本再写一次 ⇒ 过期；文件保持 v2。
        var stale = await Assert.ThrowsAsync<FsError>(
            () => fs.WriteTextAsync(target, "v3", new FsWriteIntent.ReplaceIfVersion(observed)));
        Assert.Equal("FS_STALE_VERSION", stale.Code);
        Assert.Equal("v2", File.ReadAllText(fixture.PathOf("a.txt")));

        // 目标被删掉之后仍是过期（**不会**被重新创建出来）。
        File.Delete(fixture.PathOf("a.txt"));
        var gone = await Assert.ThrowsAsync<FsError>(
            () => fs.WriteTextAsync(target, "v4", new FsWriteIntent.ReplaceIfVersion(observed)));
        Assert.Equal("FS_STALE_VERSION", gone.Code);
        Assert.False(File.Exists(fixture.PathOf("a.txt")));
    }

    [Fact]
    public async Task T2304RejectsWritingOntoADirectoryAndReportsTheDiffBasis()
    {
        using var fixture = FileSystemFixture.Create("fs-local");
        var fs = await MountAsync(fixture);
        _ = Directory.CreateDirectory(fixture.PathOf("dir"));

        var directoryPath = await fs.ResolveAsync("dir");
        var notFile = await Assert.ThrowsAsync<FsError>(
            () => fs.WriteTextAsync(directoryPath, "x"));
        Assert.Equal("FS_NOT_REGULAR_FILE", notFile.Code);

        // 创建：没有 before；覆盖：before 是旧内容。
        var create = await fs.WriteTextAsync(await fs.ResolveAsync("a.txt"), "one");
        Assert.Null(create.Before);

        var update = await fs.WriteTextAsync(await fs.ResolveAsync("a.txt"), "two");
        Assert.Equal("one", update.Before);
        Assert.Equal("two", update.After);
    }

    [Fact]
    public async Task T2305AnOverwriteOfABinaryPriorFileReportsNoBasisAndStillSucceeds()
    {
        using var fixture = FileSystemFixture.Create("fs-local");
        var fs = await MountAsync(fixture);
        _ = fixture.WriteBytes("a.bin", [0x68, 0x00, 0x69]);

        var outcome = await fs.WriteTextAsync(await fs.ResolveAsync("a.bin"), "text now");

        // ⚠️ 差异基线是**展示用**的：拿不到就 before=null，写入照常成功。
        //    因为拿不到差异而让写入失败，等于"报告不了变化所以不许改"。
        Assert.Null(outcome.Before);
        Assert.Equal("text now", outcome.After);
        Assert.Equal("text now", File.ReadAllText(fixture.PathOf("a.bin")));
    }

    // ── 编辑 ─────────────────────────────────────────────────────────────────

    [Fact]
    public async Task T2306AppliesALiteralEditAtTheMatchingVersionAndChecksStaleFirst()
    {
        using var fixture = FileSystemFixture.Create("fs-local");
        var fs = await MountAsync(fixture);
        _ = fixture.WriteText("a.txt", "hello world");
        var target = await fs.ResolveAsync("a.txt");
        var observed = (await fs.StatAsync(target))!.Version;

        var edited = await fs.EditTextAsync(
            target,
            new FsEditRequest("world", "there", ReplaceAll: false),
            new FsVersionGuard(observed));

        Assert.Equal("hello world", edited.Before);
        Assert.Equal("hello there", edited.After);
        Assert.Equal("hello there", File.ReadAllText(fixture.PathOf("a.txt")));

        // ⚠️ 用**旧版本**再编辑 ⇒ FS_STALE_VERSION，而且**在字面量匹配之前**判：
        //    否则会报"找不到"，把人引向"改成更精确的 old_string"，而该做的是重读。
        // ⚠️ 用过期的 oldString 必须**在当前内容里匹配不到**：否则"先匹配、后比版本"
        //    也能走到 FS_STALE_VERSION（匹配成功一次、再比版本），判据就分辨不出顺序（实测）。
        var stale = await Assert.ThrowsAsync<FsError>(
            () => fs.EditTextAsync(target, new FsEditRequest("absent-text", "x", false), new FsVersionGuard(observed)));
        Assert.Equal("FS_STALE_VERSION", stale.Code);
        Assert.Equal("hello there", File.ReadAllText(fixture.PathOf("a.txt")));
    }

    [Fact]
    public async Task T2307ReportsLiteralMatchCodesAndHonorsReplaceAll()
    {
        using var fixture = FileSystemFixture.Create("fs-local");
        var fs = await MountAsync(fixture);
        _ = fixture.WriteText("a.txt", "x x x");
        var target = await fs.ResolveAsync("a.txt");

        var absent = await Assert.ThrowsAsync<FsError>(
            () => fs.EditTextAsync(target, new FsEditRequest("nope", "y", false)));
        Assert.Equal("FS_EDIT_NOT_FOUND", absent.Code);

        var ambiguous = await Assert.ThrowsAsync<FsError>(
            () => fs.EditTextAsync(target, new FsEditRequest("x", "y", false)));
        Assert.Equal("FS_AMBIGUOUS_EDIT", ambiguous.Code);

        // 空 oldString 也是"找不到"（上游同一支）。
        var empty = await Assert.ThrowsAsync<FsError>(
            () => fs.EditTextAsync(target, new FsEditRequest(string.Empty, "y", false)));
        Assert.Equal("FS_EDIT_NOT_FOUND", empty.Code);

        var all = await fs.EditTextAsync(target, new FsEditRequest("x", "y", ReplaceAll: true));
        Assert.Equal(3, all.After.Count(c => c == 'y'));
        Assert.Equal("y y y", File.ReadAllText(fixture.PathOf("a.txt")));
    }

    [Fact]
    public async Task T2308ConcurrentGuardedWritesLeaveExactlyOneWinner()
    {
        using var fixture = FileSystemFixture.Create("fs-local");
        var fs = await MountAsync(fixture);
        _ = fixture.WriteText("a.txt", "v1");
        var target = await fs.ResolveAsync("a.txt");
        var observed = (await fs.StatAsync(target))!.Version;

        // 两次并发、同一个观测版本：一个赢，另一个看到新版本被判过期。
        // ⚠️ 这条靠的是逐目标 FIFO 锁把"读→比守卫→写"串起来；没有锁，两个都可能通过守卫。
        var results = await Task.WhenAll(
            Attempt(() => fs.WriteTextAsync(target, "A", new FsWriteIntent.ReplaceIfVersion(observed))),
            Attempt(() => fs.WriteTextAsync(target, "B", new FsWriteIntent.ReplaceIfVersion(observed))));

        Assert.Equal(1, results.Count(ok => ok));
        Assert.Equal(1, results.Count(ok => !ok));
        Assert.Equal(
            results[0] ? "A" : "B",
            File.ReadAllText(fixture.PathOf("a.txt")));

        static async Task<bool> Attempt(Func<Task> operation)
        {
            try
            {
                await operation();
                return true;
            }
            catch (FsError)
            {
                return false;
            }
        }
    }

    [Fact]
    public async Task T2309ASuccessfulEditRefreshesTheVersionForAnImmediateFollowUp()
    {
        using var fixture = FileSystemFixture.Create("fs-local");
        var fs = await MountAsync(fixture);
        var target = await fs.ResolveAsync("a.txt");

        // ⚠️ 这个文件**本来不存在**：createIfAbsent 才会真的创建；文件已存在时它按设计拒绝。
        var first = await fs.WriteTextAsync(target, "one", FsWriteIntent.CreateIfAbsent.Instance);

        // 守卫用**这一次写入返回的版本** ⇒ 紧跟的编辑不需要重读。
        var second = await fs.EditTextAsync(
            target,
            new FsEditRequest("one", "two", false),
            new FsVersionGuard(first.Version));

        Assert.Equal("two", second.After);
        Assert.Equal("two", File.ReadAllText(fixture.PathOf("a.txt")));
    }
}
