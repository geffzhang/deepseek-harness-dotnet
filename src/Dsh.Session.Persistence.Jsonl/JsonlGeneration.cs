namespace Dsh.Session.Persistence.Jsonl;

using System.Collections;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using Dsh.Ai;
using Dsh.Session;
using Dsh.Session.Format;
using Dsh.Session.Format.Catalog;
using Dsh.Session.Json;
using Dsh.Session.Persistence;
using ZstdSharp;

/// <summary>一份历史源解码出来的东西：当前逻辑产物 + 源的物理身份。</summary>
/// <param name="Artifact">迁移出来的当前格式产物。</param>
/// <param name="Identity">读它那一刻的物理身份，供稍后核对源有没有被改。</param>
public sealed record DecodedJsonlSource(SessionFormatArtifact Artifact, JsonlPhysicalIdentity Identity);

/// <summary>JSONL 会话产物的整世代落盘：物理编码、精确源身份、不可变世代文件、独占发布。</summary>
/// <remarks>
/// <para>
/// <b>这一层与格式层的分工是"值 vs 字节"。</b> 格式包只转换已解析的 JSON 值；本层负责
/// 物理编码（纯文本 / zstd 帧）、源文件身份、不可变世代文件，以及两条后缀共用的
/// 独占当前世代发布。所以它认识文件、认识帧、认识 <c>stat</c>，但不认识任何事件类型的语义。
/// </para>
/// <para>
/// <b>整条发布链的顺序是契约，不是实现细节：</b>
/// 独占新建临时文件 → 流式写 → <c>fsync</c> → 隔离校验 → 重读源身份 → 独占改名 → 删冗余临时名。
/// 每一步换位置都会让某一类崩溃变成"世代已经换了但字节不全"：
/// 比如把 <c>fsync</c> 挪到改名之后，掉电就会留下一个内容为空的当前世代；
/// 把"重读源身份"挪到校验之前，一份在迁移期间被追加过的源会被当成没变。
/// </para>
/// <para>
/// <b>它不是线程安全的，也不需要是。</b> 每个会话在任一时刻只有一个写者（这是后端的
/// 单写者纪律），跨进程的互斥由租约层负责。这里要防的是**另一个进程/另一次迁移**同时
/// 发布同一个当前世代，而那件事靠文件系统的独占语义解决，不靠锁。
/// </para>
/// </remarks>
public static class JsonlGeneration
{
    /// <summary>一次同步编码切片的上限（上游 <c>MIGRATION_WORK_CHUNK_BYTES</c>）。</summary>
    public const int MigrationWorkChunkBytes = 1024 * 1024;

    /// <summary>一次物理写入的上限（上游 <c>MIGRATION_WRITE_CHUNK_BYTES</c>）。</summary>
    public const int MigrationWriteChunkBytes = 4 * 1024 * 1024;

    /// <summary>同步切片的让出间隔，毫秒（上游 <c>MIGRATION_DECODE_YIELD_INTERVAL_MS</c>）。</summary>
    public const int MigrationDecodeYieldIntervalMs = 500;

    private static readonly IJsonlGenerationRuntime DefaultRuntime = CreateRuntime();

    /// <summary>用固定的文件系统与发布依赖造一组世代操作（上游 <c>createJsonlGenerationRuntime</c>）。</summary>
    /// <param name="overrides">确定性的文件系统、平台与竞态依赖。</param>
    /// <returns>绑定好的世代操作。</returns>
    public static IJsonlGenerationRuntime CreateRuntime(JsonlGenerationRuntimeOverrides? overrides = null) =>
        new GenerationRuntime(new Internals(
            overrides?.FileSystem ?? JsonlPhysicalFileSystem.Instance,
            overrides?.RandomToken ?? DefaultRandomToken,
            overrides?.Platform ?? CurrentPlatform,
            overrides?.PublishNewWin32 ?? JsonlPhysicalFileSystem.PublishNewFile,
            overrides?.Barrier ?? NoBarrier));

    /// <summary>读一份文件的一个稳定修订（上游 <c>readStableJsonlFile</c>）。</summary>
    /// <param name="path">要读的世代文件。</param>
    /// <param name="cancellationToken">取消。</param>
    /// <returns>稳定字节（或已提交前缀）与它们的 stat 身份。</returns>
    public static Task<StablePhysicalFile> ReadStableJsonlFileAsync(
        string path,
        CancellationToken cancellationToken = default) => DefaultRuntime.ReadStableAsync(path, cancellationToken);

    /// <summary>解码并迁移一个历史世代，但不写它的后继（上游 <c>prepareJsonlMigration</c>）。</summary>
    /// <param name="options">已解析的源、当前目标、格式适配器与取消。</param>
    /// <returns>当前产物，以及一个幂等的显式发布操作。</returns>
    public static Task<PreparedJsonlMigration> PrepareJsonlMigrationAsync(PrepareJsonlMigrationOptions options) =>
        DefaultRuntime.PrepareAsync(options);

    /// <summary>校验一份完整的当前世代（上游 <c>verifyJsonlCurrentGeneration</c>）。</summary>
    /// <param name="path">暂存或竞争中的当前世代路径。</param>
    /// <param name="compression">配置的物理编码。</param>
    /// <param name="expectedId">头里应有的会话标识。</param>
    /// <param name="expectedEventCount">解码之后应有的人数。</param>
    /// <param name="expectedPrefix">已校验的迁移前缀；此时允许后面有追加尾巴。</param>
    /// <returns>供发布比对用的稳定物理身份与摘要。</returns>
    public static Task<JsonlVerifiedGeneration> VerifyJsonlCurrentGenerationAsync(
        string path,
        JsonlCompression compression,
        string expectedId,
        int expectedEventCount,
        JsonlExpectedPrefix? expectedPrefix = null) =>
        DefaultRuntime.VerifyAsync(path, compression, expectedId, expectedEventCount, expectedPrefix);

    /// <summary>通过共享流式解析器读一份稳定源，但不发布任何世代（上游 <c>readDecodedJsonlSource</c>）。</summary>
    /// <param name="path">选中的源世代路径。</param>
    /// <param name="version">由文件名标识的物理源版本。</param>
    /// <param name="compression">源编码。</param>
    /// <param name="format">编解码/重建工厂，与当前世代发布无关。</param>
    /// <param name="cancellationToken">读源与解码让出期间观察的取消。</param>
    /// <returns>解码产物与物理源身份。</returns>
    /// <exception cref="SessionFormatException">物理解码失败。</exception>
    /// <remarks>
    /// <b>只有"物理解码失败"会被翻成 <see cref="SessionFormatException"/>。</b>
    /// 存储、取消与"不支持迁移"的错误保持原类别——把它们一起翻掉，用户就无法区分
    /// "这份数据坏了"与"这份数据我们这一版不认"。
    /// </remarks>
    public static async Task<DecodedJsonlSource> ReadDecodedJsonlSourceAsync(
        string path,
        int version,
        JsonlCompression compression,
        IJsonlGenerationFormatAdapter format,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(format);

        var source = await ReadStableJsonlFileAsync(path, cancellationToken).ConfigureAwait(false);
        SessionFormatArtifact artifact;
        try
        {
            artifact = await DecodeStreamingMigrationAsync(
                source.Bytes, compression, version, format, validateHistoricalHeader: null, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception error) when (error is not SessionFormatException && !cancellationToken.IsCancellationRequested)
        {
            throw new SessionFormatException(error.Message, error);
        }

        return new DecodedJsonlSource(artifact, source.Identity);
    }

    /// <summary>把五个字段拼成一个可逐字比较的身份串。</summary>
    /// <param name="identity">身份。</param>
    /// <returns>拼串。</returns>
    internal static string Identity(JsonlPhysicalIdentity identity) =>
        $"{identity.Dev}:{identity.Ino}:{identity.Size}:{identity.MtimeNs}:{identity.CtimeNs}";

    private static string CurrentPlatform =>
        OperatingSystem.IsWindows() ? "win32" : OperatingSystem.IsMacOS() ? "darwin" : "linux";

    private static string DefaultRandomToken() =>
        Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant();

    private static Task NoBarrier(JsonlGenerationBarrierPhase phase, int attempt) => Task.CompletedTask;

    private static bool IsEexist(Exception error) => error is JsonlFileSystemException { Code: "EEXIST" };

    private static bool IsErrno(Exception error) => error is JsonlFileSystemException;

    private static bool IsWin32(Internals internals) => internals.Platform == "win32";

    /// <summary>一次读取算出的稳定快照；两次读之间身份变了就按"已提交前缀"收尾。</summary>
    /// <remarks>
    /// <para>
    /// <b>重试一次是有意的，第二次之后就放弃</b>：如果写者一直在追加，永远等下去就是饥饿。
    /// 第二次读到的字节可能比第一次读时文件更长，此时**截到第一次的 size**——
    /// 那段前缀是第一次读取时就已经提交的内容，可以安全地当作"这份世代的稳定内容"。
    /// </para>
    /// <para>
    /// <b>为什么不用"读两次字节相同"来判稳定。</b> 追加型写者会让两次读取的字节永远不同，
    /// 而这类文件恰恰是常态。用 stat 身份判"这期间有没有人动过"才是对的判据。
    /// </para>
    /// </remarks>
    private static async Task<StablePhysicalFile> ReadStableSnapshotAsync(
        string path,
        CancellationToken cancellationToken,
        Internals internals)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var before = await internals.FileSystem.StatAsync(path).ConfigureAwait(false);
        for (var attempt = 0; ; attempt++)
        {
            var bytes = await internals.FileSystem.ReadFileAsync(path, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            var after = await internals.FileSystem.StatAsync(path).ConfigureAwait(false);
            if (Identity(before) == Identity(after))
            {
                cancellationToken.ThrowIfCancellationRequested();
                return new StablePhysicalFile(bytes, after);
            }

            if (attempt == 1)
            {
                var committed = before.Size < bytes.Length ? (int)before.Size : bytes.Length;
                return new StablePhysicalFile(bytes[..committed], before);
            }

            before = after;
        }
    }

    /// <summary>只解析版本判别字段，不校验任何版本专属字段。</summary>
    /// <remarks>
    /// <b>这一步故意比格式层宽松。</b> 它要回答的唯一问题是"这份物理头自称哪一版"，
    /// 好在迁移之前就发现"文件名与头不符"。要是顺手把 <c>isSeeded</c> 之类的结构一起校验，
    /// 一份 v0 头就会被报成"字段不全"，而真正该说的是"文件名说 v0、头说 v1"。
    /// </remarks>
    private static int StoredVersion(SessionJsonValue header)
    {
        if (header is not SessionJsonObject @object)
        {
            throw new SessionFormatException("corrupt session log: first line is not a JSON object");
        }

        var version = @object.Get("version");
        // 安全整数：JS 的 Number.isSafeInteger 就是"整数值且 |v| ≤ 2^53-1"。
        // `-0` 走不到这里——本仓的 JSON 解析器在解析期就拒了它（`C158`），
        // 上游是在这一步才拒；两侧都拒，只有诊断主语不同。
        if (version is not SessionJsonNumber number
            || !double.IsInteger(number.Value)
            || Math.Abs(number.Value) > 9007199254740991d
            || number.Value < 0)
        {
            throw new SessionFormatException(
                "corrupt session log: header version is not a non-negative safe integer");
        }

        return (int)number.Value;
    }

    private static SessionJsonValue ParseJson(string text, string subject)
    {
        try
        {
            return SessionJsonText.Parse(text);
        }
        catch (SessionFormatException error)
        {
            throw new SessionFormatException($"corrupt session log: {subject} is not valid JSON", error);
        }
    }

    /// <summary>只保留一个跨帧记录片段的增量 JSONL 解析器（上游 <c>MigratingJsonlRows</c>）。</summary>
    /// <remarks>
    /// <para>
    /// <b>它与可读日志扫描器（<see cref="JsonlLogScanner"/>）是两份实现，不是重复。</b>
    /// 两者拥有的恢复语义不同：迁移要的是"坏行之后的第一个 <c>turn/end</c> 把第一条错误抛出来"，
    /// 而扫描器还要维护"从哪里可以安全追加"的游标。上游在同一处标了 <c>jscpd:ignore</c>，
    /// 理由就是它们**看起来**一样但判据不同。
    /// </para>
    /// <para>
    /// <b>跨帧片段必须复制。</b> 解码器可能在 <c>Write</c> 返回之后复用它的输出缓冲。
    /// 整行（块内自带换行）可以直接解析，尾巴一律抄走。
    /// </para>
    /// </remarks>
    private sealed class MigratingJsonlRows(ISessionFormatRestore restore)
    {
        private readonly List<byte[]> _fragments = [];
        private int _fragmentBytes;
        private int _rowIndex;
        private Exception? _issue;

        /// <summary>吃掉头之后（已独立解码）的纯文本字节。</summary>
        /// <param name="chunk">字节块。</param>
        public void Write(ReadOnlySpan<byte> chunk)
        {
            var lineStart = 0;
            while (true)
            {
                var newline = chunk[lineStart..].IndexOf((byte)0x0A);
                if (newline < 0)
                {
                    break;
                }

                newline += lineStart;
                var fragment = chunk[lineStart..newline];
                ReadOnlySpan<byte> line = fragment;
                if (_fragments.Count > 0)
                {
                    if (fragment.Length > 0)
                    {
                        _fragments.Add(fragment.ToArray());
                    }

                    line = Concat(_fragments, _fragmentBytes + fragment.Length);
                    _fragments.Clear();
                    _fragmentBytes = 0;
                }

                Consume(line);
                lineStart = newline + 1;
            }

            if (lineStart < chunk.Length)
            {
                var tail = chunk[lineStart..].ToArray();
                _fragments.Add(tail);
                _fragmentBytes += tail.Length;
            }
        }

        /// <summary>结构完整的 Zstandard 帧不许把一条记录切成两半。</summary>
        public void AssertCompleteFramesEndOnRecord()
        {
            if (_fragments.Count > 0)
            {
                throw new SessionFormatException(
                    "corrupt Zstandard session log: complete frame contains a torn JSONL record");
            }
        }

        /// <summary>收尾并交出产物。</summary>
        /// <returns>产物。</returns>
        public SessionFormatArtifact Finish() => restore.Finish();

        private void Consume(ReadOnlySpan<byte> line)
        {
            var index = _rowIndex;
            _rowIndex += 1;
            SessionJsonValue row;
            try
            {
                row = SessionJsonText.Parse(line);
            }
            catch (SessionFormatException error)
            {
                _issue ??= new SessionFormatException($"corrupt session log: row {index + 1} is not valid JSON", error);
                return;
            }

            if (_issue is not null)
            {
                // 抑制器的释放点：坏行之后读到 turn/end，就把**第一条**错误重新抛出来。
                if (row is SessionJsonObject @object
                    && @object.Get("type") is SessionJsonString { Value: "turn/end" })
                {
                    throw _issue;
                }

                return;
            }

            restore.DecodeRow(row);
        }

        private static byte[] Concat(List<byte[]> parts, int total)
        {
            var merged = new byte[total];
            var offset = 0;
            foreach (var part in parts)
            {
                part.CopyTo(merged, offset);
                offset += part.Length;
            }

            return merged;
        }
    }

    /// <summary>解析一条头记录并建立迁移流（上游 <c>startMigrationStream</c>）。</summary>
    /// <param name="headerRecord">**含**末尾换行的那一条头记录字节。</param>
    /// <param name="sourceVersion">文件名声明的源版本。</param>
    /// <param name="format">格式适配器。</param>
    /// <param name="validateHistoricalHeader">在解析与版本核对之后、建流之前跑的身份校验。</param>
    /// <param name="cancellationToken">取消。</param>
    /// <returns>迁移流。</returns>
    /// <remarks>
    /// <b>参数是 <see cref="ReadOnlyMemory{T}"/> 而不是 <see cref="ReadOnlySpan{T}"/>。</b>
    /// 异步方法不能声明 span 参数（<c>CS4012</c>），而这条路径**必须**是异步的：
    /// 头身份校验是注入点，测试要用它把"头读完了、正文还没读"这个时刻钉住。
    /// 换成同步方法再包一层 <c>Task.FromResult</c> 会让那个注入点变成同步调用，
    /// 于是所有依赖 <c>await</c> 时序的用例都失去意义。
    /// </remarks>
    private static async Task<MigratingJsonlRows> StartMigrationStreamAsync(
        ReadOnlyMemory<byte> headerRecord,
        int sourceVersion,
        IJsonlGenerationFormatAdapter format,
        Func<SessionJsonValue, Task>? validateHistoricalHeader,
        CancellationToken cancellationToken)
    {
        // 丢掉末尾那个换行再解析：这是"一条以 \n 结尾的头记录"的定义。
        var text = Encoding.UTF8.GetString(headerRecord.Span[..^1]);
        var value = ParseJson(text, "header line");
        var version = StoredVersion(value);
        if (version != sourceVersion)
        {
            throw new SessionFormatException(
                $"resolved JSONL source filename identifies v{sourceVersion}, but its header identifies v{version}");
        }

        if (validateHistoricalHeader is not null)
        {
            await validateHistoricalHeader(value).ConfigureAwait(false);
        }

        cancellationToken.ThrowIfCancellationRequested();
        return new MigratingJsonlRows(format.CreateRestore(value));
    }

    /// <summary>逐块喂入并按时让出，避免整份历史把主线程钉住。</summary>
    /// <remarks>
    /// <b>让出的判据是"距离上次让出已经过了 500 ms"，不是"每 N 行"。</b> 按行数让出会让
    /// 一份超长行（一条 3 MB 的 assistant 消息）在单行内部就把主线程钉死；
    /// 按时间判才真正约束了最长同步切片。
    /// </remarks>
    private static async Task ConsumeMigrationBytesAsync(
        MigratingJsonlRows rows,
        IEnumerable<byte[]> chunks,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var intervalTicks = (long)(MigrationDecodeYieldIntervalMs * (Stopwatch.Frequency / 1000.0));
        var deadline = Stopwatch.GetTimestamp() + intervalTicks;
        foreach (var bytes in chunks)
        {
            for (var offset = 0; offset < bytes.Length; offset += MigrationWorkChunkBytes)
            {
                var length = Math.Min(MigrationWorkChunkBytes, bytes.Length - offset);
                rows.Write(bytes.AsSpan(offset, length));
                if (Stopwatch.GetTimestamp() < deadline)
                {
                    continue;
                }

                await Task.Yield();
                cancellationToken.ThrowIfCancellationRequested();
                deadline = Stopwatch.GetTimestamp() + intervalTicks;
            }
        }
    }

    /// <summary>把一份历史字节流式解码并迁移成当前产物。</summary>
    /// <remarks>
    /// <para>
    /// <b>纯文本那条路径的边界靠换行算，压缩那条靠帧算。</b> 两条都只喂"整行"：
    /// 纯文本用第一个与最后一个换行夹出正文（末尾那段没有换行的字节按"未提交尾巴"丢掉），
    /// 压缩则先要求头单独占一帧，再把后续帧的明文按行喂进去。
    /// </para>
    /// <para>
    /// <b>撕裂尾巴要单独捞一次。</b> 压缩源的最后一个帧可能没写完，此时
    /// <c>scanZstdFrames</c> 会报 <c>tornStart</c>；那段字节里**已经解完的块**仍然含有
    /// 提交过的整行，所以要从前缀明文的最后一个换行处截一次再喂。这也解释了一个反直觉的
    /// 现象：一份被截断在帧中间的日志，仍然能恢复出两条完整事件。
    /// </para>
    /// </remarks>
    private static async Task<SessionFormatArtifact> DecodeStreamingMigrationAsync(
        byte[] bytes,
        JsonlCompression compression,
        int sourceVersion,
        IJsonlGenerationFormatAdapter format,
        Func<SessionJsonValue, Task>? validateHistoricalHeader,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (compression == JsonlCompression.None)
        {
            var headerEnd = Array.IndexOf(bytes, (byte)0x0A);
            if (headerEnd < 0)
            {
                throw new SessionFormatException("empty or header-less session log");
            }

            var rows = await StartMigrationStreamAsync(
                bytes.AsMemory(0, headerEnd + 1),
                sourceVersion,
                format,
                validateHistoricalHeader,
                cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();

            var bodyEnd = Array.LastIndexOf(bytes, (byte)0x0A);
            if (bodyEnd > headerEnd)
            {
                await ConsumeMigrationBytesAsync(
                    rows,
                    [bytes[(headerEnd + 1)..(bodyEnd + 1)]],
                    cancellationToken).ConfigureAwait(false);
            }

            return rows.Finish();
        }

        var scan = JsonlZstdFrames.Scan(bytes);
        if (scan.Frames.Count == 0)
        {
            throw new SessionFormatException("empty or header-less Zstandard session log");
        }

        var decoder = JsonlZstdCodec.CreateFrameDecoder();
        using var plaintext = decoder.Decode(bytes, scan.Frames).GetEnumerator();
        if (!plaintext.MoveNext())
        {
            throw new SessionFormatException("empty or header-less Zstandard session log");
        }

        AssertIndependentHeaderFrame(plaintext.Current);
        var stream = await StartMigrationStreamAsync(
            plaintext.Current,
            sourceVersion,
            format,
            validateHistoricalHeader,
            cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        await ConsumeMigrationBytesAsync(stream, Remaining(plaintext), cancellationToken).ConfigureAwait(false);
        stream.AssertCompleteFramesEndOnRecord();

        if (scan.TornStart is { } tornStart)
        {
            byte[] recovered;
            try
            {
                recovered = JsonlZstdCodec.DecompressPrefix(bytes.AsSpan(tornStart));
            }
            catch (SessionFormatException) when (!cancellationToken.IsCancellationRequested)
            {
                // 撕裂前缀里连一个完整块都没有：可恢复的明文为零，不是"这份日志坏了"。
                recovered = [];
            }

            cancellationToken.ThrowIfCancellationRequested();
            var newline = Array.LastIndexOf(recovered, (byte)0x0A);
            if (newline >= 0)
            {
                await ConsumeMigrationBytesAsync(
                    stream,
                    [recovered[..(newline + 1)]],
                    cancellationToken).ConfigureAwait(false);
            }
        }

        return stream.Finish();

        static IEnumerable<byte[]> Remaining(IEnumerator<byte[]> enumerator)
        {
            while (enumerator.MoveNext())
            {
                yield return enumerator.Current;
            }
        }
    }

    /// <summary>把一份缓冲里的当前世代解码成逻辑产物（严格模式，且不许有撕裂尾巴）。</summary>
    private static JsonlLogScan DecodeCurrentGeneration(byte[] bytes, JsonlCompression compression)
    {
        if (compression == JsonlCompression.None)
        {
            var headerEnd = Array.IndexOf(bytes, (byte)0x0A);
            if (headerEnd < 0)
            {
                throw new SessionFormatException("empty or header-less session log");
            }

            var scanner = new JsonlLogScanner(
                bytes.AsSpan(0, headerEnd + 1), SessionFormatRecovery.Strict);
            scanner.Write(bytes.AsSpan(headerEnd + 1));
            return FinishCurrentGenerationScan(scanner);
        }

        var scan = JsonlZstdFrames.Scan(bytes);
        if (scan.Frames.Count == 0)
        {
            throw new SessionFormatException("empty or header-less Zstandard session log");
        }

        if (scan.TornStart is not null)
        {
            throw new SessionFormatException("current session generation has a torn physical tail");
        }

        var decoder = JsonlZstdCodec.CreateFrameDecoder();
        using var plaintext = decoder.Decode(bytes, scan.Frames).GetEnumerator();
        if (!plaintext.MoveNext())
        {
            throw new SessionFormatException("empty or header-less Zstandard session log");
        }

        AssertIndependentHeaderFrame(plaintext.Current);
        var strictScanner = new JsonlLogScanner(plaintext.Current, SessionFormatRecovery.Strict);
        while (plaintext.MoveNext())
        {
            strictScanner.Write(plaintext.Current);
        }

        return FinishCurrentGenerationScan(strictScanner);
    }

    /// <summary>
    /// 收尾并核对"喂进来的字节数 == 已提交的字节数"。
    /// </summary>
    /// <remarks>
    /// <b>这一条是"当前世代不许有未提交尾巴"的唯一判据。</b> 读路径可以容忍撕裂尾巴
    /// （它只影响末尾那半行）；而一份**当前世代**带着撕裂尾巴，说明上次写没有走完
    /// fsync → 改名那条链，不能当成合法状态接受。
    /// </remarks>
    private static JsonlLogScan FinishCurrentGenerationScan(JsonlLogScanner scanner)
    {
        var inputBytes = scanner.Checkpoint().InputBytes;
        var decoded = scanner.Finish();
        if (decoded.CommittedBytes != inputBytes)
        {
            throw new SessionFormatException("current session generation has a torn physical tail");
        }

        return decoded;
    }

    private static string StringifyJson(SessionJsonValue value, string subject)
    {
        if (value is null)
        {
            throw new SessionFormatException($"{subject} is not lossless JSON");
        }

        return SessionJsonText.Render(value);
    }

    /// <summary>压缩源的第一个帧必须**恰好是一条头行**。</summary>
    /// <remarks>
    /// <b>为什么单独判这一条。</b> "头单独占一帧"是这个容器的约定：读路径靠它把
    /// 头与正文分开解码，因此一个把头和正文压进同一帧的写入方会让所有读路径失效。
    /// 判据是"非空且唯一的换行在最后"，写成"包含换行"会把"头 + 一条事件"放过去。
    /// </remarks>
    private static void AssertIndependentHeaderFrame(byte[] plaintext)
    {
        if (plaintext.Length == 0 || Array.IndexOf(plaintext, (byte)0x0A) != plaintext.Length - 1)
        {
            throw new SessionFormatException(
                "corrupt Zstandard session log: first frame is not exactly one header line");
        }
    }

    /// <summary>核对源与当前两条路径的文件名规范形、以及它们必须同目录。</summary>
    /// <returns>这一编码的日志后缀。</returns>
    /// <remarks>
    /// <b>三条判据各自防一种"写成功了但读不回来"。</b> 源名不对 → 那份历史不属于这个版本，
    /// 迁出来的东西会被挂到错误的名字下；当前名不对 → 下一次读找不到它（而且是永久找不到，
    /// 因为读取方只认规范名）；不同目录 → 迁移产物会落进另一个会话目录，
    /// 症状是"会话凭空多出一个、原来的还是旧的"。
    /// </remarks>
    private static string AssertGenerationPaths(
        string sourcePath,
        int sourceVersion,
        string currentPath,
        int currentVersion,
        JsonlCompression compression)
    {
        var expectedSource = JsonlNaming.GenerationLogFilename(sourceVersion, compression);
        var expectedCurrent = JsonlNaming.GenerationLogFilename(currentVersion, compression);
        if (Path.GetFileName(sourcePath) != expectedSource)
        {
            throw new SessionFormatException(
                $"resolved JSONL source path must end with \"{expectedSource}\": {sourcePath}");
        }

        if (Path.GetFileName(currentPath) != expectedCurrent)
        {
            throw new SessionFormatException(
                $"current JSONL generation path must end with \"{expectedCurrent}\": {currentPath}");
        }

        if (Path.GetDirectoryName(sourcePath) != Path.GetDirectoryName(currentPath))
        {
            throw new SessionFormatException(
                "source and current JSONL generations must share one Session directory");
        }

        return JsonlNaming.LogSuffix(compression);
    }

    /// <summary>发布之后把目录项也刷到磁盘（上游 <c>syncDirectory</c>）。</summary>
    /// <remarks>
    /// <b>本仓在所有平台上都是空操作，这是已登记差异 <c>C160</c>。</b> .NET 没有托管 API
    /// 能对**目录**做 fsync（<c>File.OpenHandle</c> 对目录直接抛
    /// <see cref="UnauthorizedAccessException"/>），要拿到它只能 P/Invoke <c>open(2)</c>/<c>fsync(2)</c>，
    /// 而本仓不用原生绑定。可观察后果只有一个：POSIX 上"改名已生效但目录项还没落盘"的窗口里
    /// 掉电，可能丢掉刚发布的那个名字（文件本身还在，只是没人引用）。Windows 那条路径本来
    /// 就靠移动原语自己的写穿语义，不受影响。
    /// </remarks>
    private static Task SyncDirectoryAsync(string path, Internals internals) => Task.CompletedTask;

    /// <summary>按 1 MiB 切片产出正文行，并在切片之间让出。</summary>
    private static async IAsyncEnumerable<byte[]> EncodeMigrationRowsAsync(
        SessionFormatArtifact artifact,
        IJsonlGenerationFormatAdapter format,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var lines = new StringBuilder();
        var bytes = 0;
        foreach (var value in artifact.Events)
        {
            var line = StringifyJson(format.EncodeEvent(value), $"migrated Session event {value.Seq}") + "\n";
            var lineBytes = Encoding.UTF8.GetByteCount(line);
            if (bytes > 0 && bytes + lineBytes > MigrationWorkChunkBytes)
            {
                yield return Encoding.UTF8.GetBytes(lines.ToString());
                await Task.Yield();
                cancellationToken.ThrowIfCancellationRequested();
                lines.Clear();
                bytes = 0;
            }

            lines.Append(line);
            bytes += lineBytes;
        }

        yield return Encoding.UTF8.GetBytes(lines.ToString());
    }

    /// <summary>把小块攒到 4 MiB 再写，减少系统调用。</summary>
    private static async Task WriteMigrationChunksAsync(
        IAsyncEnumerable<byte[]> chunks,
        Func<byte[], Task> write)
    {
        var pending = new List<byte[]>();
        var bytes = 0;
        await foreach (var chunk in chunks.ConfigureAwait(false))
        {
            pending.Add(chunk);
            bytes += chunk.Length;
            if (bytes < MigrationWriteChunkBytes)
            {
                continue;
            }

            await write(pending.Count == 1 ? pending[0] : Concat(pending, bytes)).ConfigureAwait(false);
            pending.Clear();
            bytes = 0;
        }

        if (bytes > 0)
        {
            await write(pending.Count == 1 ? pending[0] : Concat(pending, bytes)).ConfigureAwait(false);
        }

        static byte[] Concat(List<byte[]> parts, int total)
        {
            var merged = new byte[total];
            var offset = 0;
            foreach (var part in parts)
            {
                part.CopyTo(merged, offset);
                offset += part.Length;
            }

            return merged;
        }
    }

    /// <summary>把产物直接编码进一个已同步的暂存文件，不落整份行或字节缓冲。</summary>
    /// <remarks>
    /// <para>
    /// <b>临时名"撞了不要覆盖"是这一步的正确行为，不是容错。</b> 两次迁移同时开工时
    /// 会用同一个随机段撞上对方，此时必须换一个名字重试（<c>EEXIST</c> → 下一轮），
    /// 绝不能覆盖——对方那个文件正在被写。
    /// </para>
    /// <para>
    /// <b>失败时"写失败"与"关失败"要一起报。</b> 只报写失败会隐藏"句柄没关掉"，
    /// 而那意味着字节可能还在页缓存里；上游专门为此造了
    /// <c>failed to write and close migration stage</c> 那条聚合。
    /// </para>
    /// </remarks>
    private static async Task<MigrationStage> WriteSyncedTempAsync(
        string currentPath,
        string suffix,
        JsonlCompression compression,
        SessionFormatArtifact artifact,
        IJsonlGenerationFormatAdapter format,
        CancellationToken cancellationToken,
        Internals internals)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string path;
        IJsonlGenerationFileHandle handle;
        while (true)
        {
            path = Path.Combine(
                Path.GetDirectoryName(currentPath) ?? string.Empty,
                $"session.migration.{internals.RandomToken()}{suffix}.tmp");
            try
            {
                handle = await internals.FileSystem.OpenAsync(path, "wx", 0x180 /* 0600 */).ConfigureAwait(false);
                break;
            }
            catch (Exception error) when (IsEexist(error))
            {
            }
        }

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long bytes = 0;

        // **摘要必须覆盖全部字节，包括压缩流自己写出来的那些。** 压缩那条路上字节不经过
        // `Write`，而是由压缩流直接写进句柄；所以"写入"这件事必须收敛成**一个**函数，
        // 让句柄与摘要共用它。分开写会让暂存文件的字节数与摘要只算上头帧，
        // 于是校验器算出来的摘要永远与它对不上——症状是每一份 zstd 世代都被报成
        // "staged session generation changed during verification"。
        async Task WriteMemory(ReadOnlyMemory<byte> chunk)
        {
            await handle.WriteAsync(chunk).ConfigureAwait(false);
            hash.AppendData(chunk.Span);
            bytes += chunk.Length;
        }

        Task Write(byte[] chunk) => WriteMemory(chunk);

        Exception? failure = null;
        try
        {
            var headerValue = format.EncodeHeader(artifact.Header, artifact.InheritedEventCount);
            var header = Encoding.UTF8.GetBytes(
                StringifyJson(headerValue, "migrated session header") + "\n");
            await Write(compression == JsonlCompression.Zstd
                ? JsonlZstdCodec.CompressFrame(header)
                : header).ConfigureAwait(false);

            if (artifact.Events.Count > 0)
            {
                var rows = EncodeMigrationRowsAsync(artifact, format, cancellationToken);
                if (compression == JsonlCompression.None)
                {
                    await WriteMigrationChunksAsync(rows, Write).ConfigureAwait(false);
                }
                else
                {
                    await using var compressor = new CompressionStream(
                        new HandleStream(WriteMemory), new Compressor(), bufferSize: MigrationWorkChunkBytes, leaveOpen: true);
                    compressor.SetParameter(ZstdSharp.Unsafe.ZSTD_cParameter.ZSTD_c_checksumFlag, 1);
                    await foreach (var chunk in rows.ConfigureAwait(false))
                    {
                        await compressor.WriteAsync(chunk, cancellationToken).ConfigureAwait(false);
                    }
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            await handle.SyncAsync().ConfigureAwait(false);
        }
        catch (Exception error)
        {
            failure = error;
        }

        try
        {
            await handle.CloseAsync().ConfigureAwait(false);
        }
        catch (Exception error)
        {
            failure = failure is null
                ? error
                : new AggregateException(
                    $"failed to write and close migration stage \"{path}\"",
                    new List<Exception> { failure, error });
        }

        if (failure is not null)
        {
            await RemoveTemporaryAsync(path, failure, internals).ConfigureAwait(false);
            throw failure;
        }

        return new MigrationStage(path, bytes, Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant());
    }

    /// <summary>删掉一个临时文件，但绝不掩盖让它变成可丢弃的那个失败。</summary>
    /// <remarks>
    /// <b>清理失败时把两个失败一起报。</b> 只报清理失败会让用户以为"只是删不掉"，
    /// 而真正的原因（写失败 / 源被改 / 发布冲突）会消失；只报原始失败又会留下一个
    /// 谁都不知道存在的残留文件。上游用 <c>AggregateError</c> 表达这件事。
    /// </remarks>
    private static async Task RemoveTemporaryAsync(string path, Exception primaryFailure, Internals internals)
    {
        try
        {
            await internals.FileSystem.RemoveAsync(path).ConfigureAwait(false);
        }
        catch (Exception cleanupFailure)
        {
            throw new AggregateException(
                $"failed to clean migration temporary \"{path}\" after an earlier failure",
                new List<Exception> { primaryFailure, cleanupFailure });
        }
    }

    /// <summary>目标已确认提交之后，删掉冗余的暂存名。</summary>
    /// <remarks>
    /// <b>这里的失败必须吞掉。</b> 字节已经由目标名持有，删不掉只是留下一个垃圾文件；
    /// 把它抛出去会把一次**成功的发布**变成失败，而调用方会据此重试——重试又会撞上自己
    /// 刚发布的目标，把成功翻成"目标冲突"。这是全模块唯一一处"故意不管"的错误。
    /// </remarks>
    private static async Task RemoveCommittedTemporaryAsync(string path, Internals internals)
    {
        try
        {
            await internals.FileSystem.RemoveAsync(path).ConfigureAwait(false);
        }
        catch (Exception)
        {
        }
    }

    /// <summary>独占发布当前世代：目标已存在时返回 <see langword="false"/>，其余失败原样抛出。</summary>
    /// <remarks>
    /// <b><c>EEXIST</c> 与"真失败"必须分开。</b> 目标已存在是竞态的正常出口——另一份迁移
    /// 抢先发布了，接下来该做的是"检查它的字节是不是和我一样"。把它当真失败抛出去，
    /// 同一个会话的两次并发迁移就会随机失败一个。
    /// </remarks>
    private static async Task<bool> PublishCurrentExclusiveAsync(
        string staged,
        string currentPath,
        Internals internals)
    {
        if (IsWin32(internals))
        {
            try
            {
                await internals.PublishNewWin32(staged, currentPath).ConfigureAwait(false);
                return true;
            }
            catch (Exception error) when (IsEexist(error))
            {
                return false;
            }
        }

        try
        {
            await internals.FileSystem.LinkAsync(staged, currentPath).ConfigureAwait(false);
        }
        catch (Exception error) when (IsEexist(error))
        {
            return false;
        }

        await SyncDirectoryAsync(Path.GetDirectoryName(currentPath) ?? string.Empty, internals).ConfigureAwait(false);
        return true;
    }

    /// <summary>在"目标已存在"这条路上核对既有目标，并把一切非 errno 失败收进冲突。</summary>
    /// <remarks>
    /// <para>
    /// <b>为什么先查目录条目再 <c>lstat</c>。</b> 大小写不敏感的文件系统上，
    /// <c>SESSION.V4.JSONL</c> 能打开 <c>session.v4.jsonl</c>，但读取方只认规范名——
    /// 于是"文件明明在、就是读不到"。所以先列目录，发现只有非规范拼写就当场拒，
    /// 而不是接受它的字节。
    /// </para>
    /// <para>
    /// <b>符号链接与非普通文件都要拒。</b> 接受一个符号链接等于让当前世代指向一个
    /// 谁都能改的文件；接受一个目录会让后续每一层都读到 <c>EISDIR</c>。
    /// </para>
    /// <para>
    /// <b><c>ENOENT</c> 原样透出。</b> 赢了竞态的那个文件在这几步之间消失，说明有人
    /// 正在改这个目录；把它包成"目标冲突"会让用户去查一份不存在的冲突。
    /// </para>
    /// </remarks>
    private static async Task<T> InspectExpectedCurrentAsync<T>(
        string currentPath,
        Internals internals,
        Func<Task<T>> inspect)
    {
        try
        {
            var expectedName = Path.GetFileName(currentPath);
            var names = await internals.FileSystem.ReadDirAsync(
                Path.GetDirectoryName(currentPath) ?? string.Empty).ConfigureAwait(false);
            if (!names.Contains(expectedName, StringComparer.Ordinal))
            {
                var noncanonical = names.FirstOrDefault(
                    name => string.Equals(name, expectedName, StringComparison.OrdinalIgnoreCase));
                if (noncanonical is not null)
                {
                    throw new InvalidOperationException(
                        $"target resolves to noncanonical directory entry \"{noncanonical}\"");
                }
            }

            var info = await internals.FileSystem.LStatAsync(currentPath).ConfigureAwait(false);
            if (info.IsSymbolicLink || !info.IsFile)
            {
                throw new InvalidOperationException(
                    $"target is a {(info.IsSymbolicLink ? "symbolic link" : "non-regular file")}");
            }

            return await inspect().ConfigureAwait(false);
        }
        catch (Exception error) when (!IsErrno(error))
        {
            throw new JsonlGenerationTargetConflictException(currentPath, error);
        }
    }

    /// <summary>一次运行时绑定的五件依赖（上游 <c>JsonlGenerationInternals</c>）。</summary>
    private sealed record Internals(
        IJsonlGenerationFileSystem FileSystem,
        Func<string> RandomToken,
        string Platform,
        Func<string, string, Task> PublishNewWin32,
        Func<JsonlGenerationBarrierPhase, int, Task> Barrier);

    /// <summary>一个已落盘、已完成 <c>fsync</c>、并算好摘要的暂存文件（上游 <c>StreamedMigrationStage</c>）。</summary>
    /// <param name="Path">暂存路径；发布之后可能不再存在，见调用点。</param>
    /// <param name="Bytes">写入的字节数。</param>
    /// <param name="Digest">这些字节的 SHA-256。</param>
    private sealed record MigrationStage(string Path, long Bytes, string Digest);

    /// <summary>把"写一段字节"这件事适配成 <see cref="CompressionStream"/> 需要的 <see cref="Stream"/>。</summary>
    /// <remarks>
    /// <para>
    /// <b>它拿的是写入函数而不是句柄。</b> 压缩流写出来的字节既要不进句柄，也要算进
    /// 暂存文件的字节数与摘要——两件事必须同源。若直接持有句柄，摘要那条路上就会漏掉
    /// 压缩流写的全部字节（这正是 <c>h2e</c> 第一版实现里被抓出来的 bug）。
    /// </para>
    /// <para>
    /// <b>只实现写入，其余一律抛。</b> 压缩流会读 <see cref="CanSeek"/> / <see cref="CanWrite"/>
    /// 决定走哪条路；凡是它能读到"支持"却不该支持的能力，都必须抛而不是静默返回 0——
    /// 静默返回 0 会让压缩流以为"底下不接收更多字节"，于是帧被截断**而没有任何错误**。
    /// 同步写入用阻塞等待：底层写入全程 <c>ConfigureAwait(false)</c>，没有同步上下文可死锁，
    /// 而压缩流在收尾刷帧时会走同步写入。
    /// </para>
    /// </remarks>
    private sealed class HandleStream(Func<ReadOnlyMemory<byte>, Task> write) : Stream
    {
        /// <inheritdoc />
        public override bool CanRead => false;

        /// <inheritdoc />
        public override bool CanSeek => false;

        /// <inheritdoc />
        public override bool CanWrite => true;

        /// <inheritdoc />
        public override long Length => throw new NotSupportedException("migration stage is append-only");

        /// <inheritdoc />
        public override long Position
        {
            get => throw new NotSupportedException("migration stage is append-only");
            set => throw new NotSupportedException("migration stage is append-only");
        }

        /// <inheritdoc />
        /// <remarks>真正的落盘由 <see cref="IJsonlGenerationFileHandle.SyncAsync"/> 负责，这里不做任何事。</remarks>
        public override void Flush()
        {
        }

        /// <inheritdoc />
        public override int Read(byte[] buffer, int offset, int count) =>
            throw new NotSupportedException("migration stage is append-only");

        /// <inheritdoc />
        public override long Seek(long offset, SeekOrigin origin) =>
            throw new NotSupportedException("migration stage is append-only");

        /// <inheritdoc />
        public override void SetLength(long value) =>
            throw new NotSupportedException("migration stage is append-only");

        /// <inheritdoc />
        public override void Write(byte[] buffer, int offset, int count) =>
            write(new ReadOnlyMemory<byte>(buffer, offset, count)).GetAwaiter().GetResult();

        /// <inheritdoc />
        public override void Write(ReadOnlySpan<byte> buffer) =>
            write(buffer.ToArray()).GetAwaiter().GetResult();

        /// <inheritdoc />
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            write(new ReadOnlyMemory<byte>(buffer, offset, count));

        /// <inheritdoc />
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) =>
            new(write(buffer));
    }

    /// <summary>绑定了一组依赖的世代操作（上游 <c>createJsonlGenerationRuntime</c> 的产物）。</summary>
    private sealed class GenerationRuntime(Internals internals) : IJsonlGenerationRuntime
    {
        /// <inheritdoc />
        public Task<StablePhysicalFile> ReadStableAsync(string path, CancellationToken cancellationToken = default) =>
            ReadStableSnapshotAsync(path, cancellationToken, internals);

        /// <inheritdoc />
        public Task<JsonlVerifiedGeneration> VerifyAsync(
            string path,
            JsonlCompression compression,
            string expectedId,
            int expectedEventCount,
            JsonlExpectedPrefix? expectedPrefix = null) =>
            AssessVerificationAsync(path, compression, expectedId, expectedEventCount, internals, expectedPrefix);

        /// <inheritdoc />
        public async Task<PreparedJsonlMigration> PrepareAsync(PrepareJsonlMigrationOptions options)
        {
            ArgumentNullException.ThrowIfNull(options);

            var suffix = AssertGenerationPaths(
                options.SourcePath,
                options.SourceVersion,
                options.CurrentPath,
                options.Format.CurrentVersion,
                options.Compression);
            if (options.SourceVersion >= options.Format.CurrentVersion)
            {
                throw new InvalidOperationException(
                    $"migration preparation requires a historical source, got v{options.SourceVersion}");
            }

            var source = await ReadStableSnapshotAsync(
                options.SourcePath, options.CancellationToken, internals).ConfigureAwait(false);
            SessionFormatArtifact artifact;
            try
            {
                artifact = await DecodeStreamingMigrationAsync(
                    source.Bytes,
                    options.Compression,
                    options.SourceVersion,
                    options.Format,
                    options.ValidateHistoricalHeader,
                    options.CancellationToken).ConfigureAwait(false);
            }
            catch (Exception error) when (options.Format.IsUnsupportedMigrationError(error))
            {
                // 政策拒绝（"这一版不再带这条迁移边"）与"数据坏了"必须分成两类，
                // 判定权在适配器手上——见 IJsonlGenerationFormatAdapter.IsUnsupportedMigrationError。
                throw new JsonlGenerationUnsupportedMigrationException(options.SourceVersion, error);
            }

            if (artifact.Header.Version != options.Format.CurrentVersion)
            {
                throw new InvalidOperationException(
                    $"format migration returned v{artifact.Header.Version}, expected v{options.Format.CurrentVersion}");
            }

            if (options.ValidateRelatedSources is not null)
            {
                await options.ValidateRelatedSources().ConfigureAwait(false);
            }

            var sourceIdentity = source.Identity;
            return new PreparedJsonlMigration(
                sourceIdentity,
                artifact,
                () => PublishPreparedMigrationAsync(options, suffix, artifact, sourceIdentity, internals));
        }
    }

    /// <summary>编码、校验、独占发布一份已准备好的迁移产物（上游 <c>publishPreparedMigration</c>）。</summary>
    /// <param name="options">已解析的源、目标、格式与注入点。</param>
    /// <param name="suffix">这一编码的日志后缀。</param>
    /// <param name="artifact">待发布的当前产物。</param>
    /// <param name="sourceIdentity">准备阶段读到的源物理身份。</param>
    /// <param name="internals">绑定的依赖。</param>
    /// <returns>发布出来的当前世代物理身份。</returns>
    /// <remarks>
    /// <para>
    /// <b>顺序是契约</b>（见类注释）：写 → 校验 → 源未变 → 独占发布 → 收尾。
    /// 两处"看起来可以调换"的顺序各有代价：把"重读源身份"提到校验之前，
    /// 一份在校验期间被追加过的源会被当成没变；把删暂存提到校验之前，
    /// 校验失败时就没有源字节可供诊断。
    /// </para>
    /// <para>
    /// <b>第一次让出发生在最前面，而不是在每块编码之间。</b> 上游的
    /// <c>await scheduler.yield()</c> 在函数入口：它把"准备完就立刻发布"这条同步路径让开，
    /// 让同一轮事件循环里的取消/监听有机会先跑。编码期间的让出由
    /// <see cref="EncodeMigrationRowsAsync"/> 自己按时间做。
    /// </para>
    /// <para>
    /// <b>发布阶段刻意不响应取消。</b> 上游传给 <c>writeSyncedTemp</c> 的是
    /// <c>undefined</c> 而不是 <c>options.signal</c>——发布一旦开始，中途放弃只会留下
    /// 一个半写的暂存文件；它要么完整发布，要么被异常收回。本仓照抄这个口径（传
    /// <see cref="CancellationToken.None"/>）。
    /// </para>
    /// <para>
    /// <b>Windows 那条路发布完就没有暂存名了。</b> <c>PublishNewWin32</c> 是移动而不是建链接，
    /// 所以发布成功之后既不能也不该再去删那个名字。这一分支不写出来，
    /// 会在每次成功的 Windows 迁移末尾多抛一个 <c>ENOENT</c>。
    /// </para>
    /// </remarks>
    private static async Task<JsonlPhysicalIdentity> PublishPreparedMigrationAsync(
        PrepareJsonlMigrationOptions options,
        string suffix,
        SessionFormatArtifact artifact,
        JsonlPhysicalIdentity sourceIdentity,
        Internals internals)
    {
        await Task.Yield();

        var eventCount = artifact.Events.Count;
        var stage = await WriteSyncedTempAsync(
            options.CurrentPath,
            suffix,
            options.Compression,
            artifact,
            options.Format,
            CancellationToken.None,
            internals).ConfigureAwait(false);
        string? stagedPath = stage.Path;
        try
        {
            var verified = await options.VerifyCurrentFile(
                stage.Path,
                options.Compression,
                artifact.Header.Id,
                eventCount).ConfigureAwait(false);
            if (verified.Bytes != stage.Bytes || !string.Equals(verified.Digest, stage.Digest, StringComparison.Ordinal))
            {
                throw new InvalidOperationException("staged session generation changed during verification");
            }

            await internals.Barrier(JsonlGenerationBarrierPhase.BeforeSourceCheck, 1).ConfigureAwait(false);
            if (options.ValidateRelatedSources is not null)
            {
                await options.ValidateRelatedSources().ConfigureAwait(false);
            }

            var beforePublish = await internals.FileSystem.StatAsync(options.SourcePath).ConfigureAwait(false);
            if (Identity(beforePublish) != Identity(sourceIdentity))
            {
                throw new JsonlGenerationSourceChangedException(options.SourcePath);
            }

            var published = await PublishCurrentExclusiveAsync(stage.Path, options.CurrentPath, internals)
                .ConfigureAwait(false);
            if (published && IsWin32(internals))
            {
                stagedPath = null;
            }

            await internals.Barrier(JsonlGenerationBarrierPhase.AfterPublication, 1).ConfigureAwait(false);

            JsonlPhysicalIdentity currentIdentity;
            if (published)
            {
                if (stagedPath is not null)
                {
                    await RemoveCommittedTemporaryAsync(stagedPath, internals).ConfigureAwait(false);
                    stagedPath = null;
                }

                currentIdentity = await internals.FileSystem.StatAsync(options.CurrentPath).ConfigureAwait(false);
            }
            else
            {
                // 另一份迁移抢先发布了。**不重跑迁移**，只核对它的字节是不是和我这一份逐字相同。
                var winner = await InspectExpectedCurrentAsync(options.CurrentPath, internals, async () =>
                {
                    var candidate = await options.VerifyCurrentFile(
                        options.CurrentPath,
                        options.Compression,
                        artifact.Header.Id,
                        eventCount,
                        new JsonlExpectedPrefix(stage.Bytes, stage.Digest)).ConfigureAwait(false);
                    if (candidate.Bytes != stage.Bytes
                        || !string.Equals(candidate.Digest, stage.Digest, StringComparison.Ordinal))
                    {
                        throw new InvalidOperationException("target bytes differ from the migrated generation");
                    }

                    return candidate;
                }).ConfigureAwait(false);

                currentIdentity = winner.Identity;
                await RemoveCommittedTemporaryAsync(stagedPath!, internals).ConfigureAwait(false);
                stagedPath = null;
            }

            return currentIdentity;
        }
        catch (Exception error)
        {
            if (stagedPath is not null)
            {
                await RemoveTemporaryAsync(stagedPath, error, internals).ConfigureAwait(false);
            }

            throw;
        }
    }

    /// <summary>校验一份完整的当前世代（上游 <c>verifyCurrentGeneration</c>）。</summary>
    /// <param name="path">暂存或竞争中的当前世代路径。</param>
    /// <param name="compression">物理编码。</param>
    /// <param name="expectedId">头里应有的会话标识。</param>
    /// <param name="expectedEventCount">解码之后应有的事件条数。</param>
    /// <param name="internals">绑定的依赖。</param>
    /// <param name="expectedPrefix">已校验的迁移前缀；此时允许后面有追加尾巴。</param>
    /// <returns>物理身份与摘要。</returns>
    /// <remarks>
    /// <para>
    /// <b>前缀模式与完整模式是两条不同的判据，不能合并。</b> 前缀模式承认"目标可能被追加过"，
    /// 所以只核对前 N 个字节与摘要；完整模式要求整份字节自洽，因此还要过身份、
    /// 结构、事件条数与嵌入式流四道关。
    /// </para>
    /// <para>
    /// <b>完整模式先比 <c>before</c>/<c>after</c> 身份，再解码。</b> 顺序反过来会在
    /// "读到一半被追加"时把一份撕裂的字节当成损坏——而它其实只是被别人接着写了。
    /// </para>
    /// <para>
    /// <b><see cref="Session.FromRestore"/> 这一步不是为了拿会话对象。</b> 它把"这串事件
    /// 能不能重建成一个会话"整条判据（连表的配对、表面节点的折叠、序号的连续性）跑一遍；
    /// 返回值被丢弃是刻意的，重建失败本身才是要报的错。
    /// </para>
    /// </remarks>
    private static async Task<JsonlVerifiedGeneration> AssessVerificationAsync(
        string path,
        JsonlCompression compression,
        string expectedId,
        int expectedEventCount,
        Internals internals,
        JsonlExpectedPrefix? expectedPrefix)
    {
        var before = await internals.FileSystem.StatAsync(path).ConfigureAwait(false);
        var bytes = await internals.FileSystem.ReadFileAsync(path).ConfigureAwait(false);
        var after = await internals.FileSystem.StatAsync(path).ConfigureAwait(false);

        if (expectedPrefix is not null)
        {
            if (bytes.Length < expectedPrefix.Bytes)
            {
                throw new InvalidOperationException("target bytes are shorter than the migrated generation");
            }

            var prefixDigest = Sha256Hex(bytes.AsSpan(0, (int)expectedPrefix.Bytes));
            if (!string.Equals(prefixDigest, expectedPrefix.Digest, StringComparison.Ordinal))
            {
                throw new InvalidOperationException("target bytes do not begin with the migrated generation");
            }

            return new JsonlVerifiedGeneration(after, expectedPrefix.Bytes, prefixDigest);
        }

        if (Identity(before) != Identity(after))
        {
            throw new InvalidOperationException("current session generation changed during verification");
        }

        var generation = DecodeCurrentGeneration(bytes, compression);
        var events = new SessionEvent[generation.Events.Count];
        for (var index = 0; index < events.Length; index++)
        {
            events[index] = SessionEventReader.Decode(generation.Events[index], generation.Meta.Id);
        }

        StorageContract.ValidateStoredEvents(generation.Meta, events, new SessionLocation("jsonl", path));
        if (!string.Equals(generation.Meta.Id.Value, expectedId, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"current session generation contains id \"{generation.Meta.Id}\", expected \"{expectedId}\"");
        }

        if (events.Length != expectedEventCount)
        {
            throw new InvalidOperationException(
                $"current session generation contains {events.Length} events, expected {expectedEventCount}");
        }

        Session.FromRestore(
            generation.Meta.Id,
            events,
            generation.Meta,
            generation.InheritedEventCount,
            SessionSeedEventState.Detached,
            MessageProjections.CurrentSessionMessageProjections);
        AssertCurrentAssistantStreams(events);

        return new JsonlVerifiedGeneration(after, bytes.Length, Sha256Hex(bytes));
    }

    /// <summary>只在隔离的当前世代校验里，把内嵌流**完整重放**一遍并核对三处一致（上游 <c>assertCurrentAssistantStreams</c>）。</summary>
    /// <param name="events">已解码的事件。</param>
    /// <exception cref="InvalidOperationException">内嵌流不可展开，或与持久的内容/用量/重放状态不符。</exception>
    /// <remarks>
    /// <para>
    /// <b>"只在隔离校验里"是这条检查的全部前提。</b> 它要对每条 assistant 事件重放一次流，
    /// 开销与"整份历史重新调一次模型"同阶；放在读路径上会让每次打开会话都变慢，
    /// 放在这里则是"发布前把这份世代拆开看一遍"，只发生一次。
    /// </para>
    /// <para>
    /// <b>三处一致性各自防一种写坏。</b> <c>content</c> 不符 → 消息与流说的不是一回事；
    /// <c>usage</c> 不符 → 记账被改过或漏写；<c>replayState</c> 不符 → 重放元数据与块结构脱钩。
    /// 只有前两处一致仍然不安全：重放状态决定下一次调用的保真度，错了不会当场报错，
    /// 而是让会话在很久以后开始给出奇怪的答案。
    /// </para>
    /// <para>
    /// <b>展开失败与装配失败是两种归属。</b> 展开（<see cref="AssistantStreams.Expand"/>）
    /// 失败被包成"内嵌流非法"；装配（<see cref="BlockAssembler.Blocks"/>）在 try 之外，
    /// 所以它的失败原样透出——上游同样是这个边界。
    /// </para>
    /// </remarks>
    private static void AssertCurrentAssistantStreams(IReadOnlyList<SessionEvent> events)
    {
        for (var index = 0; index < events.Count; index++)
        {
            var @event = events[index];
            if (@event is not (AssistantMessageEvent or AssistantAttemptEvent))
            {
                continue;
            }

            var message = @event as AssistantMessageEvent;
            var stream = message?.Stream ?? ((AssistantAttemptEvent)@event).Stream;
            var assembler = new BlockAssembler();
            IReadOnlyList<TimedStreamChunk> timed;
            try
            {
                timed = AssistantStreams.Expand(stream);
                foreach (var member in timed)
                {
                    assembler.Push(member.Chunk);
                }
            }
            catch (Exception error)
            {
                throw new InvalidOperationException(
                    $"seed {@event.Type} at index {index} has an invalid embedded stream", error);
            }

            if (message is null || timed.Count == 0)
            {
                continue;
            }

            // 被判中断的消息只保留"已经交付出去的那部分"：工具调用一律不算交付。
            var content = message.Interrupted ? assembler.InterruptedBlocks() : assembler.Blocks();
            if (!SameValue(message.Message.Content, content))
            {
                throw new InvalidOperationException(
                    $"seed assistant/message at index {index} content disagrees with its embedded stream");
            }

            if (!SameValue(message.Usage, assembler.Usage))
            {
                throw new InvalidOperationException(
                    $"seed assistant/message at index {index} usage disagrees with its embedded stream");
            }

            if (!SameReplayState(message.Message.Source.ReplayState, assembler.ReplayState))
            {
                throw new InvalidOperationException(
                    $"seed assistant/message at index {index} replay state disagrees with its embedded stream");
            }
        }
    }

    /// <summary>持久里的重放状态与装配器交出的信封是否同一个东西。</summary>
    /// <param name="stored">从日志读回来的重放状态（普通 CLR 值）。</param>
    /// <param name="assembled">装配器给出的信封。</param>
    /// <returns>相同则真。</returns>
    /// <remarks>
    /// <b><c>blocks</c> 缺席必须与空数组分开。</b> 把 <see cref="ReplayEnvelope.Blocks"/>
    /// 为 <see langword="null"/> 写成 <c>"blocks": []</c>，会让一个"元数据与块结构无关"的
    /// 适配器看起来"有元数据但一块都没发"——装配丢块时的剪裁规则从此完全不同。
    /// 所以这里按上游的写法**只在非空时放键**，而不是先放一个 <c>null</c> 再比较。
    /// </remarks>
    private static bool SameReplayState(object? stored, ReplayEnvelope? assembled)
    {
        if (assembled is null)
        {
            return stored is null;
        }

        if (stored is null)
        {
            return false;
        }

        var shape = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["response"] = assembled.Response,
        };
        if (assembled.Blocks is { } blocks)
        {
            shape["blocks"] = blocks;
        }

        return SameValue(stored, shape);
    }

    /// <summary>深比较两个 CLR 值（<c>isDeepStrictEqual</c> 在本仓能表达的那部分）。</summary>
    /// <param name="left">左值。</param>
    /// <param name="right">右值。</param>
    /// <returns>等价则真。</returns>
    /// <remarks>
    /// <para>
    /// <b>键集必须完全一致，不做"缺键当 null"。</b> 上游用的是
    /// <c>isDeepStrictEqual</c>，它对 <c>{a: 1}</c> 与 <c>{a: 1, b: undefined}</c> 判**不等**。
    /// 而本仓 <c>CosmoValues.DeepEqual</c> 的默认口径会把缺键读成 null
    /// （那是配置差异比对的正确口径，不是这里的）。两处判据相反，所以这里自带一份，不借那个。
    /// </para>
    /// <para>
    /// ⚠️ **§362 / <c>C334</c> 结账：改成显式栈，取消 64 层上限。**
    /// 旧版是递归 + <c>depth &gt; 64</c> 直接判「不一致」，理由写的是
    /// 「被比较的三样东西形状有界、构造不出 64 层以上的用例」——实测**证伪**：
    /// <c>ModelMessageSource.ReplayState</c> 是 <c>object?</c>，
    /// <c>replayState.response</c> 可以是一棵 5,000 层的 JSON 树；
    /// 从 <see cref="VerifyJsonlCurrentGenerationAsync"/> 真入口喂进去，
    /// 旧版会把它报成 "replay state disagrees"。上游 <c>deepEqualJson</c> 没有这个上限。
    /// 现在用 <see cref="Stack{T}"/> 逐对比对，深度只受内存限制；
    /// 自引用结构由 <see cref="ReferencePairComparer"/> 按引用去重，不会绕圈。
    /// </para>
    /// <para>
    /// <b>键集完全一致、数值按 <see cref="CultureInfo.InvariantCulture"/> 比对、
    /// 字符串按 <see cref="StringComparison.Ordinal"/> 比对</b>——这些口径与旧版逐字相同，
    /// 只是把「递归调用」换成「压栈」。子对的入栈次序不影响结论：全部相等才返回真。
    /// </para>
    /// </remarks>
    private static bool SameValue(object? left, object? right)
    {
        var pending = new Stack<(object? Left, object? Right)>();
        var seen = new HashSet<(object Left, object Right)>(ReferencePairComparer.Instance);
        pending.Push((left, right));

        while (pending.Count > 0)
        {
            var (a, b) = pending.Pop();
            if (ReferenceEquals(a, b))
            {
                continue;
            }

            if (a is null || b is null)
            {
                return false;
            }

            // 同一对引用只比一次：既是环的兜底，也让共享子树不重复走。
            if (!seen.Add((a, b)))
            {
                continue;
            }

            if (IsNumber(a) && IsNumber(b))
            {
                if (!NumbersMatch(a, b))
                {
                    return false;
                }

                continue;
            }

            if (a is string aText)
            {
                if (b is not string bText || !string.Equals(aText, bText, StringComparison.Ordinal))
                {
                    return false;
                }

                continue;
            }

            if (a is IDictionary aMap)
            {
                if (b is not IDictionary bMap || aMap.Count != bMap.Count)
                {
                    return false;
                }

                foreach (DictionaryEntry entry in aMap)
                {
                    if (!bMap.Contains(entry.Key))
                    {
                        return false;
                    }

                    pending.Push((entry.Value, bMap[entry.Key]));
                }

                continue;
            }

            if (a is IReadOnlyDictionary<string, object?> aReadOnly)
            {
                if (b is not IReadOnlyDictionary<string, object?> bReadOnly
                    || aReadOnly.Count != bReadOnly.Count)
                {
                    return false;
                }

                foreach (var pair in aReadOnly)
                {
                    if (!bReadOnly.TryGetValue(pair.Key, out var other))
                    {
                        return false;
                    }

                    pending.Push((pair.Value, other));
                }

                continue;
            }

            if (a is IEnumerable aSequence and not string)
            {
                if (b is string || b is not IEnumerable bSequence)
                {
                    return false;
                }

                var aItems = aSequence.Cast<object?>().ToList();
                var bItems = bSequence.Cast<object?>().ToList();
                if (aItems.Count != bItems.Count)
                {
                    return false;
                }

                for (var index = 0; index < aItems.Count; index++)
                {
                    pending.Push((aItems[index], bItems[index]));
                }

                continue;
            }

            if (!a.Equals(b))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>两个数按数值相等（<c>1</c> 与 <c>1.0</c> 相等，文化不参与）。</summary>
    private static bool NumbersMatch(object left, object right) =>
        Convert.ToDouble(left, CultureInfo.InvariantCulture)
        == Convert.ToDouble(right, CultureInfo.InvariantCulture);

    /// <summary>按引用给一对容器去重，避免自引用结构让显式栈无限循环。</summary>
    private sealed class ReferencePairComparer : IEqualityComparer<(object Left, object Right)>
    {
        public static readonly ReferencePairComparer Instance = new();

        public bool Equals((object Left, object Right) x, (object Left, object Right) y) =>
            ReferenceEquals(x.Left, y.Left) && ReferenceEquals(x.Right, y.Right);

        public int GetHashCode((object Left, object Right) obj) =>
            HashCode.Combine(
                RuntimeHelpers.GetHashCode(obj.Left),
                RuntimeHelpers.GetHashCode(obj.Right));
    }

    private static bool IsNumber(object value) =>
        value is sbyte or byte or short or ushort or int or uint or long or ulong or float or double;

    private static string Sha256Hex(ReadOnlySpan<byte> bytes) =>
        Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
}
