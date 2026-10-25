namespace Dsh.Session.Persistence.Jsonl.Tests;

using Dsh.Session;
using Dsh.Session.Format;

/// <summary>
/// 子会话目录事实（上游 <c>catalog-migration.ts</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>这一层是"用当时的读回器读当时的产物"。</b> v3→v4 迁移要把"父会话下面有哪些子会话"
/// 写进目录，而那些子会话的目录描述在 v3 里就得用 v3 的读回器解——用当前读回器解一份 v3
/// 子会话会得到另一套语义（还可能直接拒）。
/// </para>
/// <para>
/// 上游没有独立 spec（它是 `index.ts` 迁移路径的内联步骤）；这里的用例逐条对着它那三段
/// 分支写：读出来收集、读不出来记 unavailable、头对不上立刻抛。
/// </para>
/// </remarks>
public sealed class JsonlCatalogFactsTests
{
    private static SessionHeader Parent(string id = "p") => new()
    {
        Id = new SessionId(id),
        CreatedAt = 1_700_000_000_000,
        Cwd = "/work",
        IsSeeded = false,
    };

    private static SessionHeader Child(string id, string parentId = "p") => new()
    {
        Id = new SessionId(id),
        CreatedAt = 1_700_000_001_000,
        Cwd = "/work",
        ParentSession = new SessionId(parentId),
        IsSubagentOrigin = true,
        DelegationDepth = 1,
        IsSeeded = false,
    };

    private static TurnStartEvent TurnStart(long seq) => new(1) { Seq = new SessionSeq(seq), Time = 1 };

    private static JsonlAppendPath Append(string root) =>
        new(new CatalogGenerationFormatAdapter(), JsonlPhysicalFileSystem.Instance, root, JsonlCompression.None);

    /// <summary>用本仓的写出方造一个 v4 子会话。</summary>
    private static async Task<(SessionHeader Header, string Path)> MaterializeChildAsync(string root, string id)
    {
        var append = Append(root);
        var header = Child(id);
        var materializer = new JsonlMaterializer(
            append,
            new JsonlDiscovery(JsonlPhysicalFileSystem.Instance, root, JsonlCompression.None),
            JsonlPhysicalFileSystem.Instance,
            root,
            JsonlCompression.None);
        await materializer.MaterializeAsync(header, SessionLogOffset.Zero, [TurnStart(0)]);
        return (header, append.LogPathFor(header));
    }

    [Fact]
    public async Task CollectsOneFactPerChild()
    {
        using var root = GenerationTempRoot.Create();
        var first = await MaterializeChildAsync(root.Path, "c1");
        var second = await MaterializeChildAsync(root.Path, "c2");

        var draft = await JsonlCatalogFacts.PrepareAsync(
            new SessionId("p"),
            [first, second],
            JsonlCompression.None);

        Assert.Equal(2, draft.Facts.Count);
        Assert.Empty(draft.Failures);
        Assert.Equal(
            ["c1", "c2"],
            draft.Facts.Select(fact => ((SessionJsonString)fact.Get("childId")!).Value).Order(StringComparer.Ordinal));
        // 每条事实都带着自己的来源路径：迁移时要能把它记进目录。
        Assert.Equal(
            [first.Path, second.Path],
            draft.Facts.Select(fact => ((SessionJsonString)fact.Get("sourcePath")!).Value).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task RecordsAnUnavailableFactWhenAChildCannotBeDecoded()
    {
        using var root = GenerationTempRoot.Create();
        var good = await MaterializeChildAsync(root.Path, "c1");
        // 第二个子会话：文件名合法，内容不是 JSONL。
        var brokenDir = Path.Combine(root.Path, "broken", "c2");
        _ = Directory.CreateDirectory(brokenDir);
        var brokenPath = Path.Combine(brokenDir, JsonlNaming.GenerationLogFilename(4, JsonlCompression.None));
        await File.WriteAllTextAsync(brokenPath, "garbage\n");

        var draft = await JsonlCatalogFacts.PrepareAsync(
            new SessionId("p"),
            [good, (Child("c2"), brokenPath)],
            JsonlCompression.None);

        // 一个坏子会话不该让父会话的迁移崩掉：它记成"描述符数量 0、描述符为空"，错误单独交出去。
        Assert.Equal(2, draft.Facts.Count);
        var failure = Assert.Single(draft.Failures);
        Assert.Equal(brokenPath, failure.Path);
        var unavailable = draft.Facts.Single(fact => ((SessionJsonString)fact.Get("sourcePath")!).Value == brokenPath);
        Assert.Equal("0", factValue(unavailable, "descriptorCount"));
    }

    [Fact]
    public async Task RefusesAChildWhoseFilenameIsNotAGeneration()
    {
        using var root = GenerationTempRoot.Create();
        var path = Path.Combine(root.Path, "weird.jsonl");
        await File.WriteAllTextAsync(path, "{}\n");

        var failure = await Assert.ThrowsAsync<SessionFormatUnsupportedMigrationException>(
            () => JsonlCatalogFacts.PrepareAsync(
                new SessionId("p"),
                [(Child("c1"), path)],
                JsonlCompression.None));

        // 名字都不对 → 连"这是几代的产物"都不知道，不能猜。
        Assert.Contains("unrecognized historical child generation", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RefusesAChildWhoseHeaderNoLongerMatchesTheIndexedHeader()
    {
        using var root = GenerationTempRoot.Create();
        var child = await MaterializeChildAsync(root.Path, "c1");
        // 索引里记的是另一个 parentSession：头与索引对不上 = **源被换过**，不是"读不出来"。
        var stale = child.Header with { ParentSession = new SessionId("someone-else") };

        var failure = await Assert.ThrowsAsync<JsonlGenerationSourceChangedException>(
            () => JsonlCatalogFacts.PrepareAsync(
                new SessionId("p"),
                [(stale, child.Path)],
                JsonlCompression.None));

        Assert.Equal(child.Path, failure.Path);
    }

    [Fact]
    public async Task ValidationFailsOnceAChildRevisionChanges()
    {
        using var root = GenerationTempRoot.Create();
        var child = await MaterializeChildAsync(root.Path, "c1");
        var draft = await JsonlCatalogFacts.PrepareAsync(
            new SessionId("p"),
            [child],
            JsonlCompression.None);

        // 收集之后子会话又被写了：事实已经过时，必须抛而不是拿旧事实去迁移。
        await Append(root.Path).AppendLinesAsync(
            child.Header,
            [new TurnEndEvent(1, new CompletedTurnEnd()) { Seq = new SessionSeq(1), Time = 2 }]);

        var failure = await Assert.ThrowsAsync<JsonlGenerationSourceChangedException>(() => draft.Validate());

        Assert.Equal(child.Path, failure.Path);
    }

    [Fact]
    public async Task ValidationPassesWhileEveryChildIsUntouched()
    {
        using var root = GenerationTempRoot.Create();
        var child = await MaterializeChildAsync(root.Path, "c1");
        var draft = await JsonlCatalogFacts.PrepareAsync(
            new SessionId("p"),
            [child],
            JsonlCompression.None);

        await draft.Validate();
    }

    private static string factValue(SessionJsonObject fact, string key) => fact.Get(key)!.ToString();
}
