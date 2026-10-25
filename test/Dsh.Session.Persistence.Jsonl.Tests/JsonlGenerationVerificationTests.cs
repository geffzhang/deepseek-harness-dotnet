namespace Dsh.Session.Persistence.Jsonl.Tests;

using System.Text;
using Dsh.Session.Format;
using Dsh.Session.Json;

/// <summary>当前世代的隔离校验 —— 上游 <c>generation.spec.ts</c> 的校验组对等物。</summary>
/// <remarks>
/// <para>
/// <b>这一组测的是"发布之前把这份世代拆开看一遍"。</b> 判据分三层：物理层（撕裂尾巴、
/// 有没有头）、结构层（头/事件条数/身份）、语义层（内嵌流能不能重放出持久的那条消息）。
/// 三层各有各的错误主语，因为用户对这一层的唯一诉求就是"知道该修哪儿"。
/// </para>
/// <para>
/// <b>内嵌流那三条判据（内容 / 用量 / 重放状态）是本组唯一有"真重放"的用例。</b>
/// 它们同时也是这一层最贵的检查：对每条 assistant 事件展开一次流。所以它只在**发布前**
/// 跑，不进读路径——这一点在 <see cref="JsonlGeneration"/> 的类注释里也是硬约束。
/// </para>
/// </remarks>
public sealed class JsonlGenerationVerificationTests
{
    private const int V = GenerationText.CurrentVersion;

    private const string DefaultStream =
        """
        [{"type":"text-chunks","time0":3,"index":0,"dt":[],"texts":["hello"]},{"type":"chunk","time":4,"chunk":{"type":"usage","usage":{"inputTokens":3,"outputTokens":2}}},{"type":"chunk","time":5,"chunk":{"type":"finish","reason":{"kind":"stop"},"replayState":{"response":{"id":"response"}}}}]
        """;

    [Fact]
    public async Task VerifiesExactCurrentIdentityCompletenessAndEventCount()
    {
        using var root = GenerationTempRoot.Create();
        var path = GenerationText.GenerationPath(root.Path, V, JsonlCompression.None);
        await File.WriteAllTextAsync(path, GenerationText.Lines([GenerationText.Header(V), GenerationText.Event0]));

        Assert.Contains(
            "expected \"other\"",
            (await Assert.ThrowsAsync<InvalidOperationException>(() => JsonlGeneration.VerifyJsonlCurrentGenerationAsync(
                path, JsonlCompression.None, "other", 1))).Message);
        Assert.Contains(
            "contains 1 events",
            (await Assert.ThrowsAsync<InvalidOperationException>(() => JsonlGeneration.VerifyJsonlCurrentGenerationAsync(
                path, JsonlCompression.None, "generation-test", 2))).Message);

        // 末尾那条事件没有换行 → 已提交字节数与喂进去的字节数不等 → 撕裂尾巴。
        await File.WriteAllTextAsync(
            path,
            GenerationText.Lines([GenerationText.Header(V)]) + GenerationText.Event0);
        Assert.Contains(
            "torn physical tail",
            (await Assert.ThrowsAsync<SessionFormatException>(() => JsonlGeneration.VerifyJsonlCurrentGenerationAsync(
                path, JsonlCompression.None, "generation-test", 1))).Message);

        await File.WriteAllBytesAsync(path, []);
        Assert.Contains(
            "empty or header-less",
            (await Assert.ThrowsAsync<SessionFormatException>(() => JsonlGeneration.VerifyJsonlCurrentGenerationAsync(
                path, JsonlCompression.None, "generation-test", 0))).Message);
        Assert.Contains(
            "empty or header-less Zstandard",
            (await Assert.ThrowsAsync<SessionFormatException>(() => JsonlGeneration.VerifyJsonlCurrentGenerationAsync(
                path, JsonlCompression.Zstd, "generation-test", 0))).Message);

        var headerFrame = JsonlZstdCodec.CompressFrame(GenerationText.Lines([GenerationText.Header(V)]));

        // 整帧存在，但明文里那条记录没有换行 → 帧结构合法、"最后一条记录"却是半条。
        await File.WriteAllBytesAsync(
            path, [.. headerFrame, .. JsonlZstdCodec.CompressFrame(GenerationText.Event0)]);
        Assert.Contains(
            "torn physical tail",
            (await Assert.ThrowsAsync<SessionFormatException>(() => JsonlGeneration.VerifyJsonlCurrentGenerationAsync(
                path, JsonlCompression.Zstd, "generation-test", 1))).Message);

        // 帧本身被切断 → 撕裂在物理层，判据同样是"不许有未提交尾巴"。
        var eventFrame = JsonlZstdCodec.CompressFrame(GenerationText.Lines([GenerationText.Event0]));
        await File.WriteAllBytesAsync(path, [.. headerFrame, .. eventFrame[..^3]]);
        Assert.Contains(
            "torn physical tail",
            (await Assert.ThrowsAsync<SessionFormatException>(() => JsonlGeneration.VerifyJsonlCurrentGenerationAsync(
                path, JsonlCompression.Zstd, "generation-test", 1))).Message);
    }

    [Fact]
    public async Task VerifiesAnAppendedCurrentGenerationAgainstItsMigratedPrefix()
    {
        using var root = GenerationTempRoot.Create();
        var path = GenerationText.GenerationPath(root.Path, V, JsonlCompression.None);
        var expected = Encoding.UTF8.GetBytes(ExpectedOneEvent());
        var appended = Encoding.UTF8.GetBytes(GenerationText.Lines([GenerationText.Event1]));
        await File.WriteAllBytesAsync(path, [.. expected, .. appended]);
        var prefix = new JsonlExpectedPrefix(
            expected.Length,
            Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(expected)).ToLowerInvariant());

        var verified = await JsonlGeneration.VerifyJsonlCurrentGenerationAsync(
            path, JsonlCompression.None, "generation-test", 1, prefix);

        // 前缀模式下**只认前缀**：后面被追加过也不影响结论，报出来的字节数是前缀长度。
        Assert.Equal(expected.Length, verified.Bytes);
        Assert.Equal(prefix.Digest, verified.Digest);
    }

    [Fact]
    public async Task KeepsCompleteAssistantStreamChecksInCurrentGenerationVerification()
    {
        using var root = GenerationTempRoot.Create();
        var path = GenerationText.GenerationPath(root.Path, V, JsonlCompression.None);

        async Task<JsonlVerifiedGeneration> VerifyAsync(params string[] events)
        {
            await File.WriteAllTextAsync(
                path, GenerationText.Lines([GenerationText.Header(V), .. events]));
            return await JsonlGeneration.VerifyJsonlCurrentGenerationAsync(
                path, JsonlCompression.None, "generation-test", events.Length);
        }

        // 四条合法形态：普通消息、被中断的消息、什么都没流出的消息、一次没有提交表面的尝试。
        Assert.True((await VerifyAsync(AssistantLifecycle("assistant/message", AssistantData()))).Bytes > 0);
        Assert.True((await VerifyAsync(AssistantLifecycle("assistant/message", AssistantData(
            stream: """[{"type":"text-chunks","time0":3,"index":0,"dt":[],"texts":["hello"]}]""",
            usage: null,
            replay: null,
            interrupted: true)))).Bytes > 0);
        Assert.True((await VerifyAsync(AssistantLifecycle("assistant/message", AssistantData(
            content: "[]", stream: "[]", usage: null, replay: null)))).Bytes > 0);
        Assert.True((await VerifyAsync(AssistantLifecycle("assistant/attempt",
            """{"turn":1,"step":1,"stream":[{"type":"text-chunks","time0":3,"index":0,"dt":[1],"texts":["a","b"]}]}"""))).Bytes > 0);

        // 上游这条用例喂的是 `{"type":"future"}`——一个"本仓这一版不认识的记录类型"。
        // 但那条判据在本仓**更早一层**就会拒：JSON 读取器读到不认识的流记录类型当场抛
        // （`StreamReader` 的 "is not bridged"，见 `C153`），根本到不了展开那一步。
        // 所以这里喂的是一条**读得进来、但自相矛盾**的记录（两个成员却给了零个间隔），
        // 它落在与上游同一个边界上：展开（`AssistantStreams.Expand`）而不是读取。
        Assert.Contains(
            "invalid embedded stream",
            (await Assert.ThrowsAsync<InvalidOperationException>(() => VerifyAsync(
                AssistantLifecycle("assistant/attempt",
                    """{"turn":1,"step":1,"stream":[{"type":"text-chunks","time0":3,"index":0,"dt":[],"texts":["a","b"]}]}""")))).Message);
        Assert.Contains(
            "content disagrees",
            (await Assert.ThrowsAsync<InvalidOperationException>(() => VerifyAsync(
                AssistantLifecycle("assistant/message",
                    AssistantData(content: """[{"type":"text","text":"different"}]"""))))).Message);
        Assert.Contains(
            "usage disagrees",
            (await Assert.ThrowsAsync<InvalidOperationException>(() => VerifyAsync(
                AssistantLifecycle("assistant/message",
                    AssistantData(usage: """{"inputTokens":9,"outputTokens":2}"""))))).Message);
        Assert.Contains(
            "replay state disagrees",
            (await Assert.ThrowsAsync<InvalidOperationException>(() => VerifyAsync(
                AssistantLifecycle("assistant/message",
                    AssistantData(replay: """{"response":{"id":"different"}}"""))))).Message);
    }

    /// <summary>
    /// 子解码器在建流时抛出的**取消**必须原样透出，不能被翻成"这份数据坏了"。
    /// </summary>
    /// <remarks>
    /// 上游这条用例守的是一个类别边界：取消、存储错误与"不支持的迁移"保持原类别，
    /// 只有物理解码失败才翻成 <c>SessionFormatError</c>。翻错了的后果很具体——
    /// 用户看到"日志损坏"然后去删历史，而实际上他只是按了 Ctrl+C。
    /// </remarks>
    [Fact]
    public async Task ReadDecodedJsonlSourcePreservesCancellationRaisedByTheChildDecoder()
    {
        using var root = GenerationTempRoot.Create();
        var path = GenerationText.GenerationPath(root.Path, 3, JsonlCompression.None);
        await File.WriteAllTextAsync(path, GenerationText.Lines([GenerationText.Header(3)]));
        using var cancellation = new CancellationTokenSource();
        var reason = new InvalidOperationException("child decoding cancelled");
        var adapter = new FakeGenerationFormatAdapter
        {
            RestoreFactory = _ =>
            {
                // .NET 的取消令牌带不了"原因对象"（没有 `abort(reason)` 那种通道），
                // 所以这里造的是**同一个判据**：令牌已取消 + 子解码器抛了别的东西，
                // 那个异常必须原样透出，而不是被翻成"这份数据坏了"。
                cancellation.Cancel();
                throw reason;
            },
        };

        var observed = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            JsonlGeneration.ReadDecodedJsonlSourceAsync(
                path, 3, JsonlCompression.None, adapter, cancellation.Token));

        Assert.Same(reason, observed);
    }

    [Fact]
    public async Task ReadDecodedJsonlSourceTranslatesOnlyPhysicalDecodingFailures()
    {
        using var root = GenerationTempRoot.Create();
        var path = GenerationText.GenerationPath(root.Path, 0, JsonlCompression.None);
        await File.WriteAllTextAsync(path, "not a header line\n");
        var adapter = new FakeGenerationFormatAdapter
        {
            RestoreFactory = _ => throw new InvalidOperationException("should not be reached"),
        };

        var failure = await Assert.ThrowsAsync<SessionFormatException>(() =>
            JsonlGeneration.ReadDecodedJsonlSourceAsync(path, 0, JsonlCompression.None, adapter));

        Assert.Contains("header line is not valid JSON", failure.Message);
    }

    [Fact]
    public async Task ReadDecodedJsonlSourceReturnsArtifactAndSourceIdentity()
    {
        using var root = GenerationTempRoot.Create();
        var path = GenerationText.GenerationPath(root.Path, 0, JsonlCompression.None);
        await File.WriteAllTextAsync(
            path, GenerationText.Lines([GenerationText.Header(0), GenerationText.Event0]));
        var identity = await JsonlPhysicalFileSystem.Instance.StatAsync(path);

        var decoded = await JsonlGeneration.ReadDecodedJsonlSourceAsync(
            path, 0, JsonlCompression.None, new FakeGenerationFormatAdapter());

        Assert.Single(decoded.Artifact.Events);
        Assert.Equal(V, decoded.Artifact.Header.Version);
        Assert.Equal(identity.Size, decoded.Identity.Size);
    }

    [Fact]
    public async Task ReadsAStableSnapshotOfAFileWrittenBetweenTwoStats()
    {
        using var root = GenerationTempRoot.Create();
        var request = GenerationRequests.Request(root.Path);
        var first = GenerationText.Lines([GenerationText.Header(0), GenerationText.Event0]);
        await File.WriteAllTextAsync(request.SourcePath, first);

        // 两次读之间文件一直在变：第二次之后就放弃等待，按**第一次的 size** 截前缀。
        // 截出来的必须是一份自洽的字节（对纯文本而言就是前两个完整行）。
        var stats = 0;
        var files = new GenerationFileSystemFake
        {
            OnStat = async path =>
            {
                var value = await JsonlPhysicalFileSystem.Instance.StatAsync(path);
                return path == request.SourcePath ? value with { MtimeNs = ++stats } : value;
            },
        };
        var runtime = JsonlGeneration.CreateRuntime(new JsonlGenerationRuntimeOverrides
        {
            FileSystem = files,
        });

        var snapshot = await runtime.ReadStableAsync(request.SourcePath);

        Assert.Equal(first, Encoding.UTF8.GetString(snapshot.Bytes));
        Assert.True(stats > 2);
    }

    private static string ExpectedOneEvent() =>
        GenerationText.Lines([GenerationText.Header(V), GenerationText.Event0]);

    private static string AssistantData(
        string content = """[{"type":"text","text":"hello"}]""",
        string stream = DefaultStream,
        string? usage = """{"inputTokens":3,"outputTokens":2}""",
        string? replay = """{"response":{"id":"response"}}""",
        bool interrupted = false)
    {
        var source = "{\"kind\":\"model\",\"provider\":\"mock\",\"model\":\"mock\""
            + (replay is null ? string.Empty : ",\"replayState\":" + replay)
            + "}";
        var body = "{\"turn\":1,\"step\":1,\"message\":{\"id\":\"assistant\",\"role\":\"assistant\","
            + "\"content\":" + content + ",\"source\":" + source + "},\"stream\":" + stream;
        if (usage is not null)
        {
            body += ",\"usage\":" + usage;
        }

        if (interrupted)
        {
            body += ",\"interrupted\":true";
        }

        return body + "}";
    }

    private static string[] AssistantLifecycle(string type, string data) =>
    [
        """{"type":"turn/start","seq":0,"time":1,"data":{"turn":1}}""",
        """{"type":"step/start","seq":1,"time":2,"data":{"turn":1,"step":1}}""",
        type == "assistant/message"
            ? $$"""{"type":"{{type}}","seq":2,"time":5,"surfaceOp":"append","data":{{data}}}"""
            : $$"""{"type":"{{type}}","seq":2,"time":5,"data":{{data}}}""",
        """{"type":"step/end","seq":3,"time":6,"data":{"turn":1,"step":1}}""",
        """{"type":"turn/end","seq":4,"time":7,"data":{"turn":1,"reason":{"kind":"completed"}}}""",
    ];
}
