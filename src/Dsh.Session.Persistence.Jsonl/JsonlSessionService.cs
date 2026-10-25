namespace Dsh.Session.Persistence.Jsonl;

using Dsh.Cosmokit;
using Dsh.Session;
using Dsh.Session.Format;
using Dsh.Session.Format.Catalog;
using Dsh.Session.Persistence;

/// <summary>JSONL 后端的服务面：创建 / 打开 / 刷新，并把句柄要的存储原语接在自身上。</summary>
/// <remarks>
/// <para>
/// <b>它就是 <see cref="IJsonlHandleStorage"/> 的实现者。</b> 上游把"服务"与"句柄的存储原语"
/// 放在同一个类里（`JsonlSessionPersistence`），本仓保留这个形状：句柄拿着服务当存储，
/// 服务的八个方法各自转给追加路径 / 物化器 / 读侧 / 发现层 / 记账器。
/// </para>
/// <para>
/// <b>本片只做"当前世代"这一半。</b> 历史世代的打开要先做迁移准备（`PreparedStoredLog` +
/// 单飞 + 发布），那是另一片；这里遇到"只有更旧世代"的会话，`ResolveCurrentLogAsync`
/// 会返回 `null`，于是打开报"不存在"——这与上游在"还没发布后继"时的读侧口径一致
/// （读侧不负责发布）。
/// </para>
/// <para>
/// <b>写打开的失败路径要同时做三件事：</b> 释放内核锁、释放进程内所有权、保留原始诊断。
/// 只做前两件会把"为什么失败"换成"释放锁也失败了"；只做第三件会让这个 id 在本进程里
/// 被永远占着。
/// </para>
/// </remarks>
public sealed class JsonlSessionService : IJsonlHandleStorage
{
    private readonly IJsonlGenerationFileSystem _files;
    private readonly string _root;
    private readonly JsonlCompression _compression;
    private readonly JsonlAppendPath _append;
    private readonly JsonlDiscovery _discovery;
    private readonly JsonlMaterializer _materializer;
    private readonly JsonlStoredLogReader _reader;
    private readonly JsonlMigrationPreparations _migrations;

    /// <summary>建一个服务。</summary>
    /// <param name="files">文件系统缝。</param>
    /// <param name="root">会话根目录（会解析成绝对路径）。</param>
    /// <param name="compression">物理编码。</param>
    /// <param name="format">当前格式的编码适配器。</param>
    /// <param name="name">后端标签（进内存修订令牌与错误文案）。</param>
    public JsonlSessionService(
        IJsonlGenerationFileSystem files,
        string root,
        JsonlCompression compression,
        IJsonlGenerationFormatAdapter format,
        string name = "jsonl")
    {
        _files = files;
        _root = Path.GetFullPath(root);
        _compression = compression;
        _append = new JsonlAppendPath(format, files, _root, compression);
        _discovery = new JsonlDiscovery(files, _root, compression);
        _materializer = new JsonlMaterializer(_append, _discovery, files, _root, compression);
        _reader = new JsonlStoredLogReader(files, _discovery, _root, compression);
        _migrations = new JsonlMigrationPreparations(
            _reader,
            _discovery,
            ListArtifactsAsync,
            format,
            compression);
        Tracker = new JsonlBackendTracker(name);
    }

    /// <summary>进程内记账（所有权、待物化表、拆除扫描）。</summary>
    public JsonlBackendTracker Tracker { get; }

    /// <summary>会话根目录（已解析成绝对路径）。</summary>
    public string Root => _root;

    /// <summary>建一个新会话并占住它的写所有权。</summary>
    /// <param name="header">不可变的头。</param>
    /// <param name="inheritedEventCount">fork 继承前缀长度；未 seed 时为 <see langword="null"/>。</param>
    /// <param name="cancellationToken">取消。</param>
    /// <returns>占住所有权的写句柄。</returns>
    /// <exception cref="SessionAlreadyExistsException">这个 id 已经被占或者磁盘上已经有它。</exception>
    /// <remarks>
    /// <b>创建时不取锁，物化时才取。</b> 物化之前没有耐久产物，别的进程无从争用；
    /// 于是"未物化的会话没有磁盘足迹"这条判据成立——目录、锁文件一个都不会出现。
    /// </remarks>
    public async Task<JsonlSessionHandle> CreateAsync(
        SessionHeader header,
        SessionLogOffset? inheritedEventCount = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(header);
        cancellationToken.ThrowIfCancellationRequested();

        var snapshot = StorageContract.MaterializeCreateHeader(header);
        // 与物化时那行头用**同一个**编码器校验一次：seeded 却缺切点这类矛盾要在创建时就拒，
        // 而不是等到第一次追加才失败。
        _ = JsonlHeaderLine.ToHeaderLine(
            snapshot,
            snapshot.IsSeeded
                ? Optional<long>.Of(inheritedEventCount?.Value ?? 0)
                : default(Optional<long>));
        var cut = inheritedEventCount ?? SessionLogOffset.Zero;

        await _reader.EnsureRootEncodingAsync(cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (Tracker.HasPending(snapshot.Id)
            || await _discovery.FindLogAsync(snapshot.Id, cancellationToken).ConfigureAwait(false) is not null)
        {
            // 创建撞 id 时"重复"本身就是判据（不是"已被占用"）。
            throw new SessionAlreadyExistsException(snapshot.Id);
        }

        cancellationToken.ThrowIfCancellationRequested();
        Tracker.RegisterCreated(snapshot, cut);
        return Tracker.Adopt(new JsonlSessionHandle(
            this,
            snapshot.Id,
            snapshot,
            SessionAccess.Write,
            new JsonlStorageHandleState { Cursor = 0, Materialized = false, InheritedEventCount = cut }));
    }

    /// <summary>打开一个已存储的会话，读或单写者写。</summary>
    /// <param name="id">会话。</param>
    /// <param name="access">读（不取所有权）或写（进程内原子占住）。</param>
    /// <param name="cancellationToken">取消。</param>
    /// <returns>打开的句柄。</returns>
    /// <exception cref="SessionPersistenceNotFoundException">磁盘上没有当前世代。</exception>
    /// <exception cref="SessionAlreadyOwnedException">已经有活的写句柄（或别的进程持锁）。</exception>
    public async Task<JsonlSessionHandle> OpenAsync(
        SessionId id,
        SessionAccess access,
        CancellationToken cancellationToken = default)
    {
        await _reader.EnsureRootEncodingAsync(cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        var pending = Tracker.PendingOf(id);
        if (access == SessionAccess.Read)
        {
            if (pending is not null)
            {
                // 未物化的会话只对本进程可见：读它得到空日志（不碰磁盘）。
                return Tracker.Adopt(new JsonlSessionHandle(
                    this,
                    id,
                    pending.Header,
                    SessionAccess.Read,
                    new JsonlStorageHandleState
                    {
                        Cursor = 0,
                        Materialized = false,
                        InheritedEventCount = pending.InheritedEventCount,
                    }));
            }

            // **读可以吃历史世代**：准备好的那份能读、能列，磁盘上仍是旧世代（发布只在写打开时发生）。
            var stored = await _migrations.RequireStoredLogAsync(id, cancellationToken).ConfigureAwait(false);
            return Tracker.Adopt(new JsonlSessionHandle(
                this,
                id,
                stored.Meta,
                SessionAccess.Read,
                new JsonlStorageHandleState
                {
                    Cursor = 0,
                    Materialized = true,
                    InheritedEventCount = stored.InheritedEventCount,
                    // 准备好的历史世代把已解码的事件直接交给句柄：再读一遍磁盘会读到旧世代。
                    Primed = stored.Publication is null
                        ? null
                        : new SessionHandleReadResult(SessionSeedEventState.Detached, stored.Events),
                }));
        }

        // 待物化条目永远属于一个**活着的**创建者句柄（close 会抹掉它），
        // 所以下面这次占住会把那种情况报成"已被占用"。
        Tracker.ClaimWrite(id);
        IJsonlWriteLease? lease = null;
        try
        {
            await _reader.EnsureRootEncodingAsync(cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            // 写可以吃**任意**世代（历史世代先迁移再发布），所以这里不能用"解析当前世代"。
            var selected = await _discovery.FindLogAsync(id, cancellationToken).ConfigureAwait(false)
                ?? throw new SessionPersistenceNotFoundException(id);
            if (selected.SourceVersion > SessionFormats.Version)
            {
                // 更新的一侧必须报"去升级"，而且要点名那份文件。
                var reason = SessionFormatRefusals.SessionFormatVersionRefusal(id.Value, selected.SourceVersion);
                throw new SessionFormatUnsupportedException(
                    $"{reason} (raw log: {selected.SourcePath})",
                    new SessionLocation("jsonl", selected.SourcePath));
            }

            // 锁落在**产物所在的那个目录**上：路径算错了就等于锁在另一个目录上，两个写者互不相识。
            lease = await JsonlWriteLease
                .AcquireAsync(Path.GetDirectoryName(selected.SourcePath)!, id)
                .ConfigureAwait(false);
            var stored = await _migrations.RequireStoredLogAsync(id, cancellationToken).ConfigureAwait(false);
            // **先发布，再授予写权**：否则写句柄会对着一个"已经不存在"的旧世代追加。
            stored = await _migrations.PublishAsync(id, stored, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return Tracker.Adopt(new JsonlSessionHandle(
                this,
                id,
                stored.Meta,
                SessionAccess.Write,
                new JsonlStorageHandleState
                {
                    Cursor = stored.Events.Count,
                    Materialized = true,
                    TornTruncateTo = stored.TornTruncateTo,
                    RecoveredTail = stored.RecoveredTail,
                    InheritedEventCount = stored.InheritedEventCount,
                    Primed = new SessionHandleReadResult(SessionSeedEventState.Detached, stored.Events),
                },
                lease));
        }
        catch (Exception failure)
        {
            Exception? releaseFailure = null;
            if (lease is not null)
            {
                try
                {
                    await lease.ReleaseAsync().ConfigureAwait(false);
                }
                catch (Exception error)
                {
                    releaseFailure = error;
                }
            }

            // 无论锁那一步怎么样，进程内的所有权都要放掉：跳过它 = 这个 id 再也没法打开。
            Tracker.ReleaseClaim(id);
            if (releaseFailure is not null)
            {
                throw new AggregateException(
                    $"session \"{id}\": write open failed and its lock release failed",
                    [failure, releaseFailure]);
            }

            throw;
        }
    }

    /// <summary>不读事件正文地观察一个已存储会话。</summary>
    /// <param name="id">要观察的会话。</param>
    /// <param name="cancellationToken">取消。</param>
    /// <returns>快照（<c>SizeBytes</c> 带物理产物字节数）；会话不存在时为 <see langword="null"/>。</returns>
    /// <exception cref="SessionFormatUnsupportedException">这份头是更新版本的（给"去升级"）。</exception>
    public async Task<SessionPersistenceSnapshot?> StatAsync(
        SessionId id,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await _reader.EnsureRootEncodingAsync(cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        var pending = Tracker.PendingOf(id);
        if (pending is not null)
        {
            // 待物化的会话只有内存里的修订：它还没有物理产物可观察。
            return new SessionPersistenceSnapshot(pending.Header, pending.Revision);
        }

        var selected = await _discovery.FindLogAsync(id, cancellationToken).ConfigureAwait(false);
        if (selected is null)
        {
            return null;
        }

        var metadata = await ReadGenerationHeaderAsync(selected, id, cancellationToken).ConfigureAwait(false);
        if (metadata is not { } resolved)
        {
            return null;
        }

        try
        {
            var identity = await _files.StatAsync(selected.SourcePath).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            var revision = selected.SourceVersion < SessionFormats.Version
                // **历史世代的身份取决于整个保留下来的语料**：打开它时可能从任何一份保留的源迁移，
                // 所以"这一代自己的修订"不够——别的保留源变了，这次观察的结果也可能变。
                ? new SessionPersistenceRevision(
                    $"{RevisionOf(identity).Value}:{await HistoricalCorpusRevisionAsync(cancellationToken).ConfigureAwait(false)}")
                : RevisionOf(identity);
            return new SessionPersistenceSnapshot(resolved.Header, revision)
            {
                FormatStatus = resolved.Status == SessionFormatHeaderStatus.Current
                    ? SessionPersistenceFormatStatus.Current
                    : SessionPersistenceFormatStatus.MigrationRequired,
                SizeBytes = identity.Size,
            };
        }
        catch (JsonlFileSystemException error) when (error.Code == "ENOENT")
        {
            cancellationToken.ThrowIfCancellationRequested();
            // 产物在发现与 stat 之间消失了：那是"不存在"，不是故障。
            return null;
        }
    }

    /// <summary>读一份选中世代**只有头**的元数据，不解码正文。</summary>
    private async Task<(SessionHeader Header, SessionFormatHeaderStatus Status)?> ReadGenerationHeaderAsync(
        JsonlResolvedGeneration selected,
        SessionId? expectedId,
        CancellationToken cancellationToken)
    {
        string? first;
        try
        {
            first = _compression == JsonlCompression.Zstd
                ? await _discovery.ReadFirstZstdLineAsync(selected.SourcePath, cancellationToken).ConfigureAwait(false)
                : await _discovery.ReadFirstLineAsync(selected.SourcePath, cancellationToken).ConfigureAwait(false);
        }
        catch (JsonlFileSystemException error) when (error.Code == "ENOENT")
        {
            cancellationToken.ThrowIfCancellationRequested();
            return null;
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (first is null)
        {
            return null;
        }

        SessionJsonValue? value;
        try
        {
            value = SessionJsonText.Parse(first);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            // 头一行连 JSON 都不是：这份产物在这个意义上"没有可用的头"，不是"版本不支持"。
            return null;
        }

        JsonlHeaderPolicy.AssertNoRetiredHeaderFields(value);
        var result = SessionFormatCatalogAssembly.Catalog.ReadHeader(value!);
        if (result.StoredVersion.HasValue && result.StoredVersion.Value != selected.SourceVersion)
        {
            // **文件名与头里的版本必须一致。** 不一致说明有人在改文件名或改了内容，
            // 而两者任一都可能让"按文件名选世代"这套判据失效。
            throw new InvalidOperationException(
                $"session generation filename identifies v{selected.SourceVersion}, "
                + $"but its header identifies v{result.StoredVersion.Value}");
        }

        if (result.Status == SessionFormatHeaderStatus.Unsupported)
        {
            var physicalId = PhysicalId(value!);
            var reason = result.StoredVersion.HasValue && result.StoredVersion.Value > SessionFormats.Version
                ? SessionFormatRefusals.SessionFormatVersionRefusal(physicalId, result.StoredVersion.Value)
                : result.Reason!;
            throw new SessionFormatUnsupportedException(
                $"{reason} (raw log: {selected.SourcePath})",
                new SessionLocation("jsonl", selected.SourcePath));
        }

        if (result.Status == SessionFormatHeaderStatus.Malformed)
        {
            return null;
        }

        var header = CurrentSessionValidation.ToSessionHeader(result.Header!);
        await _discovery
            .AssertStoredIdentityAsync(selected.SourcePath, selected.SourceVersion, header, expectedId, cancellationToken)
            .ConfigureAwait(false);
        return (header, result.Status);
    }

    /// <summary>历史世代的语料指纹：每一份保留世代的路径与修订一起哈希。</summary>
    private async Task<string> HistoricalCorpusRevisionAsync(CancellationToken cancellationToken)
    {
        var paths = (await _discovery.ListGenerationsAsync(cancellationToken).ConfigureAwait(false))
            .Select(generation => generation.SourcePath)
            .Order(StringComparer.Ordinal)
            .ToArray();

        using var hash = System.Security.Cryptography.IncrementalHash.CreateHash(
            System.Security.Cryptography.HashAlgorithmName.SHA256);
        foreach (var path in paths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string revision;
            try
            {
                revision = RevisionOf(await _files.StatAsync(path).ConfigureAwait(false)).Value;
            }
            catch (JsonlFileSystemException error) when (error.Code == "ENOENT")
            {
                // 语料成员在扫描与 stat 之间消失：仍然要进指纹（否则"少了一份"这件事不可见）。
                revision = "missing";
            }

            // 上游这一段是 `JSON.stringify([path, revision])`：这里逐字给出那个形状。
            hash.AppendData(System.Text.Encoding.UTF8.GetBytes(string.Concat("[\"", path, "\",\"", revision, "\"]")));
        }

        cancellationToken.ThrowIfCancellationRequested();
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    private static SessionPersistenceRevision RevisionOf(JsonlPhysicalIdentity identity) =>
        new($"{identity.Dev}:{identity.Ino}:{identity.Size}:{identity.MtimeNs}:{identity.CtimeNs}");

    private static string PhysicalId(SessionJsonValue value) =>
        value is SessionJsonObject @object && @object.Get("id") is SessionJsonString id
            ? id.Value
            : (value is SessionJsonObject holder ? holder.Get("id")?.ToString() ?? string.Empty : string.Empty);

    /// <summary>列出本进程能看见的每个已存储会话。</summary>
    /// <param name="cancellationToken">取消。</param>
    /// <returns>每个会话一个快照；顺序不作承诺。</returns>
    /// <remarks>
    /// <para>
    /// <b>待物化表要在扫盘**之前**快照。</b> 一个会话的第一次追加如果正好落在扫描中间，
    /// 它的产物可能早于这次扫描的目录列举、却晚于这份快照——先拍快照能保证
    /// "刚建出来就能列到"这件事没有空窗。
    /// </para>
    /// <para>
    /// <b>产物在发现与 stat 之间消失不算失败。</b> 那是"这个会话刚被删掉"，
    /// 跳过它就是正确结果；把它当故障会让整个列表因为一个已删除的会话而失败。
    /// </para>
    /// </remarks>
    public async Task<IReadOnlyList<SessionPersistenceSnapshot>> ListAsync(
        CancellationToken cancellationToken = default)
    {
        var snapshots = new List<SessionPersistenceSnapshot>();
        var listed = new HashSet<string>(StringComparer.Ordinal);
        var pending = Tracker.PendingEntries();
        var artifacts = await ListArtifactsAsync(cancellationToken).ConfigureAwait(false);
        var corpusRevision = artifacts.Any(artifact => artifact.SourceVersion < SessionFormats.Version)
            ? await HistoricalCorpusRevisionAsync(cancellationToken).ConfigureAwait(false)
            : null;

        foreach (var artifact in artifacts)
        {
            cancellationToken.ThrowIfCancellationRequested();
            JsonlPhysicalIdentity identity;
            try
            {
                identity = await _files.StatAsync(artifact.Path).ConfigureAwait(false);
            }
            catch (JsonlFileSystemException error) when (error.Code == "ENOENT")
            {
                continue;
            }

            _ = listed.Add(artifact.Header.Id.Value);
            var revision = artifact.SourceVersion < SessionFormats.Version
                ? new SessionPersistenceRevision($"{RevisionOf(identity).Value}:{corpusRevision}")
                : RevisionOf(identity);
            snapshots.Add(new SessionPersistenceSnapshot(artifact.Header, revision)
            {
                FormatStatus = artifact.Status == SessionFormatHeaderStatus.Current
                    ? SessionPersistenceFormatStatus.Current
                    : SessionPersistenceFormatStatus.MigrationRequired,
                SizeBytes = identity.Size,
            });
        }

        foreach (var (id, entry) in pending)
        {
            if (!listed.Contains(id.Value))
            {
                // 未被任何产物覆盖的待物化会话：只有内存里的头与修订。
                snapshots.Add(new SessionPersistenceSnapshot(entry.Header, entry.Revision));
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        return snapshots;
    }

    /// <summary>枚举每一份可读的产物元数据（不解码正文）。</summary>
    private async Task<IReadOnlyList<JsonlListedArtifact>> ListArtifactsAsync(CancellationToken cancellationToken)
    {
        await _reader.EnsureRootEncodingAsync(cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        var artifacts = new List<JsonlListedArtifact>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var selected in await _discovery.ListGenerationsAsync(cancellationToken).ConfigureAwait(false))
        {
            cancellationToken.ThrowIfCancellationRequested();
            (SessionHeader Header, SessionFormatHeaderStatus Status)? metadata;
            try
            {
                metadata = await ReadGenerationHeaderAsync(selected, null, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception error) when (error is SessionFormatUnsupportedException or SessionPersistenceCorruptionException)
            {
                // **一份读不懂的产物不该让整个列表失败。** 它只是不出现在列表里——
                // 与"打开它会报错"是两件事：列表是"这个根目录里有什么"，
                // 而"那一份读不懂"由打开它的人承担。
                continue;
            }

            if (metadata is not { } resolved)
            {
                continue;
            }

            if (!ids.Add(resolved.Header.Id.Value))
            {
                throw new InvalidOperationException(
                    $"duplicate JSONL session id \"{resolved.Header.Id.Value}\" appears in multiple project directories");
            }

            artifacts.Add(new JsonlListedArtifact(
                resolved.Header,
                resolved.Status,
                selected.SourcePath,
                selected.SourceVersion));
        }

        cancellationToken.ThrowIfCancellationRequested();
        return artifacts;
    }

    /// <summary>把每个活着的写句柄排空并刷新（服务级耐久屏障）。</summary>
    /// <returns>全部刷完。</returns>
    public Task FlushAllAsync() => Tracker.FlushAllAsync();

    /// <summary>拆除：关掉所有还开着的句柄。</summary>
    /// <returns>全部关完。</returns>
    public Task CloseAllAsync() => Tracker.CloseAllAsync();

    /// <inheritdoc />
    public async Task PersistBatchAsync(
        SessionHeader header,
        IReadOnlyList<SessionEvent> events,
        bool isMaterialized,
        SessionLogOffset inheritedEventCount)
    {
        _reader.Invalidate(header.Id);
        await _reader.EnsureRootEncodingAsync().ConfigureAwait(false);
        if (isMaterialized)
        {
            await _append.AppendLinesAsync(header, events).ConfigureAwait(false);
            return;
        }

        await _materializer.MaterializeAsync(header, inheritedEventCount, events).ConfigureAwait(false);
        Tracker.Materialized(header.Id);
    }

    /// <inheritdoc />
    public async Task PersistHeaderAsync(SessionHeader header, SessionLogOffset inheritedEventCount)
    {
        _reader.Invalidate(header.Id);
        await _reader.EnsureRootEncodingAsync().ConfigureAwait(false);
        await _materializer.MaterializeAsync(header, inheritedEventCount, []).ConfigureAwait(false);
        Tracker.Materialized(header.Id);
    }

    /// <inheritdoc />
    public Task TruncateTornTailAsync(SessionHeader header, long truncateTo)
    {
        _reader.Invalidate(header.Id);
        return _append.RepairAsync(header, truncateTo);
    }

    /// <inheritdoc />
    public Task<string?> ResolveCurrentLogAsync(SessionId id, CancellationToken cancellationToken = default) =>
        _reader.ResolveCurrentLogAsync(id, cancellationToken);

    /// <inheritdoc />
    public async Task<SessionHandleReadResult> ReadStoredLogAsync(
        string path,
        SessionId expectedId,
        CancellationToken cancellationToken = default)
    {
        var stored = await _reader.ReadStoredLogAsync(path, expectedId, cancellationToken).ConfigureAwait(false);
        return new SessionHandleReadResult(SessionSeedEventState.Detached, stored.Events);
    }

    /// <inheritdoc />
    public bool HasPendingSession(SessionId id) => Tracker.HasPending(id);

    /// <inheritdoc />
    public Task<IJsonlWriteLease> AcquireWriteLeaseAsync(SessionHeader header)
    {
        // 反向产物要在取锁建目录**之前**拒绝：那是目录还能不存在的最后时刻。
        return AcquireCoreAsync(header);

        async Task<IJsonlWriteLease> AcquireCoreAsync(SessionHeader meta)
        {
            await _discovery.RejectOppositeArtifactAsync(meta.Cwd, meta.Id).ConfigureAwait(false);
            return await JsonlWriteLease
                .AcquireAsync(JsonlPaths.SessionDir(_root, meta.Cwd, meta.Id.Value), meta.Id)
                .ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public void ReleaseHandle(JsonlSessionHandle handle, bool materialized) =>
        Tracker.Release(handle, materialized);

    private Task<JsonlStoredLog> RequireStoredLogAsync(SessionId id, CancellationToken cancellationToken) =>
        _migrations.RequireStoredLogAsync(id, cancellationToken);
}

/// <summary>列表用的一份产物元数据（上游 <c>listArtifacts</c> 的元素）。</summary>
/// <param name="Header">逻辑头。</param>
/// <param name="Status">格式目录给出的分类。</param>
/// <param name="Path">这份产物在磁盘上的路径。</param>
/// <param name="SourceVersion">它的物理格式版本。</param>
public sealed record JsonlListedArtifact(
    SessionHeader Header,
    Dsh.Session.Format.SessionFormatHeaderStatus Status,
    string Path,
    int SourceVersion);
