namespace Dsh.Tools.Tests;

using System.Text;

using Dsh.Cordis;

/// <summary>
/// <c>ctx.fs</c> 这套服务定义（上游 <c>packages/fs/fs/src/index.ts</c> 的
/// <c>abstract class FileSystem</c>；判据 <c>tests/service.spec.ts</c> 的 13 条）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 本片只落依赖 <c>Context</c> 的那 10 条。</b> 同包判据另有 3 条纯函数档
/// （两个品牌与 <c>FsError</c>）已在 §466 落地，**不重复**。
/// </para>
/// <para>
/// <b>⚠️ 判据用最小 fake 驱动</b>（上游 <c>FakeFileSystem</c> 同形）：它实现抽象方法，
/// 于是判据钉的是**抽象层的契约**——「provider 必须遵守什么」，不是某个具体后端的实现。
/// </para>
/// </remarks>
public sealed class FileSystemServiceTests
{
    /// <summary>一个内存里的最小后端（等价于上游 <c>FakeFileSystem</c>）。</summary>
    private sealed class FakeFileSystem : FileSystem
    {
        /// <summary>内存文件表：目标键 → 文本内容。</summary>
        public Dictionary<string, string> Files { get; } = new(StringComparer.Ordinal);

        /// <inheritdoc/>
        public override Task<FsTarget> ResolveAsync(string path, string? cwd, CancellationToken signal) =>
            Task.FromResult(new FsTarget(FsVocabulary.TargetKey(path), path));

        /// <inheritdoc/>
        public override string ProcessPath(FsTarget target) => target.TargetKey.Value;

        /// <inheritdoc/>
        public override string FileUrl(FsTarget target) =>
            $"file:///{Uri.EscapeDataString(target.TargetKey.Value)}";

        /// <inheritdoc/>
        public override bool Contains(FsTarget parent, FsTarget child) =>
            parent.TargetKey.Value == child.TargetKey.Value
            || child.TargetKey.Value.StartsWith($"{parent.TargetKey.Value}/", StringComparison.Ordinal);

        /// <inheritdoc/>
        public override Task<FsInfo?> StatAsync(FsTarget target, CancellationToken signal) =>
            Task.FromResult(Files.TryGetValue(target.TargetKey.Value, out var content)
                ? new FsInfo(FsVocabulary.Version("v1"), FsEntryType.File, content.Length)
                : (FsInfo?)null);

        /// <inheritdoc/>
        public override Task<FsPathInfo?> LStatAsync(string path, string? cwd, CancellationToken signal) =>
            Task.FromResult(Files.TryGetValue(path, out var content)
                ? new FsPathInfo(FsVocabulary.Version("v1"), FsPathType.File, content.Length)
                : (FsPathInfo?)null);

        /// <inheritdoc/>
        public override Task<string> ReadTextAsync(FsTarget target, CancellationToken signal) =>
            Files.TryGetValue(target.TargetKey.Value, out var content)
                ? Task.FromResult(content)
                : throw new FsError($"not found: {target.DisplayPath}", "FS_NOT_FOUND");

        /// <inheritdoc/>
        public override async IAsyncEnumerable<string> StreamTextAsync(
            FsTarget target, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken signal)
        {
            var content = await ReadTextAsync(target, signal).ConfigureAwait(false);
            yield return content;
        }

        /// <inheritdoc/>
        public override async Task<byte[]> ReadBytesAsync(FsTarget target, int maxBytes, CancellationToken signal)
        {
            var bytes = Encoding.UTF8.GetBytes(await ReadTextAsync(target, signal).ConfigureAwait(false));
            if (bytes.Length > maxBytes)
            {
                throw new FsError($"too large: {target.DisplayPath}", "FS_TOO_LARGE");
            }

            return bytes;
        }

        /// <inheritdoc/>
        public override async Task<byte[]> ReadByteRangeAsync(
            FsTarget target, long offset, int length, CancellationToken signal)
        {
            var bytes = Encoding.UTF8.GetBytes(await ReadTextAsync(target, signal).ConfigureAwait(false));
            if (offset >= bytes.Length)
            {
                return [];
            }

            var take = (int)Math.Min(length, bytes.Length - offset);
            return bytes.AsSpan((int)offset, take).ToArray();
        }

        /// <inheritdoc/>
        public override Task<IReadOnlyList<FsDirEntry>> ListDirAsync(
            FsTarget target, CancellationToken signal)
        {
            if (target.TargetKey.Value != "skills")
            {
                throw new FsError($"not a directory: {target.DisplayPath}", "FS_NOT_DIRECTORY");
            }

            IReadOnlyList<FsDirEntry> entries =
            [
                new FsDirEntry(
                    "alpha.md",
                    FsEntryType.File,
                    new FsTarget(FsVocabulary.TargetKey("skills/alpha.md"), "skills/alpha.md"),
                    FsVocabulary.Version("v1"),
                    2),
            ];
            return Task.FromResult(entries);
        }
    }

    private static FileSystem Mounted(FakeFileSystem? fs = null, IEffectHandle? handle = null)
    {
        _ = handle;
        return fs ?? new FakeFileSystem();
    }

    private static FileSystem? ServiceOf(Context ctx) =>
        ctx.Get<FileSystem>(FileSystem.ServiceName, strict: false);

    /// <summary>一比一 <c>:88</c>：挂成 <c>ctx.fs</c> 并服务原语。</summary>
    [Fact]
    public async Task RegistersAsTheFsServiceAndServesThePrimitives()
    {
        var ctx = new Context();
        var fake = new FakeFileSystem();
        _ = FileSystem.Mount(ctx, fake);

        var mounted = ServiceOf(ctx);
        Assert.Same(fake, mounted);

        fake.Files["a.txt"] = "hi";
        var target = await mounted!.ResolveAsync("a.txt", null, CancellationToken.None);

        Assert.Equal(FsEntryType.File, (await mounted.StatAsync(target, CancellationToken.None))?.Type);
        Assert.Equal("hi", await mounted.ReadTextAsync(target, CancellationToken.None));
    }

    /// <summary>一比一 <c>:101</c>：第二个实现被拒（一个上下文一个服务）。</summary>
    [Fact]
    public void RejectsASecondImplementation()
    {
        var ctx = new Context();
        _ = FileSystem.Mount(ctx, new FakeFileSystem());

        Assert.Throws<InvalidOperationException>(() => FileSystem.Mount(ctx, new FakeFileSystem()));
    }

    /// <summary>一比一 <c>:107</c>：提供者 fiber 被释放时摘掉服务。</summary>
    [Fact]
    public async Task RemovesTheServiceWhenTheProvidingFiberIsDisposed()
    {
        var ctx = new Context();
        var handle = FileSystem.Mount(ctx, new FakeFileSystem());
        Assert.NotNull(ServiceOf(ctx));

        await handle.DisposeAsync();

        Assert.Null(ServiceOf(ctx));
    }

    /// <summary>一比一 <c>:115</c>：<c>streamText</c> 逐块拼出的文本与 <c>readText</c> 相同。</summary>
    [Fact]
    public async Task StreamTextYieldsTheSameTextReadTextReturns()
    {
        var ctx = new Context();
        var fake = new FakeFileSystem();
        _ = FileSystem.Mount(ctx, fake);
        fake.Files["a.txt"] = "one\ntwo";

        var target = await fake.ResolveAsync("a.txt", null, CancellationToken.None);
        var streamed = new StringBuilder();
        await foreach (var chunk in fake.StreamTextAsync(target, CancellationToken.None))
        {
            _ = streamed.Append(chunk);
        }

        Assert.Equal(await fake.ReadTextAsync(target, CancellationToken.None), streamed.ToString());
    }

    /// <summary>
    /// 一比一 <c>:126</c>：<c>readByteRange</c> 返回窗口，末尾短一些、越界为空。
    /// </summary>
    [Fact]
    public async Task ReadByteRangeReturnsTheWindowShorterAtTheEndAndEmptyPastIt()
    {
        var ctx = new Context();
        var fake = new FakeFileSystem();
        _ = FileSystem.Mount(ctx, fake);
        fake.Files["a.bin"] = "hello";

        var target = await fake.ResolveAsync("a.bin", null, CancellationToken.None);

        Assert.Equal(
            Encoding.UTF8.GetBytes("ell"),
            await fake.ReadByteRangeAsync(target, 1, 3, CancellationToken.None));
        Assert.Equal(
            Encoding.UTF8.GetBytes("lo"),
            await fake.ReadByteRangeAsync(target, 3, 10, CancellationToken.None));
        Assert.Empty(await fake.ReadByteRangeAsync(target, 9, 2, CancellationToken.None));
    }

    /// <summary>一比一 <c>:139</c>：<c>readBytes</c> 返回原始内容，并以上限拒绝（<c>FS_TOO_LARGE</c>）。</summary>
    [Fact]
    public async Task ReadBytesReturnsRawContentAndEnforcesTheByteCap()
    {
        var ctx = new Context();
        var fake = new FakeFileSystem();
        _ = FileSystem.Mount(ctx, fake);
        fake.Files["a.bin"] = "hi";

        var target = await fake.ResolveAsync("a.bin", null, CancellationToken.None);

        Assert.Equal(Encoding.UTF8.GetBytes("hi"), await fake.ReadBytesAsync(target, 2, CancellationToken.None));

        var error = await Assert.ThrowsAsync<FsError>(
            () => fake.ReadBytesAsync(target, 1, CancellationToken.None));
        Assert.Equal("FS_TOO_LARGE", error.Code);
    }

    /// <summary>一比一 <c>:151</c>：provider 不支持观察时拒绝 watch（<c>FS_IO_ERROR</c>）。</summary>
    [Fact]
    public async Task RejectsWatchingWhenAProviderDoesNotImplementObservation()
    {
        var ctx = new Context();
        var fake = new FakeFileSystem();
        _ = FileSystem.Mount(ctx, fake);

        var target = await fake.ResolveAsync("a.txt", null, CancellationToken.None);

        var error = await Assert.ThrowsAsync<FsError>(
            () => fake.WatchAsync(target, _ => { }, CancellationToken.None));
        Assert.Equal("FS_IO_ERROR", error.Code);
    }

    /// <summary>一比一 <c>:160</c>：<c>listDir</c> 返回子项目标，且不读文件内容。</summary>
    [Fact]
    public async Task ListDirReturnsChildEntryTargetsWithoutReadingFileContent()
    {
        var ctx = new Context();
        var fake = new FakeFileSystem();
        _ = FileSystem.Mount(ctx, fake);

        var entries = await fake.ListDirAsync(
            await fake.ResolveAsync("skills", null, CancellationToken.None),
            CancellationToken.None);

        var entry = Assert.Single(entries);
        Assert.Equal("alpha.md", entry.Name);
        Assert.Equal(FsEntryType.File, entry.Type);
        Assert.Equal("skills/alpha.md", entry.Target.TargetKey.Value);
        Assert.Equal("skills/alpha.md", entry.Target.DisplayPath);
        Assert.Equal(2, entry.Size);
        Assert.Equal("v1", entry.Version?.Value);

        // 「不读文件内容」：文件表里根本没有这个文件，仍然能列出它。
        Assert.DoesNotContain("skills/alpha.md", fake.Files.Keys);
    }

    /// <summary>一比一 <c>:178</c>：目标缺席时 <c>stat</c> 返回 null。</summary>
    [Fact]
    public async Task StatReturnsNullForAnAbsentTarget()
    {
        var ctx = new Context();
        var fake = new FakeFileSystem();
        _ = FileSystem.Mount(ctx, fake);

        var target = await fake.ResolveAsync("missing.txt", null, CancellationToken.None);

        Assert.Null(await fake.StatAsync(target, CancellationToken.None));
    }

    /// <summary>一比一 <c>:187</c>：<c>lstat</c> 在解析目标之前就返回路径元数据。</summary>
    [Fact]
    public async Task LStatReturnsPathMetadataBeforeResolvingATarget()
    {
        var ctx = new Context();
        var fake = new FakeFileSystem();
        _ = FileSystem.Mount(ctx, fake);
        fake.Files["a.txt"] = "hi";

        var present = await fake.LStatAsync("a.txt", null, CancellationToken.None);
        Assert.Equal("v1", present?.Version.Value);
        Assert.Equal(FsPathType.File, present?.Type);
        Assert.Equal(2, present?.Size);

        Assert.Null(await fake.LStatAsync("missing.txt", null, CancellationToken.None));
    }

    /// <summary>
    /// 甲：基类的三个默认实现——<c>sandboxMode</c> 为空、宿主路径不映射、观察必须明确拒绝。
    /// </summary>
    /// <remarks>
    /// <b>上游这三条只在代码注释里说明、判据没钉。</b> 它们的共同点是「**默认什么都不做，
    /// 但要说清楚**」：一个裸后端不该假装自己能沙箱、能映射宿主路径、能观察——
    /// 假装会让上层把「没能力」当成「没发生」。
    /// </remarks>
    [Fact]
    public async Task TheBaseClassDefaultsAreHonestlyEmpty()
    {
        var fake = new FakeFileSystem();

        Assert.Null(fake.SandboxMode);
        Assert.Null(fake.ProcessPathFromHostPath("/host/path"));

        // 取消信号先于「不支持」检查：已取消的调用不该被当成能力问题。
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => fake.WatchAsync(
                new FsTarget(FsVocabulary.TargetKey("x"), "x"),
                _ => { },
                cts.Token));
    }

    /// <summary>
    /// 乙：<c>Contains</c> 的规范包含关系——同路径算包含、前缀必须是完整段。
    /// </summary>
    /// <remarks>
    /// <b>「前缀必须是完整段」是这条的重点</b>：用裸 <c>StartsWith</c> 判包含会让
    /// <c>skills</c> 包含 <c>skills-evil/x</c>——那是把相邻目录误判成子目录，
    /// 一个典型的越界读入口。
    /// </remarks>
    [Fact]
    public void ContainsTreatsPathSegmentsNotRawPrefixes()
    {
        var fake = new FakeFileSystem();
        var parent = new FsTarget(FsVocabulary.TargetKey("skills"), "skills");

        Assert.True(fake.Contains(parent, parent));
        Assert.True(fake.Contains(parent, new FsTarget(FsVocabulary.TargetKey("skills/a"), "skills/a")));
        Assert.False(fake.Contains(parent, new FsTarget(FsVocabulary.TargetKey("skills-evil/a"), "skills-evil/a")));
    }
}
