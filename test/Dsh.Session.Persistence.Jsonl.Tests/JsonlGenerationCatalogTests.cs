namespace Dsh.Session.Persistence.Jsonl.Tests;

using Dsh.Session.Format;
using Dsh.Session.Format.Catalog;

/// <summary>把真实格式目录接到发布链上（上游 spec 的 <c>catalogAdapter()</c>）。</summary>
/// <remarks>
/// <b>它存在的理由是"假适配器测不到的两种失败"。</b> 假适配器把每条迁移边都当成恒等，
/// 于是"迁移产物其实过不了当前读回器"这件事永远测不出来——而那正是这一层最危险的错：
/// 发布成功了，下一次打开却读不回来。这一组用例走真实目录，所以发布之后那次
/// 全模式校验（它用真读回器重新解码并核对内嵌流）才真的有意义。
/// </remarks>
internal sealed class CatalogGenerationFormatAdapter : IJsonlGenerationFormatAdapter
{
    /// <summary>当前版本。</summary>
    public int CurrentVersion { get; } = (int)SessionFormatCatalogAssembly.Catalog.CurrentVersion;

    /// <inheritdoc />
    public ISessionFormatRestore CreateRestore(SessionJsonValue header) =>
        ChildrenCatalog.Create([]).CreateRestore(
            header, new SessionFormatRestoreOptions(SessionFormatRecovery.Recoverable, SessionFormatValidation.Transformed));

    /// <inheritdoc />
    public SessionJsonValue EncodeHeader(SessionFormatHeader header, long inheritedEventCount) =>
        SessionFormatCatalogAssembly.Catalog.EncodeCurrentHeader(header, inheritedEventCount);

    /// <inheritdoc />
    public SessionJsonValue EncodeEvent(SessionFormatEvent @event) =>
        SessionFormatCatalogAssembly.Catalog.EncodeCurrentEvent(@event);
}

/// <summary>真实格式目录下的迁移 —— 上游 <c>generation.spec.ts</c> 的 V2 组对等物。</summary>
public sealed class JsonlGenerationCatalogTests
{
    private const int V = GenerationText.CurrentVersion;

    [Fact]
    public async Task RefusesV2MessagesWithoutSurfaceMarkersBeforeWritingASuccessor()
    {
        using var root = GenerationTempRoot.Create();
        var request = GenerationRequests.Request(
            root.Path, JsonlCompression.None, new CatalogGenerationFormatAdapter(), 2);
        var source = GenerationText.Lines(
        [
            GenerationText.Header(2),
            """{"type":"turn/start","seq":0,"time":1,"data":{"turn":1}}""",
            """{"type":"step/start","seq":1,"time":2,"data":{"turn":1,"step":1}}""",
            """{"type":"assistant/message","seq":2,"time":5,"data":{"turn":1,"step":1,"message":{"id":"assistant","role":"assistant","content":[],"source":{"kind":"model","provider":"mock","model":"mock"}},"stream":[]}}""",
            """{"type":"step/end","seq":3,"time":6,"data":{"turn":1,"step":1}}""",
            """{"type":"turn/end","seq":4,"time":7,"data":{"turn":1,"reason":{"kind":"completed"}}}""",
        ]);
        await File.WriteAllTextAsync(request.SourcePath, source);

        var failure = await Assert.ThrowsAnyAsync<Exception>(() => GenerationRuns.EnsureAsync(request));

        Assert.Contains("assistant/message requires surfaceOp", failure.Message);
        Assert.Equal(source, await File.ReadAllTextAsync(request.SourcePath));
        Assert.False(File.Exists(request.CurrentPath));
        Assert.Equal(["session.v2.jsonl"], root.Names());
    }

    [Fact]
    public async Task MigratesARealV2GenerationIntoAVerifiableCurrentGeneration()
    {
        using var root = GenerationTempRoot.Create();
        var request = GenerationRequests.Request(
            root.Path, JsonlCompression.None, new CatalogGenerationFormatAdapter(), 2);
        var source = GenerationText.Lines(
        [
            GenerationText.Header(2),
            """{"type":"turn/start","seq":0,"time":2,"data":{"turn":1}}""",
            """{"type":"step/start","seq":1,"time":3,"data":{"turn":1,"step":1}}""",
            """{"type":"user/message","seq":2,"time":4,"surfaceOp":"append","data":{"id":"input","role":"user","content":[{"type":"text","text":"original"}],"source":{"kind":"user"}}}""",
            """{"type":"request/header","seq":3,"time":6,"data":{"header":{"config":{"provider":"mock","model":"mock"},"system":"","tools":[],"adapterDefaults":{}},"reason":"initial"}}""",
            """{"type":"step/end","seq":4,"time":7,"data":{"turn":1,"step":1}}""",
            """{"type":"turn/end","seq":5,"time":8,"data":{"turn":1,"reason":{"kind":"completed"}}}""",
        ]);
        await File.WriteAllTextAsync(request.SourcePath, source);

        // 发布内部已经跑过一次"全模式"校验：它会把当前世代用真读回器重新解码一遍，
        // 核对头、事件条数与每条内嵌流是否与持久内容一致。能返回本身就是那条判据通过。
        var published = await GenerationRuns.EnsureAsync(request);

        Assert.Equal(source, await File.ReadAllTextAsync(request.SourcePath));
        Assert.Equal(["session.v2.jsonl", $"session.v{V}.jsonl"], root.Names());
        var written = (await File.ReadAllTextAsync(request.CurrentPath)).TrimEnd('\n').Split('\n');
        Assert.Contains($"\"version\":{V}", written[0]);
        // 6 条源事件 → 7 条当前事件：V2→V3 会在第一条 user 消息之前插入一条空的
        // `system/message`（上游的规范形也是这个条数，见 `publishes canonical replacements`）。
        Assert.Equal(7, written.Length - 1);
        Assert.NotEqual(0, published.Identity.Size);

        // 再独立校验一次：同一条字节必须能被"读回来"这条路接受（发布链之外的第二道确认）。
        var verified = await JsonlGeneration.VerifyJsonlCurrentGenerationAsync(
            request.CurrentPath, JsonlCompression.None, "generation-test", 7);
        Assert.Equal(new FileInfo(request.CurrentPath).Length, verified.Bytes);
    }

    [Fact]
    public async Task MigratesARealV2GenerationInTheZstdContainer()
    {
        using var root = GenerationTempRoot.Create();
        var request = GenerationRequests.Request(
            root.Path, JsonlCompression.Zstd, new CatalogGenerationFormatAdapter(), 2);
        var body = GenerationText.Lines(
        [
            """{"type":"turn/start","seq":0,"time":2,"data":{"turn":1}}""",
            """{"type":"turn/end","seq":1,"time":3,"data":{"turn":1,"reason":{"kind":"completed"}}}""",
        ]);
        await File.WriteAllBytesAsync(
            request.SourcePath,
            [
                .. JsonlZstdCodec.CompressFrame(GenerationText.Lines([GenerationText.Header(2)])),
                .. JsonlZstdCodec.CompressFrame(body),
            ]);

        await GenerationRuns.EnsureAsync(request);

        var plaintext = GenerationText.DecodeZstdJsonl(request.CurrentPath);
        Assert.Contains($"\"version\":{V}", plaintext);
        Assert.Contains("turn/end", plaintext);
    }

    [Fact]
    public async Task RefusesContradictoryV2ToolErrorMetadataWithoutPublishingOrModifyingTheSource()
    {
        using var root = GenerationTempRoot.Create();
        var request = GenerationRequests.Request(
            root.Path, JsonlCompression.None, new CatalogGenerationFormatAdapter(), 2);
        var source = GenerationText.Lines(
        [
            GenerationText.Header(2),
            """{"type":"turn/start","seq":0,"time":1,"data":{"turn":1}}""",
            """{"type":"step/start","seq":1,"time":2,"data":{"turn":1,"step":1}}""",
            """
            {"type":"assistant/message","seq":2,"time":5,"surfaceOp":"append","data":{"turn":1,"step":1,"message":{"id":"assistant","role":"assistant","content":[{"type":"tool-call","id":"call","name":"test","arguments":"{}"}],"source":{"kind":"model","provider":"mock","model":"mock"}},"stream":[]}}
            """,
            """{"type":"tool/call","seq":3,"time":6,"data":{"turn":1,"step":1,"callId":"call","name":"test","arguments":"{}"}}""",
            """
            {"type":"tool/result","seq":4,"time":7,"surfaceOp":"append","data":{"turn":1,"step":1,"message":{"id":"result","role":"user","source":{"kind":"tool","callId":"call"},"content":[{"type":"tool-result","toolCallId":"call","isError":false,"content":[{"type":"text","text":"success"}]}]},"error":{"name":"ToolError","code":"FAILED"}}}
            """,
            """{"type":"step/end","seq":5,"time":8,"data":{"turn":1,"step":1}}""",
            """{"type":"turn/end","seq":6,"time":9,"data":{"turn":1,"reason":{"kind":"completed"}}}""",
        ]);
        await File.WriteAllTextAsync(request.SourcePath, source);

        var failure = await Assert.ThrowsAnyAsync<Exception>(() => GenerationRuns.EnsureAsync(request));

        // 文案里的序号是**迁移后**的序号（源里那条在 seq 4，插入空 system/message 之后是 5）——
        // 判据来自上游 spec，不是从实现抄的。
        Assert.Contains(
            "tool/result at seq 5 carries error metadata for a non-error tool result",
            failure.Message);
        Assert.Equal(source, await File.ReadAllTextAsync(request.SourcePath));
        Assert.False(File.Exists(request.CurrentPath));
        Assert.Equal(["session.v2.jsonl"], root.Names());
    }

    [Fact]
    public async Task PublishesCanonicalReplacementsAndCurrentHeadersWhileRetainingExactV2Bytes()
    {
        using var root = GenerationTempRoot.Create();
        var request = GenerationRequests.Request(
            root.Path, JsonlCompression.None, new CatalogGenerationFormatAdapter(), 2);
        var source = GenerationText.Lines(
        [
            GenerationText.Header(2),
            """{"type":"turn/start","seq":0,"time":2,"data":{"turn":1}}""",
            """{"type":"step/start","seq":1,"time":3,"data":{"turn":1,"step":1}}""",
            """{"type":"user/message","seq":2,"time":4,"surfaceOp":"append","data":{"id":"input","role":"user","content":[{"type":"text","text":"original"}],"source":{"kind":"user"}}}""",
            """
            {"type":"user/message","seq":3,"time":5,"surfaceOp":{"op":"replace","start":2,"end":2},"sourceEventSeqs":[2],"data":{"id":"summary","role":"user","content":[{"type":"text","text":"summary"}],"source":{"kind":"plugin","plugin":"summary-fixture","form":"notice","summary":"summary-fixture"}}}
            """,
            """
            {"type":"request/header","seq":4,"time":6,"data":{"header":{"config":{"provider":"mock","model":"mock"},"system":"","tools":[],"adapterDefaults":{}},"reason":"initial"}}
            """,
            """{"type":"step/end","seq":5,"time":7,"data":{"turn":1,"step":1}}""",
            """{"type":"turn/end","seq":6,"time":8,"data":{"turn":1,"reason":{"kind":"completed"}}}""",
        ]);
        await File.WriteAllTextAsync(request.SourcePath, source);

        var prepared = await JsonlGeneration.PrepareJsonlMigrationAsync(request);

        // 准备阶段**还没有**落盘：迁移产物在内存里，发布是下一步的事。
        Assert.False(File.Exists(request.CurrentPath));

        // 上游 `canonical` 数组的逐项转写。第 2 项是插入的空 system/message，上游用的是
        // `expect.objectContaining`（它还有别的键），所以那一项单独做部分断言。
        string[] expected =
        [
            """{"type":"turn/start","seq":0,"time":2,"data":{"turn":1}}""",
            """{"type":"step/start","seq":1,"time":3,"data":{"turn":1,"step":1}}""",
            """
            {"type":"user/message","seq":3,"time":4,"surfaceOp":"append","data":{"id":"input","role":"user","content":[{"type":"text","text":"original"}],"source":{"kind":"user"}}}
            """,
            """
            {"type":"user/message","seq":4,"time":5,"surfaceOp":{"op":"replace","startSeq":3,"endSeq":3},"sourceEventSeqs":[3],"data":{"id":"summary","role":"user","content":[{"type":"text","text":"summary"}],"source":{"kind":"plugin:summary-fixture","form":"notice","summary":"summary-fixture"}}}
            """,
            """{"type":"request/header","seq":5,"time":6,"data":{"header":{"config":{"provider":"mock","model":"mock"}},"reason":"initial"}}""",
            """{"type":"step/end","seq":6,"time":7,"data":{"turn":1,"step":1}}""",
            """{"type":"turn/end","seq":7,"time":8,"data":{"turn":1,"reason":{"kind":"completed"}}}""",
        ];
        Assert.Equal(expected.Length + 1, prepared.Artifact.Events.Count);
        for (var index = 0; index < expected.Length; index++)
        {
            // 跳过插入的那一条（位置 2，即 canonical 索引 2）。`SessionFormatEvent`
            // 自己就是那一整行（它继承自 `SessionJsonObject`），不是只有 `data`。
            var actual = prepared.Artifact.Events[index < 2 ? index : index + 1];
            Assert.True(
                GenerationText.Parse(expected[index]).DeepEquals(actual),
                $"canonical event {index} differs | expected {expected[index]} | actual {GenerationText.Render(actual)}");
        }

        var inserted = prepared.Artifact.Events[2];
        Assert.Equal("system/message", inserted.Type);
        Assert.Equal(2, inserted.Seq);
        var insertedData = (SessionJsonObject)inserted.Data;
        var insertedBody = (SessionJsonObject)insertedData.Get("message")!;
        Assert.Equal("system", ((SessionJsonString)insertedBody.Get("role")!).Value);
        Assert.Empty(((SessionJsonArray)insertedBody.Get("content")!).Items);

        // **这里曾经断言"发布不出去"**：那时 `plugin:summary-fixture` 在 `MessageSource` 里没有子类，
        // 发布链的读回校验拒收（`C153` 的 fail-closed）。后来发现那不是"比上游更严"，
        // 而是**本仓读不回自己迁移产出的行**（`V3ToV4/Sources.cs` 把插件来源写成 `plugin:<name>`）。
        // 补上 `PluginMessageSource` 之后，这一步**应当发布成功**——这条用例于是从"钉住缺陷"
        // 变成"钉住修复"：同一条日志现在能发布，也就意味着读回校验过得去。
        await prepared.PublishAsync();
        Assert.True(File.Exists(request.CurrentPath));
    }

    [Fact]
    public async Task PublishesExactlyTheInMemoryArtifactAndRetainsTheExactV2SourceBytes()
    {
        // 上游那条用例的另一半：**发布是字节透明的**。它把"在内存里的产物"与"落到磁盘的行"
        // 逐行比较——两者一旦不同，说明发布链又编码了一遍，而第二遍编码正是
        // "同一段历史两次落盘字节不同"的来源。
        using var root = GenerationTempRoot.Create();
        var request = GenerationRequests.Request(
            root.Path, JsonlCompression.None, new CatalogGenerationFormatAdapter(), 2);
        var source = GenerationText.Lines(
        [
            GenerationText.Header(2),
            """{"type":"turn/start","seq":0,"time":2,"data":{"turn":1}}""",
            """{"type":"step/start","seq":1,"time":3,"data":{"turn":1,"step":1}}""",
            """{"type":"user/message","seq":2,"time":4,"surfaceOp":"append","data":{"id":"input","role":"user","content":[{"type":"text","text":"original"}],"source":{"kind":"user"}}}""",
            """{"type":"step/end","seq":3,"time":7,"data":{"turn":1,"step":1}}""",
            """{"type":"turn/end","seq":4,"time":8,"data":{"turn":1,"reason":{"kind":"completed"}}}""",
        ]);
        await File.WriteAllTextAsync(request.SourcePath, source);

        var prepared = await JsonlGeneration.PrepareJsonlMigrationAsync(request);
        await prepared.PublishAsync();

        Assert.Equal(source, await File.ReadAllTextAsync(request.SourcePath));
        var written = (await File.ReadAllTextAsync(request.CurrentPath)).TrimEnd('\n').Split('\n');
        Assert.Equal(prepared.Artifact.Events.Count + 1, written.Length);
        Assert.Contains($"\"version\":{V}", written[0]);
        for (var index = 0; index < prepared.Artifact.Events.Count; index++)
        {
            Assert.True(
                GenerationText.Parse(written[index + 1]).DeepEquals(prepared.Artifact.Events[index]),
                $"written row {index} is not the artifact row (publish re-encoded it)");
        }

        Assert.Equal(["session.v2.jsonl", $"session.v{V}.jsonl"], root.Names());
    }
}
