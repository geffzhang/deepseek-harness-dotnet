namespace Dsh.Session.Persistence.Jsonl.Tests;

using Dsh.Session;
using Dsh.Session.Persistence;

/// <summary>
/// 目录发现（上游 <c>index.ts</c> 的 <c>resolveGenerationInDirectory</c> / <c>findLog</c> /
/// <c>listProjectDirs</c> / <c>listSessionDirs</c> / <c>readFirstLine</c> / <c>readFirstZstdLine</c>
/// / <c>assertStoredIdentity</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>这一层的错几乎都不会崩，只会"选错一份"。</b> 选低了世代 → 读到旧日志然后说它损坏；
/// 反向编码被忽略 → 用户以为会话丢了；平铺布局被跳过 → 会话全都不见了而磁盘上什么都有。
/// 所以每条用例都断言**选中的/被拒的那个路径**，不断言"没抛"。
/// </para>
/// <para>
/// 上游对应的用例散在 <c>jsonl.spec.ts</c> 的 immutable-generations 组与 edge-cases 组里
/// （`selects v1 from a v0/v1 directory…`、`rejects the obsolete flat-file layout…`、
/// `list discovers sessions across multiple project directories`、`open and list reject one id
/// materialized in multiple project directories`）。这里把判据面下沉到发现层本身。
/// </para>
/// </remarks>
public sealed class JsonlDiscoveryTests
{
    private static JsonlDiscovery Discovery(string root, JsonlCompression compression = JsonlCompression.None) =>
        new(JsonlPhysicalFileSystem.Instance, root, compression);

    private static string GenerationName(int version, JsonlCompression compression = JsonlCompression.None) =>
        JsonlNaming.GenerationLogFilename(version, compression);

    /// <summary>造一个会话目录并放一份指定世代的日志。</summary>
    private static string SeedGeneration(
        string root,
        string project,
        string id,
        int version,
        JsonlCompression compression = JsonlCompression.None,
        string content = "{\"type\":\"session\"}\n")
    {
        var dir = Path.Combine(root, project, JsonlPaths.EncodeSegment(id));
        _ = Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, GenerationName(version, compression));
        File.WriteAllText(path, content);
        return path;
    }

    [Fact]
    public async Task ResolvesTheHighestGenerationInADirectory()
    {
        using var root = GenerationTempRoot.Create();
        var dir = Path.Combine(root.Path, "proj", "s");
        _ = Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, GenerationName(3)), "v3\n");
        var newest = Path.Combine(dir, GenerationName(4));
        File.WriteAllText(newest, "v4\n");

        var selected = await Discovery(root.Path).ResolveGenerationInDirectoryAsync(dir);

        Assert.NotNull(selected);
        Assert.Equal(newest, selected.SourcePath);
        Assert.Equal(4, selected.SourceVersion);
        Assert.Equal(Path.Combine(dir, GenerationName(4)), selected.CurrentPath);
    }

    [Fact]
    public async Task IgnoresNamesThatAreNotCanonicalGenerations()
    {
        using var root = GenerationTempRoot.Create();
        var dir = Path.Combine(root.Path, "proj", "s");
        _ = Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, GenerationName(4)), "v4\n");
        // 锁文件与暂存文件都在同一个目录里：它们不是世代，必须被跳过。
        File.WriteAllText(Path.Combine(dir, "session.lock"), string.Empty);
        File.WriteAllText(Path.Combine(dir, "session.v4.jsonl.deadbeef.tmp"), "x");

        var selected = await Discovery(root.Path).ResolveGenerationInDirectoryAsync(dir);

        Assert.NotNull(selected);
        Assert.EndsWith(GenerationName(4), selected.SourcePath, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ReturnsNullForAnAbsentSessionDirectory()
    {
        using var root = GenerationTempRoot.Create();

        var selected = await Discovery(root.Path)
            .ResolveGenerationInDirectoryAsync(Path.Combine(root.Path, "proj", "gone"));

        // 目录不在 = "还没物化"，是正常状态，不是失败。
        Assert.Null(selected);
    }

    [Fact]
    public async Task RejectsAnOppositeEncodingGeneration()
    {
        using var root = GenerationTempRoot.Create();
        var dir = Path.Combine(root.Path, "proj", "s");
        _ = Directory.CreateDirectory(dir);
        var foreign = Path.Combine(dir, GenerationName(4, JsonlCompression.Zstd));
        File.WriteAllText(foreign, "zstd bytes");

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Discovery(root.Path, JsonlCompression.None).ResolveGenerationInDirectoryAsync(dir));

        // 忽略它会让这个会话"看起来不存在"，而磁盘上明明有一份——必须点名那个文件。
        Assert.Contains(foreign, failure.Message, StringComparison.Ordinal);
        Assert.Contains("configured for compression \"none\"", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task FindsTheUniqueGenerationAcrossProjectDirectories()
    {
        using var root = GenerationTempRoot.Create();
        var seeded = SeedGeneration(root.Path, "proj-a", "s", 4);
        _ = Directory.CreateDirectory(Path.Combine(root.Path, "proj-b"));

        var selected = await Discovery(root.Path).FindLogAsync(new SessionId("s"));

        Assert.NotNull(selected);
        Assert.Equal(seeded, selected.SourcePath);
    }

    [Fact]
    public async Task RejectsADuplicateIdAcrossProjectDirectories()
    {
        using var root = GenerationTempRoot.Create();
        _ = SeedGeneration(root.Path, "proj-a", "s", 4);
        _ = SeedGeneration(root.Path, "proj-b", "s", 4);

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Discovery(root.Path).FindLogAsync(new SessionId("s")));

        // 一个 id 落在两个项目里时"读哪份"没有正确答案：随便选一份会让两边各看到半段历史。
        Assert.Contains("appears in multiple project directories", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RejectsTheObsoleteFlatFileLayoutOnATargetedLookup()
    {
        using var root = GenerationTempRoot.Create();
        var project = Path.Combine(root.Path, "proj-a");
        _ = Directory.CreateDirectory(project);
        var flat = Path.Combine(project, JsonlPaths.EncodeSegment("s") + JsonlNaming.LogSuffix(JsonlCompression.None));
        File.WriteAllText(flat, "{}");

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Discovery(root.Path).FindLogAsync(new SessionId("s")));

        Assert.Contains("unsupported flat-file layout", failure.Message, StringComparison.Ordinal);
        Assert.Contains(flat, failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RejectsTheObsoleteFlatFileLayoutWhileListingSessionDirectories()
    {
        using var root = GenerationTempRoot.Create();
        var project = Path.Combine(root.Path, "proj-a");
        _ = Directory.CreateDirectory(Path.Combine(project, "kept"));
        File.WriteAllText(Path.Combine(project, "loose.jsonl.zstd"), "x");

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Discovery(root.Path).ListSessionDirsAsync(project));

        // 当"不认识的条目"跳过的症状是"会话全都不见了"——所以必须拒，而不是忽略。
        Assert.Contains("flat-file layout", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ListsOnlyDirectoriesUnderTheRootAndUnderAProject()
    {
        using var root = GenerationTempRoot.Create();
        _ = Directory.CreateDirectory(Path.Combine(root.Path, "proj-a", "s1"));
        _ = Directory.CreateDirectory(Path.Combine(root.Path, "proj-b"));
        File.WriteAllText(Path.Combine(root.Path, "notes.txt"), "x");
        File.WriteAllText(Path.Combine(root.Path, "proj-a", "README"), "x");

        var discovery = Discovery(root.Path);
        var projects = await discovery.ListProjectDirsAsync();
        var sessions = await discovery.ListSessionDirsAsync(Path.Combine(root.Path, "proj-a"));

        Assert.Equal(2, projects.Count);
        Assert.Equal(["proj-a", "proj-b"], projects.Select(Path.GetFileName).Order(StringComparer.Ordinal));
        var only = Assert.Single(sessions);
        Assert.Equal("s1", Path.GetFileName(only));
    }

    [Fact]
    public async Task ReadsAFirstLineLongerThanOneChunk()
    {
        using var root = GenerationTempRoot.Create();
        var path = root.At("log.jsonl");
        var longLine = new string('x', 20_000) + "END";
        await File.WriteAllTextAsync(path, longLine + "\nsecond\n");

        var first = await Discovery(root.Path).ReadFirstLineAsync(path);

        // 8KB 一块地读：第一行跨了三块，拼接之后必须逐字相等。
        Assert.Equal(longLine, first);
    }

    [Fact]
    public async Task ReturnsNullWhenThereIsNoCompleteFirstLine()
    {
        using var root = GenerationTempRoot.Create();
        var empty = root.At("empty.jsonl");
        await File.WriteAllTextAsync(empty, string.Empty);
        var torn = root.At("torn.jsonl");
        await File.WriteAllTextAsync(torn, "no newline at all");

        var discovery = Discovery(root.Path);

        // 没有完整的头 = 读不到头。这不是损坏，是"这份文件还没有头"。
        Assert.Null(await discovery.ReadFirstLineAsync(empty));
        Assert.Null(await discovery.ReadFirstLineAsync(torn));
    }

    [Fact]
    public async Task ReadsTheHeaderLineOutOfAZstdFrame()
    {
        using var root = GenerationTempRoot.Create();
        var path = root.At("log.jsonl.zstd");
        // 真实产物是**两帧**：头一帧、正文一帧（见 `JsonlAppendPath.EncodeMaterialization`）。
        var headerFrame = JsonlZstdCodec.CompressFrame("{\"type\":\"session\"}\n");
        var bodyFrame = JsonlZstdCodec.CompressFrame("{\"type\":\"turn/start\"}\n");
        await File.WriteAllBytesAsync(path, [.. headerFrame, .. bodyFrame]);

        var line = await Discovery(root.Path, JsonlCompression.Zstd).ReadFirstZstdLineAsync(path);

        // 只解第一帧：后面的事件一个字节都不该被解。
        Assert.Equal("{\"type\":\"session\"}", line);
    }

    [Fact]
    public async Task RejectsAZstdHeaderFrameThatIsNotExactlyOneLine()
    {
        using var root = GenerationTempRoot.Create();
        var path = root.At("log.jsonl.zstd");
        // 头与正文压进**同一帧**：读路径靠"头单独一帧"把两者分开解码，这种产物必须报损坏。
        var frame = JsonlZstdCodec.CompressFrame("{\"type\":\"session\"}\n{\"type\":\"turn/start\"}\n");
        await File.WriteAllBytesAsync(path, frame);

        var failure = await Assert.ThrowsAsync<SessionPersistenceCorruptionException>(
            () => Discovery(root.Path, JsonlCompression.Zstd).ReadFirstZstdLineAsync(path));

        Assert.Contains("header frame failed validation", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RejectsAStoredIdentityThatDoesNotMatchTheRequestedId()
    {
        using var root = GenerationTempRoot.Create();
        var header = new SessionHeader
        {
            Id = new SessionId("stored"),
            CreatedAt = 1,
            Cwd = "/work",
            IsSeeded = false,
        };

        var failure = await Assert.ThrowsAsync<SessionPersistenceCorruptionException>(
            () => Discovery(root.Path).AssertStoredIdentityAsync(
                Path.Combine(root.Path, "any"),
                4,
                header,
                new SessionId("requested")));

        Assert.Contains("does not match header id", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RejectsAPathThatTheHeaderIdentityDoesNotIdentify()
    {
        using var root = GenerationTempRoot.Create();
        var header = new SessionHeader
        {
            Id = new SessionId("s"),
            CreatedAt = 1,
            Cwd = "/work",
            IsSeeded = false,
        };
        var elsewhere = Path.Combine(root.Path, "somewhere-else.jsonl");
        File.WriteAllText(elsewhere, "{}\n");
        // 头里的 cwd 指向 /work，而这份文件落在另一个项目目录下：身份对不上。
        var expected = JsonlPaths.GenerationLogPath(root.Path, "/work", "s", 4, JsonlCompression.None);
        _ = Directory.CreateDirectory(Path.GetDirectoryName(expected)!);
        File.WriteAllText(expected, "{}\n");

        var failure = await Assert.ThrowsAsync<SessionPersistenceCorruptionException>(
            () => Discovery(root.Path).AssertStoredIdentityAsync(elsewhere, 4, header, new SessionId("s")));

        Assert.Contains("and cwd identify", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AcceptsTheSameFileSpelledTwoWays()
    {
        using var root = GenerationTempRoot.Create();
        var header = new SessionHeader
        {
            Id = new SessionId("s"),
            CreatedAt = 1,
            Cwd = "/work",
            IsSeeded = false,
        };
        var expected = JsonlPaths.GenerationLogPath(root.Path, "/work", "s", 4, JsonlCompression.None);
        _ = Directory.CreateDirectory(Path.GetDirectoryName(expected)!);
        File.WriteAllText(expected, "{}\n");

        // 同一份文件、同一种拼法：身份自洽，不该被当成损坏。
        await Discovery(root.Path).AssertStoredIdentityAsync(expected, 4, header, new SessionId("s"));
    }

    [Fact]
    public async Task RefusesAUsableRootCheckOnlyForMissingRoots()
    {
        using var root = GenerationTempRoot.Create();
        var absent = Path.Combine(root.Path, "not-yet");

        // 根目录还没建是正常的（第一次物化才建），不是失败。
        await Discovery(absent).AssertUsableRootAsync();
        await Discovery(root.Path).AssertUsableRootAsync();
    }
}
