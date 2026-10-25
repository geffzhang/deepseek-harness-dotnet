namespace Dsh.Session.Persistence.Jsonl.Tests;

using System.Text;
using Dsh.Session;
using Dsh.Session.Format;
using Dsh.Session.Json;

/// <summary>一个用完即删的临时目录（上游 spec 的 <c>tempRoot()</c> 与 <c>afterEach</c> 的合体）。</summary>
/// <remarks>
/// <b>每条用例一个目录，而不是共用一个。</b> 这一层的断言大量形如"目录里只剩哪些名字"
/// （<c>readdir(root)</c>），共用目录会让它们互相看见对方的残留物，于是失败信息
/// 指向的是上一条用例的临时文件。
/// </remarks>
internal sealed class GenerationTempRoot : IDisposable
{
    private GenerationTempRoot(string path) => Path = path;

    /// <summary>目录的绝对路径。</summary>
    public string Path { get; }

    /// <summary>建一个临时目录。</summary>
    /// <returns>句柄。</returns>
    public static GenerationTempRoot Create()
    {
        var path = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(),
            "dsh-jsonl-generation-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return new GenerationTempRoot(path);
    }

    /// <summary>目录里某个名字的绝对路径。</summary>
    /// <param name="name">条目名。</param>
    /// <returns>绝对路径。</returns>
    public string At(string name) => System.IO.Path.Combine(Path, name);

    /// <summary>目录里的条目名，按序数排序。</summary>
    /// <returns>条目名。</returns>
    public string[] Names() =>
        [.. Directory.GetFileSystemEntries(Path)
            .Select(entry => System.IO.Path.GetFileName(entry)!)
            .Order(StringComparer.Ordinal)];

    /// <summary>删掉整个目录；清理失败不算用例失败。</summary>
    public void Dispose()
    {
        try
        {
            Directory.Delete(Path, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}

/// <summary>造 JSONL 字节与路径的那组纯函数（上游 spec 顶部的 <c>line</c> / <c>header</c> / <c>generationPath</c>）。</summary>
internal static class GenerationText
{
    /// <summary>当前格式版本。</summary>
    public const int CurrentVersion = SessionFormats.Version;

    /// <summary>一条 <c>turn/start</c>。</summary>
    public const string Event0 = """{"type":"turn/start","seq":0,"time":2,"data":{"turn":1}}""";

    /// <summary>一条 <c>turn/end</c>。</summary>
    public const string Event1 = """{"type":"turn/end","seq":1,"time":3,"data":{"turn":1,"reason":{"kind":"completed"}}}""";

    /// <summary>造一份物理头。</summary>
    /// <param name="version">版本号。</param>
    /// <param name="id">会话标识。</param>
    /// <returns>JSON 文本（无换行）。</returns>
    /// <remarks>
    /// <b><c>isSeeded</c> 从 v2 起才有。</b> 这不是风格问题：v0/v1 的头上根本没有这个键，
    /// 而这一层要测的第一条就是"文件名说 v0、头说 v1"那类错位；夹具若给 v0 也带上
    /// <c>isSeeded</c>，就再也测不出"少了它"与"多了它"的区别。
    /// </remarks>
    public static string Header(int version, string id = "generation-test") =>
        version >= 2
            ? $$"""{"type":"session","version":{{version}},"id":"{{id}}","createdAt":1,"delegationDepth":0,"isSeeded":false}"""
            : $$"""{"type":"session","version":{{version}},"id":"{{id}}","createdAt":1,"delegationDepth":0}""";

    /// <summary>把若干 JSON 文本接成一份文件内容，每段一行。</summary>
    /// <param name="rows">行（不带换行）。</param>
    /// <returns>带换行的文本。</returns>
    public static string Lines(params IEnumerable<string> rows)
    {
        var text = new StringBuilder();
        foreach (var row in rows)
        {
            text.Append(row).Append('\n');
        }

        return text.ToString();
    }

    /// <summary>某个版本与编码下的世代文件名（上游 <c>generationPath</c>）。</summary>
    /// <param name="root">目录。</param>
    /// <param name="version">版本。</param>
    /// <param name="compression">编码。</param>
    /// <returns>绝对路径。</returns>
    public static string GenerationPath(string root, int version, JsonlCompression compression) =>
        Path.Combine(root, JsonlNaming.GenerationLogFilename(version, compression));

    /// <summary>写成 zstd 容器的一份源：头单独一帧，正文一帧。</summary>
    /// <param name="version">头版本。</param>
    /// <param name="rows">正文行（不带换行）。</param>
    /// <returns>容器字节。</returns>
    public static byte[] EncodeZstd(int version, params IEnumerable<string> rows)
    {
        var list = rows.ToList();
        var frames = new List<byte[]>
        {
            JsonlZstdCodec.CompressFrame(Lines([Header(version)])),
        };
        if (list.Count > 0)
        {
            frames.Add(JsonlZstdCodec.CompressFrame(Lines(list)));
        }

        return [.. frames.SelectMany(frame => frame)];
    }

    /// <summary>把一份 zstd 容器解码回 JSONL 文本。</summary>
    /// <param name="path">文件路径。</param>
    /// <returns>明文。</returns>
    /// <exception cref="InvalidOperationException">容器里有撕裂尾巴。</exception>
    public static string DecodeZstdJsonl(string path)
    {
        var bytes = File.ReadAllBytes(path);
        var scan = JsonlZstdFrames.Scan(bytes);
        if (scan.TornStart is not null)
        {
            throw new InvalidOperationException("expected no torn tail");
        }

        var text = new StringBuilder();
        foreach (var frame in scan.Frames)
        {
            text.Append(Encoding.UTF8.GetString(
                JsonlZstdCodec.DecompressFrame(bytes.AsSpan(frame.Start, frame.End - frame.Start))));
        }

        return text.ToString();
    }

    /// <summary>解析一段 JSON 文本。</summary>
    /// <param name="text">文本。</param>
    /// <returns>值。</returns>
    public static SessionJsonValue Parse(string text) => SessionJsonText.Parse(text);

    /// <summary>把一份值渲染成 JSON 文本（无换行）。</summary>
    /// <param name="value">值。</param>
    /// <returns>文本。</returns>
    public static string Render(SessionJsonValue value) => SessionJsonText.Render(value);
}

/// <summary>
/// 上游 spec 里那个假格式适配器（<c>adapter()</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>它故意什么都不做。</b> 迁移算法要与"格式怎么变"解耦，所以这一层的用例用
/// "行进、行出"的假适配器：唯一被改写的是<b>头的版本号</b>（这正是迁移的定义），
/// 正文一行不动。于是任何一处失败都只能归因于发布链，而不是某条迁移边。
/// </para>
/// <para>
/// <b><c>CreateRestore</c> 会给头补上 <c>isSeeded</c>。</b> 上游的假适配器写的是
/// <c>{...headerValue, version: currentVersion, isSeeded: false}</c>；本仓的
/// <see cref="SessionFormatHeader"/> 在构造时校验必填项，所以这个"补"必须真做出来，
/// 否则一份 v0 头（本来就没有这个键）根本构造不出当前格式的头。
/// </para>
/// </remarks>
internal sealed class FakeGenerationFormatAdapter(int? currentVersion = null) : IJsonlGenerationFormatAdapter
{
    /// <summary>建流的替换实现；空表示默认的"行进、行出"。</summary>
    public Func<SessionJsonValue, ISessionFormatRestore>? RestoreFactory { get; init; }

    /// <summary>正文行的编码器；空表示原样交出。</summary>
    public Func<SessionFormatEvent, SessionJsonValue?>? EventEncoder { get; init; }

    /// <summary>"政策拒绝"的判定；空表示什么都不算。</summary>
    public Func<Exception, bool>? Unsupported { get; init; }

    /// <inheritdoc />
    public int CurrentVersion { get; } = currentVersion ?? SessionFormats.Version;

    /// <inheritdoc />
    public bool IsUnsupportedMigrationError(Exception error) => Unsupported?.Invoke(error) ?? false;

    /// <inheritdoc />
    public ISessionFormatRestore CreateRestore(SessionJsonValue header) =>
        RestoreFactory is null
            ? new FakeRestore(header, CurrentVersion)
            : RestoreFactory(header);

    /// <inheritdoc />
    /// <remarks>
    /// <b>去掉 <c>isSeeded</c> 再按版本补回。</b> 上游是
    /// <c>const { isSeeded, ...header } = value</c> 然后按 <c>currentVersion</c> 决定补不补；
    /// 顺序也照抄（<c>isSeeded</c> 因此总在最后一个键上），因为写出方的字节是可比对的。
    /// </remarks>
    public SessionJsonValue EncodeHeader(SessionFormatHeader header, long inheritedEventCount)
    {
        var entries = header.Entries.Where(entry => entry.Key != "isSeeded").ToList();
        if (CurrentVersion == 0)
        {
            return new SessionJsonObject(entries);
        }

        if (CurrentVersion >= 2)
        {
            entries.Add(new("isSeeded", SessionJsonBoolean.Of(header.IsSeeded)));
        }

        return new SessionJsonObject(entries);
    }

    /// <inheritdoc />
    public SessionJsonValue EncodeEvent(SessionFormatEvent @event) =>
        EventEncoder is null ? @event : EventEncoder(@event)!;

    /// <summary>默认的"行进、行出"重建流。</summary>
    private sealed class FakeRestore : ISessionFormatRestore
    {
        private readonly List<SessionFormatEvent> _rows = [];

        public FakeRestore(SessionJsonValue headerValue, int currentVersion)
        {
            var source = (SessionJsonObject)headerValue;
            var entries = new List<KeyValuePair<string, SessionJsonValue>>();
            foreach (var entry in source.Entries)
            {
                if (entry.Key == "isSeeded")
                {
                    continue;
                }

                entries.Add(entry.Key == "version"
                    ? new("version", SessionJsonNumber.Of(currentVersion))
                    : entry);
            }

            entries.Add(new("isSeeded", SessionJsonBoolean.False));
            Header = new SessionFormatHeader(entries);
        }

        public SessionFormatHeader Header { get; }

        public void DecodeRow(SessionJsonValue rowValue) => _rows.Add(SessionFormatEvent.Snapshot(rowValue));

        public SessionFormatArtifact Finish() => new(Header, 0, _rows);
    }
}

/// <summary>造一次迁移请求（上游 <c>options()</c>）。</summary>
internal static class GenerationRequests
{
    /// <summary>造一份"源 v0、目标当前版本"的请求。</summary>
    /// <param name="root">目录。</param>
    /// <param name="compression">编码。</param>
    /// <param name="format">格式适配器；空表示默认假适配器。</param>
    /// <param name="sourceVersion">源版本。</param>
    /// <returns>请求。</returns>
    public static PrepareJsonlMigrationOptions Request(
        string root,
        JsonlCompression compression = JsonlCompression.None,
        IJsonlGenerationFormatAdapter? format = null,
        int sourceVersion = 0)
    {
        var adapter = format ?? new FakeGenerationFormatAdapter();
        return new PrepareJsonlMigrationOptions
        {
            SourcePath = GenerationText.GenerationPath(root, sourceVersion, compression),
            SourceVersion = sourceVersion,
            CurrentPath = GenerationText.GenerationPath(root, adapter.CurrentVersion, compression),
            Compression = compression,
            Format = adapter,
            VerifyCurrentFile = Verification.Default,
        };
    }

    /// <summary>换一个校验器，其余照旧。</summary>
    /// <param name="request">请求。</param>
    /// <param name="verifier">校验器。</param>
    /// <returns>改动后的请求。</returns>
    public static PrepareJsonlMigrationOptions WithVerifier(
        this PrepareJsonlMigrationOptions request,
        JsonlCurrentFileVerifier verifier) => new()
        {
            SourcePath = request.SourcePath,
            SourceVersion = request.SourceVersion,
            CurrentPath = request.CurrentPath,
            Compression = request.Compression,
            Format = request.Format,
            ValidateRelatedSources = request.ValidateRelatedSources,
            ValidateHistoricalHeader = request.ValidateHistoricalHeader,
            CancellationToken = request.CancellationToken,
            VerifyCurrentFile = verifier,
        };

    /// <summary>换一组注入点，其余照旧。</summary>
    /// <param name="request">请求。</param>
    /// <param name="validateHistoricalHeader">头校验。</param>
    /// <param name="validateRelatedSources">相关源校验。</param>
    /// <param name="cancellationToken">取消。</param>
    /// <returns>改动后的请求。</returns>
    public static PrepareJsonlMigrationOptions With(
        this PrepareJsonlMigrationOptions request,
        Func<SessionJsonValue, Task>? validateHistoricalHeader = null,
        Func<Task>? validateRelatedSources = null,
        CancellationToken cancellationToken = default) => new()
        {
            SourcePath = request.SourcePath,
            SourceVersion = request.SourceVersion,
            CurrentPath = request.CurrentPath,
            Compression = request.Compression,
            Format = request.Format,
            VerifyCurrentFile = request.VerifyCurrentFile,
            ValidateHistoricalHeader = validateHistoricalHeader,
            ValidateRelatedSources = validateRelatedSources,
            CancellationToken = cancellationToken,
        };
}

/// <summary>两个校验器：走真实实现的那个，以及只算字节与摘要的那个。</summary>
internal static class Verification
{
    /// <summary>真实的当前世代校验（上游 <c>verifier()</c>）。</summary>
    public static JsonlCurrentFileVerifier Default { get; } =
        (path, compression, expectedId, expectedEventCount, expectedPrefix, cancellationToken) =>
            JsonlGeneration.VerifyJsonlCurrentGenerationAsync(
                path, compression, expectedId, expectedEventCount, expectedPrefix);

    /// <summary>只读字节、只算摘要，不解释内容（上游 <c>byteVerifier</c>）。</summary>
    public static JsonlCurrentFileVerifier Bytes { get; } = async (
        path, compression, expectedId, expectedEventCount, expectedPrefix, cancellationToken) =>
    {
        var bytes = await File.ReadAllBytesAsync(path, cancellationToken);
        return new JsonlVerifiedGeneration(
            await JsonlPhysicalFileSystem.Instance.StatAsync(path),
            bytes.Length,
            Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant());
    };
}

/// <summary>一个可以逐方法替换的物理文件系统（上游 <c>createJsonlGenerationTestRuntime</c> 的 <c>fs</c> 参数）。</summary>
/// <remarks>
/// <b>默认全部转发到真实磁盘。</b> 每条用例只替换它关心的那一个方法——这不是偷懒：
/// 这一层要测的正是在**真磁盘**上"某个时刻返回了别的东西"这类时序；换成全假的内存
/// 文件系统会把 <c>EEXIST</c>/<c>ENOENT</c> 的真实来源（.NET 的异常与它的
/// <c>HResult</c>）一并换掉，于是测的就不再是发布链，而是测试替身自己。
/// </remarks>
internal sealed class GenerationFileSystemFake : JsonlPhysicalFileSystem
{
    /// <summary><c>open</c> 的替换实现。</summary>
    public Func<string, string, int?, Task<IJsonlGenerationFileHandle>>? OnOpen { get; init; }

    /// <summary><c>readFile</c> 的替换实现。</summary>
    public Func<string, CancellationToken, Task<byte[]>>? OnReadFile { get; init; }

    /// <summary><c>readdir</c> 的替换实现。</summary>
    public Func<string, Task<IReadOnlyList<string>>>? OnReadDir { get; init; }

    /// <summary><c>stat</c> 的替换实现。</summary>
    public Func<string, Task<JsonlPhysicalIdentity>>? OnStat { get; init; }

    /// <summary><c>lstat</c> 的替换实现。</summary>
    public Func<string, Task<JsonlPathInfo>>? OnLStat { get; init; }

    /// <summary><c>link</c> 的替换实现。</summary>
    public Func<string, string, Task>? OnLink { get; init; }

    /// <summary><c>rm</c> 的替换实现。</summary>
    public Func<string, Task>? OnRemove { get; init; }

    /// <inheritdoc />
    public override Task<IJsonlGenerationFileHandle> OpenAsync(string path, string flags, int? mode = null) =>
        OnOpen is null ? base.OpenAsync(path, flags, mode) : OnOpen(path, flags, mode);

    /// <inheritdoc />
    public override Task<byte[]> ReadFileAsync(string path, CancellationToken cancellationToken = default) =>
        OnReadFile is null ? base.ReadFileAsync(path, cancellationToken) : OnReadFile(path, cancellationToken);

    /// <inheritdoc />
    public override Task<IReadOnlyList<string>> ReadDirAsync(string path) =>
        OnReadDir is null ? base.ReadDirAsync(path) : OnReadDir(path);

    /// <inheritdoc />
    public override Task<JsonlPhysicalIdentity> StatAsync(string path) =>
        OnStat is null ? base.StatAsync(path) : OnStat(path);

    /// <inheritdoc />
    public override Task<JsonlPathInfo> LStatAsync(string path) =>
        OnLStat is null ? base.LStatAsync(path) : OnLStat(path);

    /// <inheritdoc />
    public override Task LinkAsync(string existingPath, string newPath) =>
        OnLink is null ? base.LinkAsync(existingPath, newPath) : OnLink(existingPath, newPath);

    /// <inheritdoc />
    public override Task RemoveAsync(string path) =>
        OnRemove is null ? base.RemoveAsync(path) : OnRemove(path);
}

/// <summary>一个可以逐方法替换的句柄。</summary>
internal sealed class GenerationFileHandleFake(IJsonlGenerationFileHandle inner) : IJsonlGenerationFileHandle
{
    /// <summary>写入的替换实现。</summary>
    public Func<ReadOnlyMemory<byte>, Task>? OnWrite { get; init; }

    /// <summary><c>sync</c> 的替换实现。</summary>
    public Func<Task>? OnSync { get; init; }

    /// <summary><c>close</c> 的替换实现。</summary>
    public Func<Task>? OnClose { get; init; }

    /// <inheritdoc />
    public Task WriteAsync(ReadOnlyMemory<byte> bytes) => OnWrite is null ? inner.WriteAsync(bytes) : OnWrite(bytes);

    /// <inheritdoc />
    public Task SyncAsync() => OnSync is null ? inner.SyncAsync() : OnSync();

    /// <inheritdoc />
    public Task CloseAsync() => OnClose is null ? inner.CloseAsync() : OnClose();
}

/// <summary>造一份运行时并把产物读回来（上游 <c>ensureWithOverrides</c> / <c>ensureJsonlGenerationCurrent</c>）。</summary>
internal static class GenerationRuns
{
    /// <summary>跑一次完整的"准备 → 发布"。</summary>
    /// <param name="request">请求。</param>
    /// <param name="files">文件系统替换。</param>
    /// <param name="platform">平台标识。</param>
    /// <param name="randomToken">临时名随机段。</param>
    /// <param name="publishNewWin32">Windows 独占发布。</param>
    /// <param name="barrier">时序注入点。</param>
    /// <returns>发布后的当前世代字节与身份。</returns>
    public static async Task<(JsonlPhysicalIdentity Identity, byte[] Bytes)> EnsureAsync(
        PrepareJsonlMigrationOptions request,
        GenerationFileSystemFake? files = null,
        string? platform = null,
        Func<string>? randomToken = null,
        Func<string, string, Task>? publishNewWin32 = null,
        Func<JsonlGenerationBarrierPhase, int, Task>? barrier = null)
    {
        var runtime = JsonlGeneration.CreateRuntime(new JsonlGenerationRuntimeOverrides
        {
            FileSystem = files,
            Platform = platform,
            RandomToken = randomToken,
            PublishNewWin32 = publishNewWin32,
            Barrier = barrier,
        });

        // 上游在这条路上把校验器换成"运行时自己的 verify"，除非调用方另给了校验器。
        var prepared = await runtime.PrepareAsync(ReferenceEquals(request.VerifyCurrentFile, Verification.Default)
            ? request.WithVerifier((path, compression, id, count, prefix, token) =>
                runtime.VerifyAsync(path, compression, id, count, prefix))
            : request);
        var identity = await prepared.PublishAsync();
        return (identity, await File.ReadAllBytesAsync(request.CurrentPath));
    }
}
