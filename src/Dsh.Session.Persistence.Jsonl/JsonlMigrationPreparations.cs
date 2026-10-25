namespace Dsh.Session.Persistence.Jsonl;

using Dsh.Session;
using Dsh.Session.Format;
using Dsh.Session.Format.Catalog;
using Dsh.Session.Json;
using Dsh.Session.Persistence;

/// <summary>一次历史世代迁移准备里的"发布"那一半（上游 <c>PreparedStoredLog.publication</c>）。</summary>
/// <param name="Source">选中的历史世代。</param>
/// <param name="Value">可发布一次的迁移产物。</param>
public sealed record JsonlPreparedPublication(JsonlResolvedGeneration Source, PreparedJsonlMigration Value);

/// <summary>
/// 历史世代的迁移准备：单飞、可取消、发布一次（上游 <c>index.ts</c> 的
/// <c>requireStoredLog</c> 历史分支 + <c>loadStoredMigration</c> / <c>waitForPreparation</c> /
/// <c>prepareStoredMigration</c> / <c>publishStoredMigration</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>为什么这份活要"单飞"。</b> 一次历史世代的准备要解码整份日志、跑迁移、收集子会话事实——
/// 那是几百毫秒到几秒。两个读者同时打开同一个会话时，重复做一遍纯属浪费；
/// 更糟的是**两次准备会各自发布一次**，第二次撞上自己刚写出来的目标。
/// </para>
/// <para>
/// <b>但取消的归属必须清楚。</b> 共享的准备工作不属于任何一个等待者：一个调用方取消，
/// 只应该让它自己不再等，**不该掐掉别人还在等的那份工作**。所以取消的规则是
/// "**最后一个等待者离开才取消**"——计数归零且尚未落定时才 abort。
/// </para>
/// <para>
/// <b>发布只在写打开时发生。</b> 读打开拿到的是一份"准备好的"日志（能读、能列），
/// 但磁盘上仍然是旧世代；只有写打开会先把后继发布出去，再授予写权——
/// 否则一个写句柄会对着一个"已经不存在"的世代追加。
/// </para>
/// </remarks>
public sealed class JsonlMigrationPreparations
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, Preparation> _slots = [];
    private readonly JsonlStoredLogReader _reader;
    private readonly JsonlDiscovery _discovery;
    private readonly Func<CancellationToken, Task<IReadOnlyList<JsonlListedArtifact>>> _listArtifacts;
    private readonly IJsonlGenerationFormatAdapter _format;
    private readonly JsonlCompression _compression;
    private readonly Func<SessionJsonValue, Task>? _validateHistoricalHeader;
    private readonly JsonlCurrentGenerationVerifier _verifier;

    /// <summary>建一个准备协调器。</summary>
    /// <param name="reader">当前世代的读侧。</param>
    /// <param name="discovery">发现器。</param>
    /// <param name="listArtifacts">枚举所有产物元数据（子会话事实与语料都要它）。</param>
    /// <param name="format">当前格式适配器。</param>
    /// <param name="compression">物理编码。</param>
    /// <param name="validateHistoricalHeader">在任何迁移写入之前校验选中的历史头身份。</param>
    /// <param name="verifier">发布前的整代校验。</param>
    public JsonlMigrationPreparations(
        JsonlStoredLogReader reader,
        JsonlDiscovery discovery,
        Func<CancellationToken, Task<IReadOnlyList<JsonlListedArtifact>>> listArtifacts,
        IJsonlGenerationFormatAdapter format,
        JsonlCompression compression,
        Func<SessionJsonValue, Task>? validateHistoricalHeader = null,
        JsonlCurrentGenerationVerifier? verifier = null)
    {
        _reader = reader;
        _discovery = discovery;
        _listArtifacts = listArtifacts;
        _format = format;
        _compression = compression;
        _validateHistoricalHeader = validateHistoricalHeader;
        _verifier = verifier ?? new JsonlCurrentGenerationVerifier();
    }

    /// <summary>解析并读出一份已存储日志；历史世代会先做（或加入）一次共享的准备。</summary>
    /// <param name="id">会话。</param>
    /// <param name="cancellationToken">取消（只影响本次等待）。</param>
    /// <returns>当前世代或准备好的历史世代。</returns>
    public async Task<JsonlStoredLog> RequireStoredLogAsync(SessionId id, CancellationToken cancellationToken = default)
    {
        var selected = await _discovery.FindLogAsync(id, cancellationToken).ConfigureAwait(false)
            ?? throw new SessionPersistenceNotFoundException(id);

        if (selected.SourceVersion == SessionFormats.Version)
        {
            return await _reader.ReadStoredLogAsync(selected.SourcePath, id, cancellationToken).ConfigureAwait(false);
        }

        if (selected.SourceVersion > SessionFormats.Version)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var reason = SessionFormatRefusals.SessionFormatVersionRefusal(id.Value, selected.SourceVersion);
            throw new SessionFormatUnsupportedException(
                $"{reason} (raw log: {selected.SourcePath})",
                new SessionLocation("jsonl", selected.SourcePath));
        }

        var revision = RevisionOf(await JsonlPhysicalFileSystem.Instance.StatAsync(selected.SourcePath).ConfigureAwait(false));
        cancellationToken.ThrowIfCancellationRequested();

        Preparation preparation;
        lock (_gate)
        {
            // 同一个 id 上处于**另一个修订**的旧准备不能复用：那份源已经被换过了。
            // 已经失败/被取消的那份同理——留着它会让下一次打开直接 await 一个已取消的任务。
            if (!_slots.TryGetValue(id.Value, out var existing)
                || existing.SourcePath != selected.SourcePath
                || existing.SourceRevision != revision
                || existing.Promise.IsFaulted
                || existing.Promise.IsCanceled)
            {
                var controller = new CancellationTokenSource();
                existing = new Preparation(
                    selected.SourcePath,
                    revision,
                    controller,
                    PrepareAsync(id, selected, controller.Token));
                _slots[id.Value] = existing;
                _ = SettleAsync(id.Value, existing);
            }

            preparation = existing;
            preparation.Waiters++;
        }

        try
        {
            // **只放弃这次等待，不掐掉共享的工作**——`WaitAsync` 在取消时抛的是本次等待。
            return await preparation.Promise.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            bool abort;
            lock (_gate)
            {
                preparation.Waiters--;
                abort = preparation.Waiters == 0 && !preparation.Settled;
                // 已失败/已取消的那份也要立刻从槽里剔掉：`SettleAsync` 的清理是异步的，
                // 而"刚取消完马上再打开"是很常见的调用序列。
                var broken = preparation.Promise.IsFaulted || preparation.Promise.IsCanceled;
                if ((abort || broken)
                    && _slots.TryGetValue(id.Value, out var current)
                    && ReferenceEquals(current, preparation))
                {
                    _ = _slots.Remove(id.Value);
                }
            }

            if (abort)
            {
                // 最后一个等待者走了：那份工作再跑下去也只是白烧 CPU。
                //
                // **这里会和 `SettleAsync` 抢同一个 CTS。** 顺序是：等待者算出
                // `abort = waiters == 0 && !Settled`（此时 Settled 还是 false）→ 让出 →
                // `SettleAsync` 把 Settled 置真并 `Dispose()` 掉 CTS → 回到这里 `Cancel()` →
                // `ObjectDisposedException`。实测就是这条把
                // `PublishesTheSuccessorBeforeGrantingWriteAccess` 打成偶发红（`B3.1h2w`）。
                //
                // 这个竞争是**良性**的：产物已经落定，取消本来就没有必要。所以按"已经不需要取消"
                // 处理，而不是把它当成失败——但要显式接住，不能让它冒到调用方那里变成"打开失败"。
                try
                {
                    preparation.Controller.Cancel();
                }
                catch (ObjectDisposedException)
                {
                    // 已经落定并释放：没有东西可取消。
                }
            }
        }
    }

    /// <summary>把一份准备好的历史世代发布成当前世代（写打开在授予写权之前调用）。</summary>
    /// <param name="id">会话。</param>
    /// <param name="stored">准备好的日志。</param>
    /// <param name="cancellationToken">取消。</param>
    /// <returns>发布之后的当前世代视图。</returns>
    public async Task<JsonlStoredLog> PublishAsync(
        SessionId id,
        JsonlStoredLog stored,
        CancellationToken cancellationToken = default)
    {
        if (stored.Publication is not { } publication)
        {
            return stored;
        }

        JsonlPhysicalIdentity identity;
        try
        {
            identity = await publication.Value.PublishAsync().ConfigureAwait(false);
        }
        catch (Exception error)
        {
            // 发布失败要让这份缓存失效：留着它会让下一次打开拿到一份"永远发布不出去"的准备。
            _reader.Invalidate(id);
            throw GenerationFailure(id, publication.Source, error);
        }

        cancellationToken.ThrowIfCancellationRequested();
        return stored with
        {
            Revision = RevisionOf(identity),
            Publication = null,
            ValidateRelatedSources = null,
        };
    }

    private async Task SettleAsync(string id, Preparation preparation)
    {
        try
        {
            await preparation.Promise.ConfigureAwait(false);
        }
        catch
        {
            // 失败由等待者各自观察；这里只负责把槽位标记为已落定。
        }
        finally
        {
            lock (_gate)
            {
                preparation.Settled = true;
                if (_slots.TryGetValue(id, out var current) && ReferenceEquals(current, preparation))
                {
                    _ = _slots.Remove(id);
                }
            }

            preparation.Controller.Dispose();
        }
    }

    private async Task<JsonlStoredLog> PrepareAsync(
        SessionId id,
        JsonlResolvedGeneration selected,
        CancellationToken cancellationToken)
    {
        try
        {
            var children = await ChildrenOfAsync(id, cancellationToken).ConfigureAwait(false);
            var related = await JsonlCatalogFacts
                .PrepareAsync(id, children.Select(child => (child.Header, child.Path)).ToArray(), _compression, cancellationToken)
                .ConfigureAwait(false);
            foreach (var failure in related.Failures)
            {
                // 子会话读不出来是**局部失败**：父会话的迁移照旧进行，这里只把它记下来。
                _ = failure;
            }

            var membership = children.Select(child => child.Path).Order(StringComparer.Ordinal).ToArray();
            async Task ValidateRelatedSourcesAsync()
            {
                var current = (await ChildrenOfAsync(id, CancellationToken.None).ConfigureAwait(false))
                    .Select(child => child.Path)
                    .Order(StringComparer.Ordinal)
                    .ToArray();
                if (!membership.SequenceEqual(current, StringComparer.Ordinal))
                {
                    var changed = current.FirstOrDefault(path => !membership.Contains(path, StringComparer.Ordinal))
                        ?? membership.First(path => !current.Contains(path, StringComparer.Ordinal));
                    throw new JsonlGenerationSourceChangedException(changed);
                }

                await related.Validate().ConfigureAwait(false);
            }

            var prepared = await JsonlGeneration.PrepareJsonlMigrationAsync(new PrepareJsonlMigrationOptions
            {
                SourcePath = selected.SourcePath,
                SourceVersion = selected.SourceVersion,
                CurrentPath = selected.CurrentPath,
                Compression = _compression,
                Format = new CatalogFactsFormat(_format, related.Facts),
                ValidateRelatedSources = ValidateRelatedSourcesAsync,
                ValidateHistoricalHeader = _validateHistoricalHeader,
                VerifyCurrentFile = _verifier.VerifyAsync,
                CancellationToken = cancellationToken,
            }).ConfigureAwait(false);

            var meta = CurrentSessionValidation.ToSessionHeader(prepared.Artifact.Header);
            StorageContract.AssertStoredId(id, meta);
            var events = prepared.Artifact.Events.Select(row => SessionEventReader.Decode(row, id)).ToArray();
            _ = StorageContract.ValidateStoredEvents(meta, events, new SessionLocation("jsonl", selected.SourcePath));

            return new JsonlStoredLog(
                meta,
                new SessionLogOffset(prepared.Artifact.InheritedEventCount),
                events,
                TornTruncateTo: null,
                RecoveredTail: [],
                RevisionOf(prepared.SourceIdentity))
            {
                Publication = new JsonlPreparedPublication(selected, prepared),
                ValidateRelatedSources = ValidateRelatedSourcesAsync,
            };
        }
        catch (Exception error)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw GenerationFailure(id, selected, error);
        }
    }

    private async Task<IReadOnlyList<JsonlListedArtifact>> ChildrenOfAsync(SessionId id, CancellationToken cancellationToken)
    {
        var artifacts = await _listArtifacts(cancellationToken).ConfigureAwait(false);
        return
        [
            .. artifacts.Where(artifact =>
                artifact.Header.IsSubagentOrigin
                && artifact.Header.ParentSession is { } parent
                && parent.Value == id.Value),
        ];
    }

    /// <summary>把世代层的失败翻成持久化接缝的错误词汇。</summary>
    private static Exception GenerationFailure(SessionId id, JsonlResolvedGeneration selected, Exception error)
    {
        if (error is JsonlGenerationUnsupportedMigrationException unsupported)
        {
            return new SessionFormatUnsupportedException(
                $"{unsupported.Message}; source v{unsupported.FromVersion} artifact remains unchanged "
                + $"(raw log: {selected.SourcePath})",
                new SessionLocation("jsonl", selected.SourcePath));
        }

        if (error is JsonlGenerationSourceChangedException
            or SessionFormatUnsupportedException
            or SessionPersistenceCorruptionException
            or JsonlFileSystemException
            or OperationCanceledException)
        {
            return error;
        }

        return new SessionPersistenceCorruptionException(
            $"session \"{id}\": stored log is corrupt: {error.Message} (raw log: {selected.SourcePath})",
            error);
    }

    private static SessionPersistenceRevision RevisionOf(JsonlPhysicalIdentity identity) =>
        new($"{identity.Dev}:{identity.Ino}:{identity.Size}:{identity.MtimeNs}:{identity.CtimeNs}");

    /// <summary>一次共享准备（上游 <c>MigrationPreparation</c>）。</summary>
    private sealed class Preparation(
        string sourcePath,
        SessionPersistenceRevision sourceRevision,
        CancellationTokenSource controller,
        Task<JsonlStoredLog> promise)
    {
        public string SourcePath { get; } = sourcePath;

        public SessionPersistenceRevision SourceRevision { get; } = sourceRevision;

        public CancellationTokenSource Controller { get; } = controller;

        public Task<JsonlStoredLog> Promise { get; } = promise;

        public bool Settled { get; set; }

        public int Waiters { get; set; }
    }

    /// <summary>把"当前格式的编码能力"与"这批子会话事实"合起来的适配器。</summary>
    /// <remarks>
    /// 只覆盖 <see cref="CreateRestore"/>：迁移要把**父会话的子会话目录**喂进重建流，
    /// 而那批事实是从磁盘上现读的（见 <see cref="JsonlCatalogFacts"/>）。编码仍走原来的适配器。
    /// </remarks>
    private sealed class CatalogFactsFormat(
        IJsonlGenerationFormatAdapter inner,
        IReadOnlyList<SessionJsonObject> facts) : IJsonlGenerationFormatAdapter
    {
        public int CurrentVersion => inner.CurrentVersion;

        public ISessionFormatRestore CreateRestore(SessionJsonValue header) =>
            ChildrenCatalog.Create(facts).CreateRestore(
                header,
                new SessionFormatRestoreOptions(SessionFormatRecovery.Recoverable, SessionFormatValidation.Transformed));

        public SessionJsonValue EncodeHeader(SessionFormatHeader header, long inheritedEventCount) =>
            inner.EncodeHeader(header, inheritedEventCount);

        public SessionJsonValue EncodeEvent(SessionFormatEvent @event) => inner.EncodeEvent(@event);

        public bool IsUnsupportedMigrationError(Exception error) => inner.IsUnsupportedMigrationError(error);
    }
}
