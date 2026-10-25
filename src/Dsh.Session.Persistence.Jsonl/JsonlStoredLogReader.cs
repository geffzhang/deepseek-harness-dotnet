namespace Dsh.Session.Persistence.Jsonl;

using Dsh.Session;
using Dsh.Session.Format;
using Dsh.Session.Json;
using Dsh.Session.Persistence;

/// <summary>一次解码 + 校验之后的已存储日志（上游 <c>CurrentStoredLog</c>）。</summary>
/// <param name="Meta">头里的逻辑元数据。</param>
/// <param name="InheritedEventCount">继承前缀长度。</param>
/// <param name="Events">连续的运行时事件。</param>
/// <param name="TornTruncateTo">撕裂尾巴的截断点；没有撕裂时为 <see langword="null"/>。</param>
/// <param name="RecoveredTail">从撕裂的最后一帧里恢复出来的完整事件。</param>
/// <param name="Revision">解码那一刻的 stat 修订（下次读用它判断是否需要重新解码）。</param>
public sealed record JsonlStoredLog(
    SessionHeader Meta,
    SessionLogOffset InheritedEventCount,
    IReadOnlyList<SessionEvent> Events,
    long? TornTruncateTo,
    IReadOnlyList<SessionEvent> RecoveredTail,
    SessionPersistenceRevision Revision)
{
    /// <summary>
    /// 准备好了但**还没发布**的历史世代带着这一份发布动作；当前世代恒为 <see langword="null"/>。
    /// </summary>
    /// <remarks>
    /// <b>"能读"与"已发布"是两件事。</b> 读打开拿到的可以是准备好的历史世代（磁盘上还是旧世代），
    /// 只有写打开会先把后继发布出去再授予写权——否则写句柄会对着一个"已经不存在"的世代追加。
    /// </remarks>
    public JsonlPreparedPublication? Publication { get; init; }

    /// <summary>这份准备依赖的子会话目录事实还没变；准备好之后、发布之前各校验一次。</summary>
    public Func<Task>? ValidateRelatedSources { get; init; }
}

/// <summary>把一份已存储的日志读出来并校验（上游 <c>index.ts</c> 的读侧）。</summary>
/// <remarks>
/// <para>
/// <b>冷读缓存是这一层唯一的状态，也是唯一容易做错的地方。</b> 上游的用途很窄：
/// "观察一次、紧接着恢复一次"这两步之间不重复解码同一份日志。所以只留两天条目，
/// 并且用 stat 修订当守卫——**本地每次变更都要作废它**，而外来的写通过修订不匹配自然穿透。
/// 没有这道作废，"写完之后再读还是旧内容"会变成一个极难查的 bug。
/// </para>
/// <para>
/// <b>撕裂不是损坏。</b> 一份日志可以在最后一帧写到一半时崩溃：前面完整的帧仍然可读，
/// 那几个完整记录也仍然算数。读侧要做的是把"可信到哪里"（<see cref="JsonlStoredLog.TornTruncateTo"/>）
/// 和"从撕裂里救回来什么"（<see cref="JsonlStoredLog.RecoveredTail"/>）一起交出去，
/// 由写路径去截断并重写——自己动手修就不是读了。
/// </para>
/// </remarks>
public sealed class JsonlStoredLogReader
{
    private const int MemoMaxEntries = 2;
    private const int ZstdDecodeYieldIntervalMs = 500;

    private readonly IJsonlGenerationFileSystem _files;
    private readonly JsonlDiscovery _discovery;
    private readonly string _root;
    private readonly JsonlCompression _compression;
    private readonly Lock _gate = new();

    /// <summary>按访问顺序排列的冷读缓存（第一个最旧）。</summary>
    private readonly List<KeyValuePair<SessionId, JsonlStoredLog>> _memo = [];
    private Task? _rootEncodingCheck;

    /// <summary>建一个读侧。</summary>
    /// <param name="files">文件系统缝。</param>
    /// <param name="discovery">发现器。</param>
    /// <param name="root">会话根目录（已解析成绝对路径）。</param>
    /// <param name="compression">物理编码。</param>
    public JsonlStoredLogReader(
        IJsonlGenerationFileSystem files,
        JsonlDiscovery discovery,
        string root,
        JsonlCompression compression)
    {
        _files = files;
        _discovery = discovery;
        _root = root;
        _compression = compression;
    }

    /// <summary>读一份已存储的日志（带冷读缓存）。</summary>
    /// <param name="path">物理路径。</param>
    /// <param name="expectedId">这份日志必须属于的会话。</param>
    /// <param name="cancellationToken">取消。</param>
    /// <returns>校验过的日志。</returns>
    /// <exception cref="SessionPersistenceCorruptionException">这份日志坏了。</exception>
    /// <exception cref="SessionFormatUnsupportedException">这份日志这一份构建读不懂。</exception>
    public async Task<JsonlStoredLog> ReadStoredLogAsync(
        string path,
        SessionId expectedId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var probe = RevisionOf(await _files.StatAsync(path).ConfigureAwait(false));

        lock (_gate)
        {
            var index = _memo.FindIndex(entry => entry.Key.Value == expectedId.Value);
            if (index >= 0 && _memo[index].Value.Revision == probe)
            {
                // 命中也要挪到末尾：缓存是 LRU，不是 FIFO。
                var hit = _memo[index];
                _memo.RemoveAt(index);
                _memo.Add(hit);
                return hit.Value;
            }
        }

        var stable = await JsonlGeneration.ReadStableJsonlFileAsync(path, cancellationToken).ConfigureAwait(false);
        return await DecodeStoredLogAsync(
            path,
            expectedId,
            stable.Bytes,
            RevisionOf(stable.Identity),
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>丢到某个会话的冷读缓存（本地每次落盘之前调用）。</summary>
    /// <param name="id">会话。</param>
    public void Invalidate(SessionId id)
    {
        lock (_gate)
        {
            _ = _memo.RemoveAll(entry => entry.Key.Value == id.Value);
        }
    }

    /// <summary>解析一份会话的当前世代路径。</summary>
    /// <param name="id">会话。</param>
    /// <param name="cancellationToken">取消。</param>
    /// <returns>当前世代路径；只有更旧的历史世代时为 <see langword="null"/>。</returns>
    /// <exception cref="SessionFormatUnsupportedException">磁盘上是更新版本的日志。</exception>
    public async Task<string?> ResolveCurrentLogAsync(SessionId id, CancellationToken cancellationToken = default)
    {
        await EnsureRootEncodingAsync(cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        var selected = await _discovery.FindLogAsync(id, cancellationToken).ConfigureAwait(false);
        if (selected is null)
        {
            return null;
        }

        if (selected.SourceVersion == SessionFormats.Version)
        {
            return selected.SourcePath;
        }

        if (selected.SourceVersion < SessionFormats.Version)
        {
            // 更旧的世代是"还没发布的后继"：读侧不负责发布，所以这里报"没有当前世代"。
            return null;
        }

        // 更新的一侧必须报"去升级"，而且要点名那份文件——报成"损坏"会让用户去查数据。
        var reason = SessionFormatRefusals.SessionFormatVersionRefusal(id.Value, selected.SourceVersion);
        throw new SessionFormatUnsupportedException(
            $"{reason} (raw log: {selected.SourcePath})",
            new SessionLocation("jsonl", selected.SourcePath));
    }

    /// <summary>拒绝"根目录整体属于另一种编码"（每个后端只做一次）。</summary>
    /// <param name="cancellationToken">取消。</param>
    /// <returns>编码一致即完成。</returns>
    /// <exception cref="InvalidOperationException">根目录里有反向编码的产物。</exception>
    public Task EnsureRootEncodingAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            // **缓存里的那个 Task 不能带任何调用方的取消令牌。**
            // 检查是"每个后端一次"的共享工作，不属于任何一个调用方：把某个调用方的令牌带进去，
            // 一次预取消就会把缓存永久毒化——之后**每一次**打开都在 await 一个已取消的任务。
            // （上游那个缓存同理：`checkRootEncoding()` 根本不接 signal。）
            return _rootEncodingCheck ??= CheckRootEncodingAsync(CancellationToken.None);
        }
    }

    private async Task CheckRootEncodingAsync(CancellationToken cancellationToken)
    {
        foreach (var project in await _discovery.ListProjectDirsAsync(cancellationToken).ConfigureAwait(false))
        {
            foreach (var dir in await _discovery.ListSessionDirsAsync(project, cancellationToken).ConfigureAwait(false))
            {
                var incompatible = await _discovery
                    .FindOppositeGenerationInDirectoryAsync(dir, cancellationToken)
                    .ConfigureAwait(false);
                if (incompatible is not null)
                {
                    throw new InvalidOperationException(
                        $"session artifact \"{incompatible}\" uses {JsonlNaming.LogSuffix(_discovery.OppositeCompression)}, "
                        + $"but this backend is configured for compression "
                        + $"{(_compression == JsonlCompression.Zstd ? "\"zstd\"" : "\"none\"")}; "
                        + "use a separate root or select the matching compression mode");
                }
            }
        }
    }

    /// <summary>解码 + 校验一份已经稳定的物理快照，并放进冷读缓存。</summary>
    private async Task<JsonlStoredLog> DecodeStoredLogAsync(
        string path,
        SessionId expectedId,
        byte[] buffer,
        SessionPersistenceRevision revision,
        CancellationToken cancellationToken)
    {
        JsonlLogScan scan;
        long? tornTruncateTo;
        IReadOnlyList<SessionEvent> recoveredTail = [];
        try
        {
            if (_compression == JsonlCompression.Zstd)
            {
                (scan, tornTruncateTo, recoveredTail) = await ReadZstdPrefixAsync(buffer, expectedId, cancellationToken)
                    .ConfigureAwait(false);
            }
            else
            {
                cancellationToken.ThrowIfCancellationRequested();
                scan = JsonlLogScanner.Scan(buffer);
                cancellationToken.ThrowIfCancellationRequested();
                // 一条被撕裂的原始尾巴是一条不完整的 JSONL 行，里面没有完整记录可恢复。
                tornTruncateTo = scan.CommittedBytes < buffer.Length ? scan.CommittedBytes : null;
            }
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // 解析期的**格式拒绝**发生在任何头之前，所以要点名这一次读的产物；
            // 其余解析失败都是"解码器读不懂这些已提交字节"，按损坏归类。
            if (error is SessionFormatUnsupportedException unsupported)
            {
                throw new SessionFormatUnsupportedException(
                    $"{unsupported.Message} (raw log: {path})",
                    new SessionLocation("jsonl", path));
            }

            throw new SessionPersistenceCorruptionException(
                $"session \"{expectedId}\": stored log is corrupt: {error.Message} (raw log: {path})",
                error);
        }

        cancellationToken.ThrowIfCancellationRequested();
        await _discovery
            .AssertStoredIdentityAsync(path, SessionFormats.Version, scan.Meta, expectedId, cancellationToken)
            .ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        StorageContract.AssertStoredId(expectedId, scan.Meta);

        IReadOnlyList<SessionEvent> events;
        try
        {
            // 桥：格式层事件 → 运行时事件。这一步在**这一层**显式做，不藏进扫描器——
            // 藏进去会让"格式层不认识会话强类型"这条分工消失（见 `JsonlLogScan` 的文档）。
            events = [.. scan.Events.Select(row => SessionEventReader.Decode(row, expectedId))];
        }
        catch (Exception error) when (error is SessionEventUnsupportedException or NotSupportedException)
        {
            throw new SessionFormatUnsupportedException(
                $"{error.Message} (raw log: {path})",
                new SessionLocation("jsonl", path));
        }

        var location = new SessionLocation("jsonl", path);
        _ = StorageContract.ValidateStoredEvents(scan.Meta, events, location);

        var stored = new JsonlStoredLog(
            scan.Meta,
            scan.InheritedEventCount,
            events,
            tornTruncateTo,
            recoveredTail,
            revision);
        Memoize(expectedId, stored);
        return stored;
    }

    /// <summary>解码所有完整帧，并从撕裂的最后一帧里救回完整记录。</summary>
    private async Task<(JsonlLogScan Scan, long? TornTruncateTo, IReadOnlyList<SessionEvent> RecoveredTail)>
        ReadZstdPrefixAsync(byte[] buffer, SessionId expectedId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var scan = JsonlZstdFrames.Scan(buffer);
        cancellationToken.ThrowIfCancellationRequested();
        if (scan.Frames.Count == 0)
        {
            throw new SessionFormatException("empty or header-less Zstandard session log");
        }

        var decoder = JsonlZstdCodec.CreateFrameDecoder();
        try
        {
            var decoded = decoder.Decode(buffer, scan.Frames).GetEnumerator();
            cancellationToken.ThrowIfCancellationRequested();
            if (!decoded.MoveNext())
            {
                throw new SessionFormatException("empty or header-less Zstandard session log");
            }

            AssertZstdHeaderFrame(decoded.Current);
            // 第一帧**就是**那条头行：它进构造函数（解析头），后面的帧才走 Write。
            var scanner = new JsonlLogScanner(decoded.Current);

            var remaining = scan.Frames.Count - 1;
            var deadline = Environment.TickCount64 + ZstdDecodeYieldIntervalMs;
            while (decoded.MoveNext())
            {
                cancellationToken.ThrowIfCancellationRequested();
                scanner.Write(decoded.Current);
                remaining--;
                if (remaining > 0 && Environment.TickCount64 >= deadline)
                {
                    // 大日志解码要让出线程：一份几百帧的产物一口气解完，宿主整段时间是卡的。
                    await Task.Yield();
                    cancellationToken.ThrowIfCancellationRequested();
                    deadline = Environment.TickCount64 + ZstdDecodeYieldIntervalMs;
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            var complete = scanner.Checkpoint();
            if (complete.CommittedBytes != complete.InputBytes)
            {
                throw new SessionFormatException(
                    "corrupt Zstandard session log: complete frame contains a torn JSONL record");
            }

            if (scan.TornStart is not { } tornStart)
            {
                var whole = scanner.Finish();
                return (whole, null, []);
            }

            // 撕裂的最后一帧：那次追加没落定，但已经刷进这帧的完整记录是**真实发出去的事件**。
            byte[] recoveredPlaintext = [];
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                recoveredPlaintext = JsonlZstdCodec.DecompressPrefix(buffer.AsSpan(tornStart));
            }
            catch (Exception) when (!cancellationToken.IsCancellationRequested)
            {
                // 结构上不完整的帧可能一个字节都解不出来；前面那些完整帧仍然可恢复。
            }

            cancellationToken.ThrowIfCancellationRequested();
            scanner.Write(recoveredPlaintext);
            var prefix = scanner.Finish();
            var recovered = prefix.Events
                .Skip((int)complete.EventCount.Value)
                .Select(row => SessionEventReader.Decode(row, expectedId))
                .ToArray();
            return (prefix, tornStart, recovered);
        }
        finally
        {
            decoder.Close();
        }
    }

    private void Memoize(SessionId id, JsonlStoredLog stored)
    {
        lock (_gate)
        {
            _ = _memo.RemoveAll(entry => entry.Key.Value == id.Value);
            _memo.Add(new KeyValuePair<SessionId, JsonlStoredLog>(id, stored));
            while (_memo.Count > MemoMaxEntries)
            {
                _memo.RemoveAt(0);
            }
        }
    }

    private static SessionPersistenceRevision RevisionOf(JsonlPhysicalIdentity identity) =>
        new($"{identity.Dev}:{identity.Ino}:{identity.Size}:{identity.MtimeNs}:{identity.CtimeNs}");

    private static void AssertZstdHeaderFrame(byte[] plaintext)
    {
        if (plaintext.Length == 0 || Array.IndexOf(plaintext, (byte)0x0A) != plaintext.Length - 1)
        {
            throw new SessionFormatException(
                "corrupt Zstandard session log: first frame is not exactly one header line");
        }
    }
}
