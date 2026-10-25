namespace Dsh.Session.Persistence.Jsonl.Tests;

using System.Text;
using Dsh.Session.Format;

/// <summary>JSONL 不可变世代的发布链 —— 上游 <c>generation.spec.ts</c> 的发布组对等物。</summary>
/// <remarks>
/// <para>
/// <b>这一组用例的判据几乎全是"磁盘上剩下了什么"。</b> 发布链要防的是崩溃与时序，
/// 而崩溃不会被断言看见——能被看见的只有"目录里有几个名字、源还在不在、
/// 当前世代的字节是不是该有的那些"。所以这里几乎每条都同时断言三件事：
/// 源字节没变、当前世代是预期内容、目录里没有 <c>.tmp</c> 残留。
/// </para>
/// <para>
/// <b>夹具是"行进、行出"的假格式适配器。</b> 详见 <see cref="FakeGenerationFormatAdapter"/>：
/// 唯一被改写的是头的版本号。于是这一组里任何一次失败都只能归因于发布链。
/// </para>
/// </remarks>
public sealed class JsonlGenerationPublicationTests
{
    private const int V = GenerationText.CurrentVersion;

    /// <summary>当前格式的空头 + 一条事件，是绝大多数用例的期望产物。</summary>
    private static string ExpectedOneEvent =>
        GenerationText.Lines([GenerationText.Header(V), GenerationText.Event0]);

    [Fact]
    public async Task PublishesCurrentGenerationBesideImmutableV0Source()
    {
        using var root = GenerationTempRoot.Create();
        var request = GenerationRequests.Request(root.Path);
        var source = GenerationText.Lines([GenerationText.Header(0), GenerationText.Event0]);
        await File.WriteAllTextAsync(request.SourcePath, source);

        var published = await GenerationRuns.EnsureAsync(request);

        Assert.NotEqual(0, published.Identity.Size);
        Assert.Equal(source, await File.ReadAllTextAsync(request.SourcePath));
        Assert.Equal(
            GenerationText.Lines([GenerationText.Header(V), GenerationText.Event0]),
            await File.ReadAllTextAsync(request.CurrentPath));
        Assert.Equal(["session.jsonl", $"session.v{V}.jsonl"], root.Names());
    }

    [Fact]
    public async Task RefusesResolverHeaderVersionDisagreementBeforeMigration()
    {
        using var root = GenerationTempRoot.Create();
        var request = GenerationRequests.Request(root.Path);
        await File.WriteAllTextAsync(
            request.SourcePath,
            GenerationText.Lines([GenerationText.Header(1), GenerationText.Event0]));

        var failure = await Assert.ThrowsAsync<SessionFormatException>(
            () => GenerationRuns.EnsureAsync(request));

        Assert.Contains("source filename identifies v0, but its header identifies v1", failure.Message);
        Assert.Equal(["session.jsonl"], root.Names());
    }

    [Fact]
    public async Task RefusesMalformedVersionDiscriminatorBeforeMigration()
    {
        using var root = GenerationTempRoot.Create();
        var request = GenerationRequests.Request(root.Path);
        await File.WriteAllTextAsync(request.SourcePath, GenerationText.Lines([GenerationText.Header(-1)]));

        var failure = await Assert.ThrowsAsync<SessionFormatException>(
            () => GenerationRuns.EnsureAsync(request));

        Assert.Contains("header version is not a non-negative safe integer", failure.Message);
    }

    [Theory]
    [InlineData("null", "first line is not a JSON object")]
    [InlineData("[]", "first line is not a JSON object")]
    [InlineData(
        """{"type":"session","version":9007199254740992,"id":"generation-test"}""",
        "header version is not a non-negative safe integer")]
    [InlineData(
        """{"type":"session","version":"0","id":"generation-test"}""",
        "header version is not a non-negative safe integer")]
    public async Task RefusesMalformedPhysicalHeader(string headerText, string message)
    {
        using var root = GenerationTempRoot.Create();
        var request = GenerationRequests.Request(root.Path);
        await File.WriteAllTextAsync(request.SourcePath, GenerationText.Lines([headerText]));

        var failure = await Assert.ThrowsAsync<SessionFormatException>(
            () => GenerationRuns.EnsureAsync(request));

        Assert.Contains(message, failure.Message);
    }

    /// <summary>
    /// <c>-0</c> 在本仓的**解析期**就被拒，而不是在版本判别那一步。
    /// </summary>
    /// <remarks>
    /// 上游是 <c>Number.isSafeInteger(-0)</c> 为真、于是落到"非负安全整数"那条判据上；
    /// 本仓的值模型在构造 <c>SessionJsonNumber</c> 时就拒 <c>-0</c>（<c>C158</c>），
    /// 于是错误主语是"头那一行不是合法 JSON"而不是"版本不是非负安全整数"。
    /// **两侧都拒，只有诊断主语不同**——这条差异不是放宽，把它写成上游的文案反而是假绿。
    /// </remarks>
    [Fact]
    public async Task RejectsNegativeZeroPhysicalVersionAtParseTime()
    {
        using var root = GenerationTempRoot.Create();
        var request = GenerationRequests.Request(root.Path);
        await File.WriteAllTextAsync(
            request.SourcePath,
            """{"type":"session","version":-0,"id":"generation-test"}""" + "\n");

        var failure = await Assert.ThrowsAsync<SessionFormatException>(
            () => GenerationRuns.EnsureAsync(request));

        Assert.Contains("header line is not valid JSON", failure.Message);
    }

    [Theory]
    [InlineData(JsonlCompression.None)]
    [InlineData(JsonlCompression.Zstd)]
    public async Task ValidatesSelectedHistoricalHeaderBeforeMigration(JsonlCompression compression)
    {
        using var root = GenerationTempRoot.Create();
        var request = GenerationRequests.Request(root.Path, compression);
        var source = compression == JsonlCompression.Zstd
            ? GenerationText.EncodeZstd(0, GenerationText.Event0)
            : Encoding.UTF8.GetBytes(
                GenerationText.Lines([GenerationText.Header(0), GenerationText.Event0]));
        await File.WriteAllBytesAsync(request.SourcePath, source);

        var failure = new InvalidOperationException("selected path does not match source header identity");
        var restores = 0;
        var adapter = new FakeGenerationFormatAdapter
        {
            RestoreFactory = header =>
            {
                restores += 1;
                return new FakeGenerationFormatAdapter().CreateRestore(header);
            },
        };

        var observed = await Assert.ThrowsAsync<InvalidOperationException>(() => GenerationRuns.EnsureAsync(
            GenerationRequests.Request(root.Path, compression, adapter).With(
                validateHistoricalHeader: _ => throw failure)));

        Assert.Same(failure, observed);
        Assert.Equal(0, restores);
        Assert.Equal(source, await File.ReadAllBytesAsync(request.SourcePath));
        Assert.Equal([Path.GetFileName(request.SourcePath)], root.Names());
    }

    [Fact]
    public async Task AwaitsAsynchronousHeaderValidationBeforeMigration()
    {
        using var root = GenerationTempRoot.Create();
        var request = GenerationRequests.Request(root.Path);
        await File.WriteAllTextAsync(
            request.SourcePath,
            GenerationText.Lines([GenerationText.Header(0), GenerationText.Event0]));

        var order = new List<string>();
        var adapter = new FakeGenerationFormatAdapter
        {
            RestoreFactory = header =>
            {
                order.Add("restore");
                return new FakeGenerationFormatAdapter().CreateRestore(header);
            },
        };

        await GenerationRuns.EnsureAsync(
            GenerationRequests.Request(root.Path, JsonlCompression.None, adapter).With(
                validateHistoricalHeader: async _ =>
                {
                    await Task.Yield();
                    order.Add("validate");
                }));

        Assert.Equal(["validate", "restore"], order);
    }

    [Fact]
    public async Task DistinguishesPolicyRefusalFromOrdinaryAndInvalidOutputFailures()
    {
        using var root = GenerationTempRoot.Create();
        var blockedRoot = root.At("blocked");
        var ordinaryRoot = root.At("ordinary");
        var wrongRoot = root.At("wrong");
        Directory.CreateDirectory(blockedRoot);
        Directory.CreateDirectory(ordinaryRoot);
        Directory.CreateDirectory(wrongRoot);
        var blocked = new InvalidOperationException("blocked by edge policy");
        var ordinary = new InvalidOperationException("malformed source");
        foreach (var directory in new[] { blockedRoot, ordinaryRoot, wrongRoot })
        {
            await File.WriteAllTextAsync(
                GenerationText.GenerationPath(directory, 0, JsonlCompression.None),
                GenerationText.Lines([GenerationText.Header(0), GenerationText.Event0]));
        }

        var refused = await Assert.ThrowsAsync<JsonlGenerationUnsupportedMigrationException>(() =>
            GenerationRuns.EnsureAsync(GenerationRequests.Request(blockedRoot, JsonlCompression.None,
                new FakeGenerationFormatAdapter
                {
                    RestoreFactory = _ => throw blocked,
                    Unsupported = error => ReferenceEquals(error, blocked),
                })));
        Assert.Equal(0, refused.FromVersion);
        Assert.Same(blocked, refused.Reason);

        var surfaced = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            GenerationRuns.EnsureAsync(GenerationRequests.Request(ordinaryRoot, JsonlCompression.None,
                new FakeGenerationFormatAdapter { RestoreFactory = _ => throw ordinary })));
        Assert.Same(ordinary, surfaced);

        var wrongVersion = V + 1;
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            GenerationRuns.EnsureAsync(GenerationRequests.Request(wrongRoot, JsonlCompression.None,
                new FakeGenerationFormatAdapter
                {
                    RestoreFactory = header =>
                    {
                        var inner = new FakeGenerationFormatAdapter().CreateRestore(header);
                        return new RetargetedRestore(inner, wrongVersion);
                    },
                })));
        Assert.Contains($"format migration returned v{wrongVersion}, expected v{V}", failure.Message);

        // 三条路都不能留下任何产物：政策拒绝与"数据坏了"的**共同点**是"什么都没写"。
        Assert.Equal(["session.jsonl"], NamesOf(blockedRoot));
        Assert.Equal(["session.jsonl"], NamesOf(ordinaryRoot));
        Assert.Equal(["session.jsonl"], NamesOf(wrongRoot));
    }

    /// <summary>
    /// 迁移产物无法无损编码时（本仓只有一种形态：编码器交出 <see langword="null"/>）必须拒。
    /// </summary>
    /// <remarks>
    /// <b>上游的三个变体（bigint / 循环引用 / undefined）在本仓收敛成一个。</b>
    /// 那三种值都表达"<c>JSON.stringify</c> 编不出来"，而本仓的编码器返回的是
    /// <see cref="SessionJsonValue"/>——一棵**已经通过值模型判据**的树，装不下 bigint，
    /// 也不可能有环。唯一还能表达"编不出来"的就是 <see langword="null"/>，
    /// 所以这里测的是同一件事在本仓唯一的入口。
    /// </remarks>
    [Fact]
    public async Task RefusesMigrationOutputThatJsonCannotEncodeLosslessly()
    {
        using var root = GenerationTempRoot.Create();
        var request = GenerationRequests.Request(root.Path, JsonlCompression.None,
            new FakeGenerationFormatAdapter { EventEncoder = _ => null });
        await File.WriteAllTextAsync(
            request.SourcePath,
            GenerationText.Lines([GenerationText.Header(0), GenerationText.Event0]));

        var failure = await Assert.ThrowsAsync<SessionFormatException>(
            () => GenerationRuns.EnsureAsync(request));

        Assert.Contains("migrated Session event 0 is not lossless JSON", failure.Message);
        Assert.Equal(["session.jsonl"], root.Names());
    }

    [Fact]
    public async Task PublishesOnlyTheAdapterTargetGenerationBesideSource()
    {
        using var root = GenerationTempRoot.Create();
        var request = GenerationRequests.Request(root.Path);
        var source = GenerationText.Lines([GenerationText.Header(0), GenerationText.Event0]);
        await File.WriteAllTextAsync(request.SourcePath, source);
        var before = await JsonlPhysicalFileSystem.Instance.StatAsync(request.SourcePath);

        await GenerationRuns.EnsureAsync(request);

        Assert.Equal(source, await File.ReadAllTextAsync(request.SourcePath));
        var after = await JsonlPhysicalFileSystem.Instance.StatAsync(request.SourcePath);
        Assert.Equal((before.Dev, before.Ino), (after.Dev, after.Ino));
        Assert.Equal(ExpectedOneEvent, await File.ReadAllTextAsync(request.CurrentPath));
        Assert.Equal(["session.jsonl", $"session.v{V}.jsonl"], root.Names());
    }

    [Theory]
    [InlineData(JsonlCompression.None)]
    [InlineData(JsonlCompression.Zstd)]
    public async Task UsesOneImmutablePublicationAlgorithm(JsonlCompression compression)
    {
        using var root = GenerationTempRoot.Create();
        var request = GenerationRequests.Request(root.Path, compression);
        var source = compression == JsonlCompression.Zstd
            ? GenerationText.EncodeZstd(0, GenerationText.Event0)
            : Encoding.UTF8.GetBytes(GenerationText.Lines([GenerationText.Header(0), GenerationText.Event0]));
        await File.WriteAllBytesAsync(request.SourcePath, source);
        var before = await JsonlPhysicalFileSystem.Instance.StatAsync(request.SourcePath);

        await GenerationRuns.EnsureAsync(request);

        var sourceAfter = await JsonlPhysicalFileSystem.Instance.StatAsync(request.SourcePath);
        Assert.Equal(source, await File.ReadAllBytesAsync(request.SourcePath));
        Assert.Equal((before.Size, before.MtimeNs, before.CtimeNs),
            (sourceAfter.Size, sourceAfter.MtimeNs, sourceAfter.CtimeNs));

        // 上游在这里比的是 `dev`/`ino`："当前世代是另一个 inode，不是源硬链接过去的"。
        // 本仓的 `StatAsync` 在 Windows 上报不出这两个字段（恒 0，见 `C160`），所以判据换成
        // **可观察的等价物**：两个名字同时存在、各自读出各自的内容。若当前世代其实是源的
        // 硬链接，这两行必然读到同一份字节——也就是下面两条断言至少会红一条。
        var currentText = compression == JsonlCompression.Zstd
            ? GenerationText.DecodeZstdJsonl(request.CurrentPath)
            : await File.ReadAllTextAsync(request.CurrentPath);
        var sourceText = compression == JsonlCompression.Zstd
            ? GenerationText.DecodeZstdJsonl(request.SourcePath)
            : await File.ReadAllTextAsync(request.SourcePath);
        Assert.Equal(ExpectedOneEvent, currentText);
        Assert.Equal(GenerationText.Lines([GenerationText.Header(0), GenerationText.Event0]), sourceText);
        Assert.Equal(
            [JsonlNaming.GenerationLogFilename(0, compression), JsonlNaming.GenerationLogFilename(V, compression)],
            root.Names());
    }

    [Fact]
    public async Task HandlesHeaderOnlyAndTornTailHistoricalZstdGenerations()
    {
        using var root = GenerationTempRoot.Create();
        foreach (var name in new[] { "header", "empty-tail", "torn" })
        {
            Directory.CreateDirectory(root.At(name));
        }

        var headerRequest = GenerationRequests.Request(root.At("header"), JsonlCompression.Zstd);
        var emptyTailRequest = GenerationRequests.Request(root.At("empty-tail"), JsonlCompression.Zstd);
        var tornRequest = GenerationRequests.Request(root.At("torn"), JsonlCompression.Zstd);
        var headerFrame = JsonlZstdCodec.CompressFrame(GenerationText.Lines([GenerationText.Header(0)]));
        var eventFrame = JsonlZstdCodec.CompressFrame(GenerationText.Lines([GenerationText.Event0]));
        var recoveredFrame = JsonlZstdCodec.CompressFrame(GenerationText.Lines([GenerationText.Event1]));
        await File.WriteAllBytesAsync(headerRequest.SourcePath, headerFrame);
        await File.WriteAllBytesAsync(
            emptyTailRequest.SourcePath, [.. headerFrame, .. eventFrame[..8]]);
        await File.WriteAllBytesAsync(
            tornRequest.SourcePath, [.. headerFrame, .. eventFrame, .. recoveredFrame[..^3]]);

        await GenerationRuns.EnsureAsync(headerRequest);
        await GenerationRuns.EnsureAsync(emptyTailRequest);
        await GenerationRuns.EnsureAsync(tornRequest);

        Assert.Equal(
            GenerationText.Lines([GenerationText.Header(V)]),
            GenerationText.DecodeZstdJsonl(headerRequest.CurrentPath));
        Assert.Equal(
            GenerationText.Lines([GenerationText.Header(V)]),
            GenerationText.DecodeZstdJsonl(emptyTailRequest.CurrentPath));
        Assert.Equal(
            GenerationText.Lines([GenerationText.Header(V), GenerationText.Event0, GenerationText.Event1]),
            GenerationText.DecodeZstdJsonl(tornRequest.CurrentPath));
    }

    [Fact]
    public async Task RefusesHeaderlessRawAndZstdSourcesAndAJoinedHeaderFrame()
    {
        using var root = GenerationTempRoot.Create();
        foreach (var name in new[] { "raw", "empty-zstd", "joined-zstd" })
        {
            Directory.CreateDirectory(root.At(name));
        }

        var raw = GenerationRequests.Request(root.At("raw"));
        var emptyZstd = GenerationRequests.Request(root.At("empty-zstd"), JsonlCompression.Zstd);
        var joinedZstd = GenerationRequests.Request(root.At("joined-zstd"), JsonlCompression.Zstd);
        await File.WriteAllTextAsync(raw.SourcePath, GenerationText.Header(0));
        await File.WriteAllBytesAsync(emptyZstd.SourcePath, []);
        await File.WriteAllBytesAsync(
            joinedZstd.SourcePath,
            JsonlZstdCodec.CompressFrame(
                GenerationText.Lines([GenerationText.Header(0), GenerationText.Event0])));

        Assert.Contains(
            "empty or header-less session log",
            (await Assert.ThrowsAsync<SessionFormatException>(() => GenerationRuns.EnsureAsync(raw))).Message);
        Assert.Contains(
            "empty or header-less Zstandard session log",
            (await Assert.ThrowsAsync<SessionFormatException>(() => GenerationRuns.EnsureAsync(emptyZstd))).Message);
        Assert.Contains(
            "first frame is not exactly one header line",
            (await Assert.ThrowsAsync<SessionFormatException>(() => GenerationRuns.EnsureAsync(joinedZstd))).Message);
    }

    [Fact]
    public async Task RefusesACompleteZstdFrameWhoseFinalRecordIsTorn()
    {
        using var root = GenerationTempRoot.Create();
        var request = GenerationRequests.Request(root.Path, JsonlCompression.Zstd);
        await File.WriteAllBytesAsync(request.SourcePath,
        [
            .. JsonlZstdCodec.CompressFrame(GenerationText.Lines([GenerationText.Header(0)])),
            .. JsonlZstdCodec.CompressFrame(GenerationText.Event0),
        ]);

        var failure = await Assert.ThrowsAsync<SessionFormatException>(
            () => GenerationRuns.EnsureAsync(request));

        Assert.Contains("complete frame contains a torn JSONL record", failure.Message);
        Assert.Equal(["session.jsonl.zstd"], root.Names());
    }

    [Fact]
    public async Task DropsUncommittedCorruptRawSuffixButRefusesBeforeCommittedTurnEnd()
    {
        using var root = GenerationTempRoot.Create();
        var droppedRoot = root.At("dropped");
        var refusedRoot = root.At("refused");
        Directory.CreateDirectory(droppedRoot);
        Directory.CreateDirectory(refusedRoot);
        var dropped = GenerationRequests.Request(droppedRoot);
        var refused = GenerationRequests.Request(refusedRoot);
        var incomplete = GenerationText.Lines([
            GenerationText.Header(0),
            GenerationText.Event0,
            "{not-json}",
            """{"type":"step/start","seq":1}""",
        ]);
        var committed = GenerationText.Lines([
            GenerationText.Header(0),
            GenerationText.Event0,
            "{not-json}",
            GenerationText.Event1,
        ]);
        await File.WriteAllTextAsync(dropped.SourcePath, incomplete);
        await File.WriteAllTextAsync(refused.SourcePath, committed);

        await GenerationRuns.EnsureAsync(dropped);
        var failure = await Assert.ThrowsAsync<SessionFormatException>(
            () => GenerationRuns.EnsureAsync(refused));

        Assert.Contains("row 2 is not valid JSON", failure.Message);
        Assert.Equal(incomplete, await File.ReadAllTextAsync(dropped.SourcePath));
        Assert.Equal(ExpectedOneEvent, await File.ReadAllTextAsync(dropped.CurrentPath));
        Assert.Equal(committed, await File.ReadAllTextAsync(refused.SourcePath));
        Assert.Equal(["session.jsonl"], NamesOf(refusedRoot));
    }

    [Fact]
    public async Task DropsAByteTornRawSuffixWithoutAlteringTheSource()
    {
        using var root = GenerationTempRoot.Create();
        var request = GenerationRequests.Request(root.Path);
        var source = GenerationText.Lines([GenerationText.Header(0), GenerationText.Event0])
            + """{"type":"turn/end" """;
        await File.WriteAllTextAsync(request.SourcePath, source);

        await GenerationRuns.EnsureAsync(request);

        Assert.Equal(source, await File.ReadAllTextAsync(request.SourcePath));
        Assert.Equal(ExpectedOneEvent, await File.ReadAllTextAsync(request.CurrentPath));
    }

    [Fact]
    public async Task ValidatesCanonicalLowercaseFilenamesAndOneSharedDirectory()
    {
        using var root = GenerationTempRoot.Create();
        var other = root.At("other");
        Directory.CreateDirectory(other);
        await File.WriteAllTextAsync(
            GenerationText.GenerationPath(root.Path, 0, JsonlCompression.None),
            GenerationText.Lines([GenerationText.Header(0)]));

        var wrongSource = GenerationRequests.Request(root.Path);
        var wrongCase = GenerationRequests.Request(root.Path);
        var wrongDirectory = GenerationRequests.Request(root.Path);
        var cases = new (PrepareJsonlMigrationOptions Request, string Message)[]
        {
            (WithPaths(wrongSource, sourcePath: root.At("session.v0.jsonl")),
                "source path must end with \"session.jsonl\""),
            (WithPaths(wrongCase, currentPath: root.At($"session.V{V}.jsonl")),
                $"current JSONL generation path must end with \"session.v{V}.jsonl\""),
            (WithPaths(wrongDirectory,
                    currentPath: GenerationText.GenerationPath(other, V, JsonlCompression.None)),
                "must share one Session directory"),
        };

        foreach (var (request, message) in cases)
        {
            var failure = await Assert.ThrowsAsync<SessionFormatException>(
                () => GenerationRuns.EnsureAsync(request));
            Assert.Contains(message, failure.Message);
        }
    }

    [Fact]
    public async Task BoundsBracketedReadAndDoesNotRerunMigrationAfterAPublicationRace()
    {
        using var root = GenerationTempRoot.Create();
        var request = GenerationRequests.Request(root.Path);
        var first = GenerationText.Lines([GenerationText.Header(0), GenerationText.Event0]);
        var second = first + GenerationText.Lines([GenerationText.Event1]);
        await File.WriteAllTextAsync(request.SourcePath, first);
        var stats = 0;
        var restores = 0;
        var adapter = new FakeGenerationFormatAdapter
        {
            RestoreFactory = header =>
            {
                restores += 1;
                return new FakeGenerationFormatAdapter().CreateRestore(header);
            },
        };
        var files = new GenerationFileSystemFake
        {
            OnStat = async path =>
            {
                var value = await JsonlPhysicalFileSystem.Instance.StatAsync(path);
                if (path != request.SourcePath)
                {
                    return value;
                }

                stats += 1;
                return stats == 2 ? value with { MtimeNs = value.MtimeNs + 1 } : value;
            },
        };
        var barrier = new Func<JsonlGenerationBarrierPhase, int, Task>(async (phase, attempt) =>
        {
            if (phase == JsonlGenerationBarrierPhase.BeforeSourceCheck && attempt == 1)
            {
                await File.WriteAllTextAsync(request.SourcePath, second);
            }
        });

        await Assert.ThrowsAsync<JsonlGenerationSourceChangedException>(() => GenerationRuns.EnsureAsync(
            GenerationRequests.Request(root.Path, JsonlCompression.None, adapter),
            files,
            barrier: barrier));

        Assert.True(stats > 2);
        Assert.Equal(1, restores);
        Assert.Equal(second, await File.ReadAllTextAsync(request.SourcePath));
        Assert.False(File.Exists(request.CurrentPath));
        Assert.DoesNotContain(root.Names(), name => name.Contains(".tmp", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SurfacesStageCleanupFailureWhenAChangedSourceDiscardsAnAttempt()
    {
        using var root = GenerationTempRoot.Create();
        var request = GenerationRequests.Request(root.Path);
        var first = GenerationText.Lines([GenerationText.Header(0), GenerationText.Event0]);
        var second = first + GenerationText.Lines([GenerationText.Event1]);
        await File.WriteAllTextAsync(request.SourcePath, first);
        var cleanup = new InvalidOperationException("discarded stage cleanup failed");
        var files = new GenerationFileSystemFake
        {
            OnRemove = path => path.Contains(".tmp", StringComparison.Ordinal)
                ? throw cleanup
                : JsonlPhysicalFileSystem.Instance.RemoveAsync(path),
        };
        var barrier = new Func<JsonlGenerationBarrierPhase, int, Task>(async (phase, attempt) =>
        {
            if (phase == JsonlGenerationBarrierPhase.BeforeSourceCheck && attempt == 1)
            {
                await File.WriteAllTextAsync(request.SourcePath, second);
            }
        });

        var failure = await Assert.ThrowsAsync<AggregateException>(() => GenerationRuns.EnsureAsync(
            request, files, barrier: barrier));

        Assert.IsType<JsonlGenerationSourceChangedException>(failure.InnerExceptions[0]);
        Assert.Same(cleanup, failure.InnerExceptions[1]);
        Assert.Equal(second, await File.ReadAllTextAsync(request.SourcePath));
        Assert.False(File.Exists(request.CurrentPath));
    }

    [Fact]
    public async Task NeverOverwritesACollidingExclusiveStageName()
    {
        using var root = GenerationTempRoot.Create();
        var request = GenerationRequests.Request(root.Path);
        var collision = root.At("session.migration.collision.jsonl.tmp");
        await File.WriteAllTextAsync(
            request.SourcePath,
            GenerationText.Lines([GenerationText.Header(0), GenerationText.Event0]));
        await File.WriteAllTextAsync(collision, "owned-by-another-attempt\n");
        var tokens = new Queue<string>(["collision", "stage"]);
        var calls = 0;

        await GenerationRuns.EnsureAsync(
            request, randomToken: () =>
            {
                calls += 1;
                return tokens.Dequeue();
            });

        Assert.Equal(2, calls);
        Assert.Equal("owned-by-another-attempt\n", await File.ReadAllTextAsync(collision));
        Assert.Equal(
            ["session.jsonl", "session.migration.collision.jsonl.tmp", $"session.v{V}.jsonl"],
            root.Names());
    }

    [Fact]
    public async Task AcceptsAnIdenticalRegularTargetCreatedByAnotherMigration()
    {
        using var root = GenerationTempRoot.Create();
        var request = GenerationRequests.Request(root.Path);
        var source = GenerationText.Lines([GenerationText.Header(0), GenerationText.Event0]);
        var current = ExpectedOneEvent;
        await File.WriteAllTextAsync(request.SourcePath, source);
        await File.WriteAllTextAsync(request.CurrentPath, current);

        var published = await GenerationRuns.EnsureAsync(request);

        Assert.NotEqual(0, published.Identity.Size);
        Assert.Equal(source, await File.ReadAllTextAsync(request.SourcePath));
        Assert.Equal(current, await File.ReadAllTextAsync(request.CurrentPath));
        Assert.Equal(["session.jsonl", $"session.v{V}.jsonl"], root.Names());
    }

    [Theory]
    [InlineData(JsonlCompression.None)]
    [InlineData(JsonlCompression.Zstd)]
    public async Task AcceptsAValidAppendOnATargetCreatedByAnotherMigration(JsonlCompression compression)
    {
        using var root = GenerationTempRoot.Create();
        var request = GenerationRequests.Request(root.Path, compression);
        var source = compression == JsonlCompression.Zstd
            ? GenerationText.EncodeZstd(0, GenerationText.Event0)
            : Encoding.UTF8.GetBytes(GenerationText.Lines([GenerationText.Header(0), GenerationText.Event0]));

        // **"另一个迁移写出来的那份字节"必须由本仓的写出方产出来，不能用手搓的压缩器对齐。**
        // 上游那条用例用 `encodeZstd(当前版本, [event0])` 伪造"赢家"，前提是
        // `createZstdCompress`（流式，发布用）与 `zstdCompressSync`（一次性，夹具用）产出同样的字节。
        // 实测这个前提**不成立**（Node 22.22.2）：两者的载荷完全一致，但帧头描述符不同
        // ——一次性把内容长度写进帧头（`0x24` + `39 00`），流式不能（`0x04` + 窗口描述符 `0x58`）。
        // 所以这里先用同一个写出方在别处产出一份当前世代，再用它当"赢家"的前缀。
        // 差异登记在 `C161`。
        var expected = await ProduceCurrentGenerationAsync(root.At("expected"), compression);
        var appended = compression == JsonlCompression.Zstd
            ? JsonlZstdCodec.CompressFrame(GenerationText.Lines([GenerationText.Event1]))
            : Encoding.UTF8.GetBytes(GenerationText.Lines([GenerationText.Event1]));
        var winner = expected.Concat(appended).ToArray();
        var target = GenerationRequests.Request(root.Path, compression);
        await File.WriteAllBytesAsync(target.SourcePath, source);
        await File.WriteAllBytesAsync(target.CurrentPath, winner);

        var published = await GenerationRuns.EnsureAsync(target);

        Assert.Equal(winner, published.Bytes);
        Assert.Equal(winner, await File.ReadAllBytesAsync(target.CurrentPath));
    }

    [Theory]
    [InlineData("different")]
    [InlineData("malformed")]
    [InlineData("symlink")]
    [InlineData("directory")]
    public async Task FailsLoudWithoutAlteringACollidingTarget(string kind)
    {
        using var root = GenerationTempRoot.Create();
        var request = GenerationRequests.Request(root.Path);
        var source = GenerationText.Lines([GenerationText.Header(0), GenerationText.Event0]);
        await File.WriteAllTextAsync(request.SourcePath, source);
        GenerationFileSystemFake? files = null;
        switch (kind)
        {
            case "different":
                await File.WriteAllTextAsync(
                    request.CurrentPath,
                    GenerationText.Lines([GenerationText.Header(V), GenerationText.Event1]));
                break;
            case "malformed":
                await File.WriteAllTextAsync(request.CurrentPath, "{not-json}\n");
                break;
            case "symlink":
                // 上游用真符号链接；本仓的判据面是 lstat 的两个布尔，所以这里直接喂它。
                // 这样做还避开了一个真实的平台问题：Windows 下建符号链接需要开发者模式，
                // 而"需要提权"会让用例在别人的机器上变成环境错误。
                files = new GenerationFileSystemFake
                {
                    OnLStat = path => path == request.CurrentPath
                        ? Task.FromResult(new JsonlPathInfo(IsFile: false, IsSymbolicLink: true))
                        : JsonlPhysicalFileSystem.Instance.LStatAsync(path),
                };
                File.Copy(request.SourcePath, request.CurrentPath);
                break;
            default:
                Directory.CreateDirectory(request.CurrentPath);
                break;
        }

        var failure = await Assert.ThrowsAsync<JsonlGenerationTargetConflictException>(
            () => GenerationRuns.EnsureAsync(request, files));

        Assert.Equal(request.CurrentPath, failure.Path);
        Assert.Equal(source, await File.ReadAllTextAsync(request.SourcePath));
        Assert.DoesNotContain(root.Names(), name => name.Contains(".tmp", StringComparison.Ordinal));
    }

    [Fact]
    public async Task PreservesTheValidationFailureWhenReopeningAnExistingTarget()
    {
        using var root = GenerationTempRoot.Create();
        var request = GenerationRequests.Request(root.Path);
        var source = GenerationText.Lines([GenerationText.Header(0), GenerationText.Event0]);
        await File.WriteAllTextAsync(request.SourcePath, source);
        await File.WriteAllTextAsync(request.CurrentPath, ExpectedOneEvent);
        var validations = 0;
        var rejection = new InvalidOperationException("current-generation validation failed");

        var failure = await Assert.ThrowsAsync<JsonlGenerationTargetConflictException>(
            () => GenerationRuns.EnsureAsync(
                request.WithVerifier((path, compression, id, count, prefix, token) =>
                    ++validations == 2
                        ? Task.FromException<JsonlVerifiedGeneration>(rejection)
                        : Verification.Default(path, compression, id, count, prefix, token))));

        Assert.Same(rejection, failure.Reason);
    }

    [Fact]
    public async Task RejectsTargetBytesThatDifferEvenWhenTheVerifierDoesNotNotice()
    {
        // 上游 spec 把"另一份迁移抢先发布"拆成三种结局：逐字相同 → 接受、字节不同但校验器
        // 走的是完整模式 → 冲突、字节不同而校验器只算字节 → "target bytes differ"。
        // 第三条只有把校验器换成 `byteVerifier` 才到得了：它不看 `expectedPrefix`，
        // 于是"目标和我这一份不一样"这句话只能由发布链自己说。
        using var root = GenerationTempRoot.Create();
        var request = GenerationRequests.Request(root.Path);
        var source = GenerationText.Lines([GenerationText.Header(0), GenerationText.Event0]);
        await File.WriteAllTextAsync(request.SourcePath, source);
        await File.WriteAllTextAsync(
            request.CurrentPath,
            GenerationText.Lines(
            [
                GenerationText.Header(V),
                """{"type":"turn/start","seq":0,"time":99,"data":{"turn":1}}""",
            ]));

        var failure = await Assert.ThrowsAsync<JsonlGenerationTargetConflictException>(
            () => GenerationRuns.EnsureAsync(request.WithVerifier(Verification.Bytes)));

        Assert.Equal("target bytes differ from the migrated generation", failure.Reason.Message);
        Assert.Equal(source, await File.ReadAllTextAsync(request.SourcePath));
    }

    [Fact]
    public async Task RetainsACommittedGenerationWhenItsPostPublicationStatFails()
    {
        using var root = GenerationTempRoot.Create();
        var request = GenerationRequests.Request(root.Path);
        var statFailure = new InvalidOperationException("published target stat failed");
        await File.WriteAllTextAsync(
            request.SourcePath,
            GenerationText.Lines([GenerationText.Header(0), GenerationText.Event0]));
        var targetStats = 0;
        var files = new GenerationFileSystemFake
        {
            OnStat = path =>
            {
                if (path == request.CurrentPath && ++targetStats == 1)
                {
                    throw statFailure;
                }

                return JsonlPhysicalFileSystem.Instance.StatAsync(path);
            },
        };

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(
            () => GenerationRuns.EnsureAsync(request, files));

        Assert.Same(statFailure, failure);
        Assert.Equal(ExpectedOneEvent, await File.ReadAllTextAsync(request.CurrentPath));
        Assert.DoesNotContain(root.Names(), name => name.Contains(".tmp", StringComparison.Ordinal));
    }

    [Fact]
    public async Task FinishesACommittedPublicationDespiteLaterCallerCancellation()
    {
        using var root = GenerationTempRoot.Create();
        using var cancellation = new CancellationTokenSource();
        var request = GenerationRequests.Request(root.Path)
            .With(cancellationToken: cancellation.Token);
        await File.WriteAllTextAsync(
            request.SourcePath,
            GenerationText.Lines([GenerationText.Header(0), GenerationText.Event0]));

        await GenerationRuns.EnsureAsync(request, barrier: (phase, _) =>
        {
            if (phase == JsonlGenerationBarrierPhase.AfterPublication)
            {
                cancellation.Cancel();
            }

            return Task.CompletedTask;
        });

        Assert.Equal(ExpectedOneEvent, await File.ReadAllTextAsync(request.CurrentPath));
    }

    [Fact]
    public async Task RejectsANoncanonicalCaseInsensitiveCollisionInsteadOfAcceptingItsBytes()
    {
        using var root = GenerationTempRoot.Create();
        var request = GenerationRequests.Request(root.Path);
        await File.WriteAllTextAsync(
            request.SourcePath,
            GenerationText.Lines([GenerationText.Header(0), GenerationText.Event0]));
        var listed = $"session.V{V}.jsonl";
        var files = new GenerationFileSystemFake
        {
            OnLink = (_, _) => throw new JsonlFileSystemException("EEXIST", "EEXIST"),
            OnReadDir = _ => Task.FromResult<IReadOnlyList<string>>([listed]),
        };

        var failure = await Assert.ThrowsAsync<JsonlGenerationTargetConflictException>(
            () => GenerationRuns.EnsureAsync(request, files, platform: "darwin"));

        Assert.Contains($"noncanonical directory entry \"{listed}\"", failure.Reason.Message);
        Assert.DoesNotContain(root.Names(), name => name.Contains(".tmp", StringComparison.Ordinal));
    }

    [Fact]
    public async Task PreservesEnoentWhenAnExclusivePublicationWinnerDisappears()
    {
        using var root = GenerationTempRoot.Create();
        var request = GenerationRequests.Request(root.Path);
        await File.WriteAllTextAsync(
            request.SourcePath,
            GenerationText.Lines([GenerationText.Header(0), GenerationText.Event0]));
        var files = new GenerationFileSystemFake
        {
            OnLink = (_, _) => throw new JsonlFileSystemException("EEXIST", "EEXIST"),
            OnLStat = path => throw new JsonlFileSystemException("ENOENT", "ENOENT", path),
        };

        var failure = await Assert.ThrowsAsync<JsonlFileSystemException>(
            () => GenerationRuns.EnsureAsync(request, files, platform: "darwin"));

        Assert.Equal("ENOENT", failure.Code);
        Assert.Equal(request.CurrentPath, failure.Path);
    }

    [Fact]
    public async Task DoesNotReopenATargetAfterExclusivePublication()
    {
        using var root = GenerationTempRoot.Create();
        var request = GenerationRequests.Request(root.Path);
        await File.WriteAllTextAsync(
            request.SourcePath,
            GenerationText.Lines([GenerationText.Header(0), GenerationText.Event0]));
        var reads = new List<string>();
        var files = new GenerationFileSystemFake
        {
            OnReadFile = (path, token) =>
            {
                reads.Add(path);
                return JsonlPhysicalFileSystem.Instance.ReadFileAsync(path, token);
            },
        };

        await GenerationRuns.EnsureAsync(request, files);

        Assert.DoesNotContain(request.CurrentPath, reads);
        Assert.Equal(ExpectedOneEvent, await File.ReadAllTextAsync(request.CurrentPath));
    }

    [Fact]
    public async Task LeavesACrashStyleStagingFileInert()
    {
        using var root = GenerationTempRoot.Create();
        var request = GenerationRequests.Request(root.Path);
        var crashStage = root.At("session.migration.crash.jsonl.tmp");
        await File.WriteAllTextAsync(
            request.SourcePath,
            GenerationText.Lines([GenerationText.Header(0), GenerationText.Event0]));
        await File.WriteAllTextAsync(crashStage, GenerationText.Lines([GenerationText.Header(99)]));

        await GenerationRuns.EnsureAsync(request);

        Assert.Equal(
            GenerationText.Lines([GenerationText.Header(99)]),
            await File.ReadAllTextAsync(crashStage));
        Assert.Equal(ExpectedOneEvent, await File.ReadAllTextAsync(request.CurrentPath));
    }

    [Fact]
    public async Task RemovesAnExclusivelyCreatedStageWhenSyncingItFails()
    {
        using var root = GenerationTempRoot.Create();
        var request = GenerationRequests.Request(root.Path);
        await File.WriteAllTextAsync(
            request.SourcePath,
            GenerationText.Lines([GenerationText.Header(0), GenerationText.Event0]));
        var injected = false;
        var files = new GenerationFileSystemFake
        {
            OnOpen = async (path, flags, mode) =>
            {
                var handle = await JsonlPhysicalFileSystem.Instance.OpenAsync(path, flags, mode);
                if (injected || !path.Contains(".tmp", StringComparison.Ordinal))
                {
                    return handle;
                }

                injected = true;
                return new GenerationFileHandleFake(handle)
                {
                    OnSync = () => throw new IOException("simulated stage fsync failure"),
                };
            },
        };

        var failure = await Assert.ThrowsAsync<IOException>(
            () => GenerationRuns.EnsureAsync(request, files));

        Assert.Contains("simulated stage fsync failure", failure.Message);
        Assert.Equal(["session.jsonl"], root.Names());
    }

    [Theory]
    [InlineData("open")]
    [InlineData("close")]
    [InlineData("write-close")]
    public async Task SurfacesStageFailuresWithoutLeavingAStage(string mode)
    {
        using var root = GenerationTempRoot.Create();
        var request = GenerationRequests.Request(root.Path);
        await File.WriteAllTextAsync(
            request.SourcePath,
            GenerationText.Lines([GenerationText.Header(0), GenerationText.Event0]));
        var files = new GenerationFileSystemFake
        {
            OnOpen = async (path, flags, openMode) =>
            {
                if (mode == "open" && flags == "wx")
                {
                    throw new JsonlFileSystemException("EACCES", "stage open denied", path);
                }

                var handle = await JsonlPhysicalFileSystem.Instance.OpenAsync(path, flags, openMode);
                if (!path.Contains(".tmp", StringComparison.Ordinal))
                {
                    return handle;
                }

                var fake = new GenerationFileHandleFake(handle)
                {
                    OnSync = mode == "write-close"
                        ? () => throw new IOException("stage write failed")
                        : null,
                };
                return mode == "open"
                    ? fake
                    : new GenerationFileHandleFake(fake)
                    {
                        OnClose = async () =>
                        {
                            await fake.CloseAsync();
                            if (mode != "open")
                            {
                                throw new IOException("stage close failed");
                            }
                        },
                    };
            },
        };

        var failure = await Assert.ThrowsAnyAsync<Exception>(
            () => GenerationRuns.EnsureAsync(request, files));

        var message = mode switch
        {
            "open" => "stage open denied",
            "close" => "stage close failed",
            _ => "failed to write and close migration stage",
        };
        Assert.Contains(message, Flatten(failure));
        Assert.Equal(["session.jsonl"], root.Names());
    }

    [Fact]
    public async Task PreservesAPublicationFailureWhenTemporaryCleanupAlsoFails()
    {
        using var root = GenerationTempRoot.Create();
        var request = GenerationRequests.Request(root.Path);
        var publication = new InvalidOperationException("exclusive publication failed");
        var cleanup = new InvalidOperationException("stage cleanup failed");
        var source = GenerationText.Lines([GenerationText.Header(0), GenerationText.Event0]);
        await File.WriteAllTextAsync(request.SourcePath, source);
        var files = new GenerationFileSystemFake
        {
            OnLink = (_, _) => throw publication,
            OnRemove = path => path.Contains(".tmp", StringComparison.Ordinal)
                ? throw cleanup
                : JsonlPhysicalFileSystem.Instance.RemoveAsync(path),
        };

        var failure = await Assert.ThrowsAsync<AggregateException>(
            () => GenerationRuns.EnsureAsync(request, files, platform: "darwin"));

        Assert.Equal([publication, cleanup], failure.InnerExceptions);
        Assert.Equal(source, await File.ReadAllTextAsync(request.SourcePath));
    }

    [Fact]
    public async Task ReportsSuccessWhenRedundantStageCleanupFails()
    {
        using var root = GenerationTempRoot.Create();
        var request = GenerationRequests.Request(root.Path);
        var cleanup = new InvalidOperationException("published stage cleanup failed");
        await File.WriteAllTextAsync(
            request.SourcePath,
            GenerationText.Lines([GenerationText.Header(0), GenerationText.Event0]));
        var files = new GenerationFileSystemFake
        {
            OnRemove = path => path.Contains(".tmp", StringComparison.Ordinal)
                ? throw cleanup
                : JsonlPhysicalFileSystem.Instance.RemoveAsync(path),
        };

        await GenerationRuns.EnsureAsync(request, files, platform: "darwin");

        Assert.Equal(ExpectedOneEvent, await File.ReadAllTextAsync(request.CurrentPath));
    }

    [Fact]
    public async Task SurfacesCandidateValidationErrorsAndCleanupErrorsWithoutPublishing()
    {
        using var root = GenerationTempRoot.Create();
        var request = GenerationRequests.Request(root.Path);
        var validation = new InvalidOperationException("candidate validation failed");
        var cleanup = new InvalidOperationException("cleanup failed");
        await File.WriteAllTextAsync(
            request.SourcePath,
            GenerationText.Lines([GenerationText.Header(0), GenerationText.Event0]));
        var files = new GenerationFileSystemFake { OnRemove = _ => throw cleanup };

        var failure = await Assert.ThrowsAsync<AggregateException>(() => GenerationRuns.EnsureAsync(
            request.WithVerifier((_, _, _, _, _, _) => Task.FromException<JsonlVerifiedGeneration>(validation)),
            files));

        Assert.Same(validation, failure.InnerExceptions[0]);
        Assert.Same(cleanup, failure.InnerExceptions[1]);
        Assert.False(File.Exists(request.CurrentPath));
    }

    [Theory]
    [InlineData("torn")]
    [InlineData("old")]
    [InlineData("invalid-json")]
    public async Task RejectsAStagedCandidateBeforePublication(string mode)
    {
        using var root = GenerationTempRoot.Create();
        var request = GenerationRequests.Request(root.Path);
        await File.WriteAllTextAsync(
            request.SourcePath,
            GenerationText.Lines([GenerationText.Header(0), GenerationText.Event0]));
        var files = new GenerationFileSystemFake
        {
            OnReadFile = async (path, token) =>
            {
                var bytes = await JsonlPhysicalFileSystem.Instance.ReadFileAsync(path, token);
                if (!path.Contains(".tmp", StringComparison.Ordinal))
                {
                    return bytes;
                }

                return mode switch
                {
                    "torn" => bytes[..^1],
                    "old" => Encoding.UTF8.GetBytes(
                        GenerationText.Lines([GenerationText.Header(0), GenerationText.Event0])),
                    _ => Encoding.UTF8.GetBytes(GenerationText.Lines([GenerationText.Header(V), "{not-json}"])),
                };
            },
        };

        var failure = await Assert.ThrowsAnyAsync<Exception>(() => GenerationRuns.EnsureAsync(request, files));

        var message = mode switch
        {
            "torn" => "current session generation has a torn physical tail",
            "old" => $"older than the supported v{V}",
            _ => "unparsable committed event at line 1",
        };
        Assert.Contains(message, Flatten(failure));
        Assert.Equal(["session.jsonl"], root.Names());
    }

    [Fact]
    public async Task UsesWindowsWriteThroughExclusivePublicationWithoutReplacingTheSource()
    {
        using var root = GenerationTempRoot.Create();
        var request = GenerationRequests.Request(root.Path);
        var source = GenerationText.Lines([GenerationText.Header(0), GenerationText.Event0]);
        await File.WriteAllTextAsync(request.SourcePath, source);
        var published = new List<(string From, string To)>();

        await GenerationRuns.EnsureAsync(request, platform: "win32", publishNewWin32: (from, to) =>
        {
            published.Add((from, to));
            File.Move(from, to);
            return Task.CompletedTask;
        });

        Assert.Single(published);
        Assert.Equal(request.CurrentPath, published[0].To);
        Assert.Equal(source, await File.ReadAllTextAsync(request.SourcePath));
        Assert.Equal(ExpectedOneEvent, await File.ReadAllTextAsync(request.CurrentPath));
    }

    [Fact]
    public async Task AcceptsAnIdenticalTargetThatWinsWindowsPublication()
    {
        using var root = GenerationTempRoot.Create();
        var request = GenerationRequests.Request(root.Path);
        await File.WriteAllTextAsync(
            request.SourcePath,
            GenerationText.Lines([GenerationText.Header(0), GenerationText.Event0]));

        await GenerationRuns.EnsureAsync(request, platform: "win32", publishNewWin32: async (_, to) =>
        {
            await File.WriteAllTextAsync(to, ExpectedOneEvent);
            throw new JsonlFileSystemException("EEXIST", "EEXIST");
        });

        Assert.DoesNotContain(root.Names(), name => name.Contains(".tmp", StringComparison.Ordinal));
        Assert.Equal(ExpectedOneEvent, await File.ReadAllTextAsync(request.CurrentPath));
    }

    [Theory]
    [InlineData("win32")]
    [InlineData("darwin")]
    public async Task PropagatesNonCollisionPublicationFailures(string platform)
    {
        using var root = GenerationTempRoot.Create();
        var request = GenerationRequests.Request(root.Path);
        var failure = new InvalidOperationException($"{platform} publication failed");
        await File.WriteAllTextAsync(
            request.SourcePath,
            GenerationText.Lines([GenerationText.Header(0), GenerationText.Event0]));
        var files = platform == "darwin"
            ? new GenerationFileSystemFake { OnLink = (_, _) => throw failure }
            : null;

        var observed = await Assert.ThrowsAsync<InvalidOperationException>(() => GenerationRuns.EnsureAsync(
            request,
            files,
            platform,
            publishNewWin32: platform == "win32" ? (_, _) => throw failure : null));

        Assert.Same(failure, observed);
        Assert.Equal(["session.jsonl"], root.Names());
    }

    [Fact]
    public async Task AcceptsAnIdenticalTargetThatWinsPosixPublication()
    {
        using var root = GenerationTempRoot.Create();
        var request = GenerationRequests.Request(root.Path);
        await File.WriteAllTextAsync(
            request.SourcePath,
            GenerationText.Lines([GenerationText.Header(0), GenerationText.Event0]));
        var raced = false;
        var files = new GenerationFileSystemFake
        {
            OnLink = (existing, target) =>
            {
                File.Move(existing, target);
                raced = true;
                throw new JsonlFileSystemException("EEXIST", "EEXIST");
            },
        };

        await GenerationRuns.EnsureAsync(request, files, platform: "darwin");

        Assert.True(raced);
        Assert.Equal(ExpectedOneEvent, await File.ReadAllTextAsync(request.CurrentPath));
    }

    [Fact]
    public async Task HonorsCancellationBeforeReadingAGeneration()
    {
        using var root = GenerationTempRoot.Create();
        using var cancellation = new CancellationTokenSource();
        var request = GenerationRequests.Request(root.Path)
            .With(cancellationToken: cancellation.Token);
        await File.WriteAllTextAsync(request.SourcePath, GenerationText.Lines([GenerationText.Header(0)]));
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => GenerationRuns.EnsureAsync(request));

        Assert.Equal(["session.jsonl"], root.Names());
    }

    [Fact]
    public async Task ReturnsMigratedEventsWhilePublicationIsStillWaitingForVerification()
    {
        using var root = GenerationTempRoot.Create();
        var request = GenerationRequests.Request(root.Path);
        var boundaryBase = """{"type":"turn/start","seq":0,"time":2,"data":{"turn":1,"text":""}}""";
        var padding = 1024 * 1024 - boundaryBase.Length;
        var boundaryEvent = boundaryBase.Replace(
            "\"text\":\"\"", $"\"text\":\"{new string('x', padding)}\"", StringComparison.Ordinal);
        var largeEvent = $$$"""
            {"type":"user/message","seq":1,"time":3,"surfaceOp":"append","data":{"id":"large-message","role":"user","source":{"kind":"user"},"content":[{"type":"text","text":"{{{new string('y', 1024 * 1024)}}}"}]}}
            """;
        var finalEvent = GenerationText.Event1.Replace("\"seq\":1", "\"seq\":2", StringComparison.Ordinal);
        await File.WriteAllTextAsync(
            request.SourcePath,
            GenerationText.Lines(
                [GenerationText.Header(0), boundaryEvent, largeEvent, finalEvent]));

        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var prepared = await JsonlGeneration.PrepareJsonlMigrationAsync(
            request.WithVerifier(async (path, compression, id, count, prefix, token) =>
            {
                entered.TrySetResult();
                await release.Task;
                return await Verification.Default(path, compression, id, count, prefix, token);
            }));

        Assert.Equal(3, prepared.Artifact.Events.Count);
        var publication = prepared.PublishAsync();
        Assert.Same(publication, prepared.PublishAsync());
        await entered.Task;
        Assert.False(File.Exists(request.CurrentPath));

        release.TrySetResult();
        await publication;
        var written = (await File.ReadAllTextAsync(request.CurrentPath))
            .TrimEnd('\n')
            .Split('\n');
        Assert.Equal(GenerationText.Header(V), written[0]);
        Assert.Equal([boundaryEvent, largeEvent, finalEvent], written[1..]);
    }

    [Fact]
    public async Task BatchesExactThresholdEncodedRowsWithoutRetainingAFinalPartialWrite()
    {
        using var root = GenerationTempRoot.Create();
        const int MiB = 1024 * 1024;
        int[] widths = [4 * MiB - 3, MiB - 3, MiB - 3, MiB - 3, MiB - 3];
        var adapter = new FakeGenerationFormatAdapter
        {
            EventEncoder = @event => new SessionJsonString(new string('x', widths[(int)@event.Seq])),
        };
        var request = GenerationRequests.Request(root.Path, JsonlCompression.None, adapter)
            .WithVerifier(Verification.Bytes);
        var events = Enumerable.Range(0, widths.Length)
            .Select(seq => GenerationText.Event0.Replace("\"seq\":0", $"\"seq\":{seq}", StringComparison.Ordinal));
        await File.WriteAllTextAsync(
            request.SourcePath,
            GenerationText.Lines([GenerationText.Header(0), .. events]));

        await GenerationRuns.EnsureAsync(request);

        var size = new FileInfo(request.CurrentPath).Length;
        Assert.True(size > 8 * MiB, $"current generation is only {size} bytes");
    }

    [Fact]
    public async Task FailsPublicationWithoutRerunningMigrationWhenTheSourceChanges()
    {
        using var root = GenerationTempRoot.Create();
        var restores = 0;
        var adapter = new FakeGenerationFormatAdapter
        {
            RestoreFactory = header =>
            {
                restores += 1;
                return new FakeGenerationFormatAdapter().CreateRestore(header);
            },
        };
        var request = GenerationRequests.Request(root.Path, JsonlCompression.None, adapter);
        var source = GenerationText.Lines([GenerationText.Header(0), GenerationText.Event0]);
        await File.WriteAllTextAsync(request.SourcePath, source);

        var prepared = await JsonlGeneration.PrepareJsonlMigrationAsync(
            request.WithVerifier(async (path, compression, id, count, prefix, token) =>
            {
                var verified = await Verification.Default(path, compression, id, count, prefix, token);
                await File.WriteAllTextAsync(
                    request.SourcePath, source + GenerationText.Lines([GenerationText.Event1]));
                return verified;
            }));

        await Assert.ThrowsAsync<JsonlGenerationSourceChangedException>(() => prepared.PublishAsync());
        Assert.Equal(1, restores);
        Assert.False(File.Exists(request.CurrentPath));
    }

    [Fact]
    public async Task RefusesMalformedStreamingInputsBeforePublication()
    {
        using var root = GenerationTempRoot.Create();
        var request = GenerationRequests.Request(root.Path);
        var bypass = request.WithVerifier((_, _, _, _, _, _) =>
            Task.FromException<JsonlVerifiedGeneration>(new InvalidOperationException("unused")));

        await File.WriteAllTextAsync(request.SourcePath, string.Empty);
        Assert.Contains(
            "empty or header-less",
            (await Assert.ThrowsAsync<SessionFormatException>(
                () => JsonlGeneration.PrepareJsonlMigrationAsync(bypass))).Message);

        await File.WriteAllTextAsync(request.SourcePath, GenerationText.Lines([GenerationText.Header(1)]));
        Assert.Contains(
            "filename identifies v0",
            (await Assert.ThrowsAsync<SessionFormatException>(
                () => JsonlGeneration.PrepareJsonlMigrationAsync(bypass))).Message);

        await File.WriteAllTextAsync(
            request.SourcePath,
            GenerationText.Lines([GenerationText.Header(0), "{bad json}", GenerationText.Event1]));
        Assert.Contains(
            "row 1 is not valid JSON",
            (await Assert.ThrowsAsync<SessionFormatException>(
                () => JsonlGeneration.PrepareJsonlMigrationAsync(bypass))).Message);

        // 坏行之后没有 turn/end：抑制器一直不释放，坏行与它之后的正文一起被丢掉。
        await File.WriteAllTextAsync(
            request.SourcePath,
            GenerationText.Lines([GenerationText.Header(0), "{bad json}", GenerationText.Event0]));
        var dropped = await JsonlGeneration.PrepareJsonlMigrationAsync(request);
        Assert.Empty(dropped.Artifact.Events);
        await dropped.PublishAsync();
    }

    [Fact]
    public async Task ChecksMigrationAndVerificationIdentitiesExactly()
    {
        using var root = GenerationTempRoot.Create();
        var verifyRoot = root.At("verify");
        Directory.CreateDirectory(verifyRoot);
        var currentPath = GenerationText.GenerationPath(verifyRoot, V, JsonlCompression.None);
        await File.WriteAllTextAsync(currentPath, GenerationText.Lines([GenerationText.Header(V)]));
        var statCount = 0;
        var runtime = JsonlGeneration.CreateRuntime(new JsonlGenerationRuntimeOverrides
        {
            FileSystem = new GenerationFileSystemFake
            {
                OnStat = async path =>
                {
                    var value = await JsonlPhysicalFileSystem.Instance.StatAsync(path);
                    return value with { CtimeNs = ++statCount };
                },
            },
        });

        Assert.Contains(
            "changed during verification",
            (await Assert.ThrowsAsync<InvalidOperationException>(() => runtime.VerifyAsync(
                currentPath, JsonlCompression.None, "generation-test", 0))).Message);

        var mismatchRoot = root.At("mismatch");
        Directory.CreateDirectory(mismatchRoot);
        var mismatch = GenerationRequests.Request(mismatchRoot);
        await File.WriteAllTextAsync(mismatch.SourcePath, GenerationText.Lines([GenerationText.Header(0)]));
        var mismatched = await JsonlGeneration.PrepareJsonlMigrationAsync(
            mismatch.WithVerifier(async (path, compression, id, count, prefix, token) =>
            {
                var verified = await Verification.Default(path, compression, id, count, prefix, token);
                return verified with { Digest = "different" };
            }));
        Assert.Contains(
            "changed during verification",
            (await Assert.ThrowsAsync<InvalidOperationException>(() => mismatched.PublishAsync())).Message);

        var current = GenerationRequests.Request(root.Path, JsonlCompression.None, null, V);
        Assert.Contains(
            "requires a historical source",
            (await Assert.ThrowsAsync<InvalidOperationException>(
                () => JsonlGeneration.PrepareJsonlMigrationAsync(current))).Message);

        var wrongRoot = root.At("wrong");
        Directory.CreateDirectory(wrongRoot);
        var wrong = GenerationRequests.Request(wrongRoot, JsonlCompression.None,
            new FakeGenerationFormatAdapter
            {
                RestoreFactory = header => new RetargetedRestore(
                    new FakeGenerationFormatAdapter().CreateRestore(header), 0),
            });
        await File.WriteAllTextAsync(wrong.SourcePath, GenerationText.Lines([GenerationText.Header(0)]));
        Assert.Contains(
            "migration returned v0",
            (await Assert.ThrowsAsync<InvalidOperationException>(
                () => JsonlGeneration.PrepareJsonlMigrationAsync(wrong))).Message);
    }

    [Fact]
    public async Task PropagatesAStreamedEncoderFailureThroughTheZstdPipeline()
    {
        using var root = GenerationTempRoot.Create();
        var failure = new InvalidOperationException("event encoder failed");
        var request = GenerationRequests.Request(root.Path, JsonlCompression.Zstd,
            new FakeGenerationFormatAdapter { EventEncoder = _ => throw failure });
        await File.WriteAllBytesAsync(request.SourcePath, GenerationText.EncodeZstd(0, GenerationText.Event0));

        var prepared = await JsonlGeneration.PrepareJsonlMigrationAsync(
            request.WithVerifier((_, _, _, _, _, _) =>
                Task.FromException<JsonlVerifiedGeneration>(new InvalidOperationException("unused"))));

        Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() => prepared.PublishAsync()));
        Assert.Equal(["session.jsonl.zstd"], root.Names());
    }

    [Fact]
    public async Task PropagatesAStreamedCompressorWriteFailureThroughStageCleanup()
    {
        using var root = GenerationTempRoot.Create();
        var request = GenerationRequests.Request(root.Path, JsonlCompression.Zstd);
        await File.WriteAllBytesAsync(request.SourcePath, GenerationText.EncodeZstd(0, GenerationText.Event0));
        var writes = 0;
        var files = new GenerationFileSystemFake
        {
            OnOpen = async (path, flags, mode) =>
            {
                var handle = await JsonlPhysicalFileSystem.Instance.OpenAsync(path, flags, mode);
                return new GenerationFileHandleFake(handle)
                {
                    OnWrite = bytes => ++writes > 1
                        ? throw new IOException("write failed")
                        : handle.WriteAsync(bytes),
                    OnClose = async () =>
                    {
                        await handle.CloseAsync();
                        throw new IOException("close failed");
                    },
                };
            },
        };

        var prepared = await JsonlGeneration.CreateRuntime(new JsonlGenerationRuntimeOverrides
        {
            FileSystem = files,
        }).PrepareAsync(request.WithVerifier((_, _, _, _, _, _) =>
            Task.FromException<JsonlVerifiedGeneration>(new InvalidOperationException("unused"))));

        var failure = await Assert.ThrowsAsync<AggregateException>(() => prepared.PublishAsync());
        Assert.Contains("failed to write and close migration stage", failure.Message);
    }

    private static string[] NamesOf(string directory) =>
        [.. Directory.GetFileSystemEntries(directory)
            .Select(entry => Path.GetFileName(entry)!)
            .Order(StringComparer.Ordinal)];

    /// <summary>用**本仓的写出方**产出一份"当前世代"的字节，放进一个独立目录。</summary>
    /// <param name="directory">独立目录。</param>
    /// <param name="compression">编码。</param>
    /// <returns>当前世代的字节。</returns>
    /// <remarks>
    /// 存在的理由见调用点：发布用的流式压缩与夹具用的一次性压缩在帧头上不一样，
    /// 所以"另一份迁移写出来的字节"只能由同一个写出方造出来。
    /// </remarks>
    private static async Task<byte[]> ProduceCurrentGenerationAsync(
        string directory,
        JsonlCompression compression)
    {
        Directory.CreateDirectory(directory);
        var request = GenerationRequests.Request(directory, compression);
        await File.WriteAllBytesAsync(
            request.SourcePath,
            compression == JsonlCompression.Zstd
                ? GenerationText.EncodeZstd(0, GenerationText.Event0)
                : Encoding.UTF8.GetBytes(
                    GenerationText.Lines([GenerationText.Header(0), GenerationText.Event0])));
        await GenerationRuns.EnsureAsync(request);
        return await File.ReadAllBytesAsync(request.CurrentPath);
    }

    private static PrepareJsonlMigrationOptions WithPaths(
        PrepareJsonlMigrationOptions request,
        string? sourcePath = null,
        string? currentPath = null) => new()
        {
            SourcePath = sourcePath ?? request.SourcePath,
            SourceVersion = request.SourceVersion,
            CurrentPath = currentPath ?? request.CurrentPath,
            Compression = request.Compression,
            Format = request.Format,
            VerifyCurrentFile = request.VerifyCurrentFile,
            ValidateHistoricalHeader = request.ValidateHistoricalHeader,
            ValidateRelatedSources = request.ValidateRelatedSources,
            CancellationToken = request.CancellationToken,
        };

    /// <summary>把一层层异常的消息收集起来，好对"哪一层说了那句话"不做过度约束。</summary>
    private static string Flatten(Exception error)
    {
        var text = new StringBuilder();
        for (var current = error; current is not null; current = current.InnerException)
        {
            text.Append(current.Message).Append(" | ");
        }

        if (error is AggregateException aggregate)
        {
            foreach (var inner in aggregate.InnerExceptions)
            {
                text.Append(Flatten(inner));
            }
        }

        return text.ToString();
    }

    /// <summary>把重建流的头版本改成另一个值（上游 spec 里那个"返回了错版本"的适配器）。</summary>
    private sealed class RetargetedRestore(ISessionFormatRestore inner, int version) : ISessionFormatRestore
    {
        public SessionFormatHeader Header { get; } = Retarget(inner.Header, version);

        public void DecodeRow(SessionJsonValue rowValue) => inner.DecodeRow(rowValue);

        public SessionFormatArtifact Finish()
        {
            var artifact = inner.Finish();
            return artifact with { Header = Retarget(artifact.Header, version) };
        }

        private static SessionFormatHeader Retarget(SessionFormatHeader header, int version)
        {
            var entries = header.Entries
                .Select(entry => entry.Key == "version"
                    ? new KeyValuePair<string, SessionJsonValue>("version", SessionJsonNumber.Of(version))
                    : entry)
                .ToList();
            return new SessionFormatHeader(entries);
        }
    }
}
