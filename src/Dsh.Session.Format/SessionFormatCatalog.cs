namespace Dsh.Session.Format;

using Dsh.Cosmokit;

/// <summary>构建静态的物理分派与相邻迁移目录（上游 <c>catalog.ts</c>）。</summary>
/// <remarks>
/// <para>
/// <b>为什么"编解码器"与"迁移边"要放在同一个目录里。</b> 两者单独拿出来都是不完整的：
/// 只有迁移边，头能从 v0 转到 v4，但没有任何东西会把物理行变成逻辑事件；
/// 只有 codec，v0 的正文读得出来，但它不是今天的形状。目录在构造期把
/// "0 到当前版本每一段既有 codec 又有边"一起查完，于是"这份构建能不能读那份日志"
/// 在装配阶段就有答案（`C126`）。
/// </para>
/// <para>
/// <b>整个对象是不可变的。</b> 上游最后 <c>Object.freeze</c> 了返回的对象；
/// 本仓的类型只有一个私有构造函数，字段全是 <c>readonly</c>。
/// </para>
/// </remarks>
public sealed class SessionFormatCatalog : ISessionFormatCatalog
{
    private readonly ISessionFormatChain _chain;
    private readonly Dictionary<long, ISessionFormatCodec> _codecs;
    private readonly SessionFormatCatalogOptions _options;

    private SessionFormatCatalog(SessionFormatCatalogOptions options, ISessionFormatChain chain)
    {
        _options = options;
        _chain = chain;
        CurrentVersion = chain.CurrentVersion;

        _codecs = [];
        var order = new List<long>();
        foreach (var codec in options.Codecs)
        {
            ArgumentNullException.ThrowIfNull(codec);
            var version = SessionFormatJson.Count(
                SessionJsonNumber.Of(codec.Version),
                "Session format codec version");
            if (_codecs.ContainsKey(version))
            {
                throw new SessionFormatException($"Session format codec v{version} is duplicated");
            }

            _codecs[version] = codec;
            order.Add(version);
        }

        for (var version = 0L; version <= CurrentVersion; version++)
        {
            if (!_codecs.ContainsKey(version))
            {
                throw new SessionFormatException($"Session format codec v{version} is missing");
            }
        }

        if (_codecs.Count != CurrentVersion + 1)
        {
            var invalid = order.First(version => version > CurrentVersion);
            throw new SessionFormatException(
                $"Session format codec v{invalid} is newer than current v{CurrentVersion}");
        }
    }

    /// <inheritdoc />
    public long CurrentVersion { get; }

    /// <summary>编译一份构建静态的目录。</summary>
    /// <param name="options">codec、迁移边、当前版本与两个还原器。</param>
    /// <returns>目录。</returns>
    /// <exception cref="SessionFormatException">codec 重复、缺失或比当前版本更新。</exception>
    /// <remarks>
    /// <b>先建链再查 codec。</b> 顺序照上游：迁移链的错（"缺 v1→v2 这段边"）比 codec 的错
    /// 更能说明装配问题，而两份都错的时候先看到哪一条会影响排查方向。
    /// </remarks>
    public static ISessionFormatCatalog Create(SessionFormatCatalogOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(options.Codecs);
        ArgumentNullException.ThrowIfNull(options.RestoreCurrent);
        ArgumentNullException.ThrowIfNull(options.RestoreTransformedCurrent);
        ArgumentNullException.ThrowIfNull(options.CurrentEncoder);

        var chain = SessionFormatChain.Create(new SessionFormatChainOptions(
            options.CurrentVersion,
            options.Migrations,
            options.RestoreCurrentHeader));

        return new SessionFormatCatalog(options, chain);
    }

    /// <inheritdoc />
    public SessionFormatHeaderReadResult ReadHeader(SessionJsonValue headerValue)
    {
        ArgumentNullException.ThrowIfNull(headerValue);

        long storedVersion;
        try
        {
            storedVersion = SessionFormatJson.InspectVersion(headerValue);
        }
        catch (Exception error)
        {
            // 头分类**不允许抛**：连"这是什么版本的"都读不出来，本身就是一种结论。
            // 捕获所有异常而不是只捕获 SessionFormatException，是因为上游写的是
            // `catch (error: unknown)`——一份坏 JSON 在不该炸的地方炸出来，会让
            // "打开旧会话"变成一次应用崩溃。
            return SessionFormatHeaderReadResult.Malformed(Optional<long>.Unset, CurrentVersion, error.Message);
        }

        if (storedVersion > CurrentVersion)
        {
            return SessionFormatHeaderReadResult.Unsupported(
                storedVersion,
                CurrentVersion,
                $"stored Session uses newer format v{storedVersion}; this build writes v{CurrentVersion}");
        }

        if (!_codecs.TryGetValue(storedVersion, out var codec))
        {
            // 构造期已经证明每个受支持的版本都恰好有一个 codec；这里只是把
            // "万一" 变成一条结论而不是空引用。
            return SessionFormatHeaderReadResult.Unsupported(
                storedVersion,
                CurrentVersion,
                $"this build has no Session format codec for v{storedVersion}");
        }

        try
        {
            var decoded = SessionFormatHeader.Snapshot(codec.DecodeHeader(headerValue), $"format v{storedVersion} header");
            var header = _chain.MigrateHeader(decoded);
            return SessionFormatHeaderReadResult.Readable(
                storedVersion == CurrentVersion
                    ? SessionFormatHeaderStatus.Current
                    : SessionFormatHeaderStatus.MigrationRequired,
                storedVersion,
                CurrentVersion,
                header);
        }
        catch (SessionFormatUnsupportedMigrationException error)
        {
            return SessionFormatHeaderReadResult.Unsupported(storedVersion, CurrentVersion, error.Message);
        }
        catch (Exception error)
        {
            return SessionFormatHeaderReadResult.Malformed(Optional<long>.Of(storedVersion), CurrentVersion, error.Message);
        }
    }

    /// <inheritdoc />
    public ISessionFormatRestore CreateRestore(SessionJsonValue headerValue, SessionFormatRestoreOptions options)
    {
        ArgumentNullException.ThrowIfNull(headerValue);
        ArgumentNullException.ThrowIfNull(options);

        var (storedVersion, codec) = ArtifactCodec(headerValue);
        var decoder = codec.CreateDecoder(headerValue, options.Recovery);
        var sourceCut = decoder.HeaderInheritedEventCount;
        if (storedVersion == CurrentVersion)
        {
            return new CurrentSessionFormatRestore(
                decoder,
                sourceCut,
                options.Validation == SessionFormatValidation.Current
                    ? _options.RestoreCurrent
                    : IdentityArtifact,
                CurrentVersion);
        }

        var collector = new SessionFormatEventCollector();
        var migration = _chain.CreateStream(decoder.Header, sourceCut, collector);
        return new MigratingSessionFormatRestore(
            decoder,
            sourceCut,
            migration,
            collector,
            options.Validation == SessionFormatValidation.Current
                ? _options.RestoreCurrent
                : _options.RestoreTransformedCurrent,
            options.Validation,
            storedVersion,
            CurrentVersion);
    }

    /// <inheritdoc />
    public SessionJsonObject EncodeCurrentHeader(SessionFormatHeader header, long inheritedEventCount)
    {
        ArgumentNullException.ThrowIfNull(header);

        if (SessionFormatJson.InspectVersion(header) != CurrentVersion)
        {
            throw new SessionFormatException($"encodeCurrent requires Session format v{CurrentVersion}");
        }

        var encoded = _options.CurrentEncoder.EncodeHeader(header, inheritedEventCount);
        if (SessionFormatJson.InspectVersion(encoded) != CurrentVersion)
        {
            throw new SessionFormatException("current Session codec returned a non-current header");
        }

        return encoded;
    }

    /// <inheritdoc />
    public SessionJsonObject EncodeCurrentEvent(SessionFormatEvent @event)
    {
        ArgumentNullException.ThrowIfNull(@event);
        return _options.CurrentEncoder.EncodeEvent(@event);
    }

    private (long StoredVersion, ISessionFormatCodec Codec) ArtifactCodec(SessionJsonValue headerValue)
    {
        var storedVersion = SessionFormatJson.InspectVersion(headerValue);
        if (storedVersion > CurrentVersion)
        {
            throw new SessionFormatUnsupportedMigrationException(
                $"stored Session uses newer format v{storedVersion}; this build writes v{CurrentVersion}");
        }

        if (!_codecs.TryGetValue(storedVersion, out var codec))
        {
            throw new SessionFormatUnsupportedMigrationException(
                $"this build has no Session format codec for v{storedVersion}");
        }

        return (storedVersion, codec);
    }

    private static SessionFormatArtifact IdentityArtifact(SessionFormatArtifact artifact) => artifact;

    private static SessionFormatArtifact RestoreCurrentVersion(SessionFormatArtifact artifact, long currentVersion)
    {
        if (artifact.Header.Version != currentVersion)
        {
            throw new SessionFormatException(
                $"current Session restorer returned v{artifact.Header.Version}; expected v{currentVersion}");
        }

        return artifact;
    }

    private static long FinishDecoder(
        ISessionFormatArtifactDecoder decoder,
        ISessionFormatMigrationContext context,
        Optional<long> sourceInheritedEventCount)
    {
        var inheritedEventCount = decoder.Finish(context);
        if (sourceInheritedEventCount.HasValue && inheritedEventCount != sourceInheritedEventCount.Value)
        {
            throw new SessionFormatException("streaming decoder changed its predeclared inherited cut");
        }

        return inheritedEventCount;
    }

    /// <summary>当前格式的还原：不迁移，只收事件。</summary>
    private sealed class CurrentSessionFormatRestore : ISessionFormatRestore
    {
        private readonly ISessionFormatArtifactDecoder _decoder;
        private readonly Optional<long> _sourceInheritedEventCount;
        private readonly Func<SessionFormatArtifact, SessionFormatArtifact> _restoreArtifact;
        private readonly long _currentVersion;
        private readonly SessionFormatEventCollector _collector = new();

        internal CurrentSessionFormatRestore(
            ISessionFormatArtifactDecoder decoder,
            Optional<long> sourceInheritedEventCount,
            Func<SessionFormatArtifact, SessionFormatArtifact> restoreArtifact,
            long currentVersion)
        {
            _decoder = decoder;
            _sourceInheritedEventCount = sourceInheritedEventCount;
            _restoreArtifact = restoreArtifact;
            _currentVersion = currentVersion;
            Header = decoder.Header;
        }

        public SessionFormatHeader Header { get; }

        public void DecodeRow(SessionJsonValue rowValue) => _decoder.DecodeRow(rowValue, _collector);

        public SessionFormatArtifact Finish()
        {
            var inheritedEventCount = FinishDecoder(_decoder, _collector, _sourceInheritedEventCount);
            return RestoreCurrentVersion(
                _restoreArtifact(new SessionFormatArtifact(Header, inheritedEventCount, _collector.Values)),
                _currentVersion);
        }
    }

    /// <summary>需要迁移的还原：解码 → 链 → 已发布校验。</summary>
    private sealed class MigratingSessionFormatRestore : ISessionFormatRestore, ISessionFormatMigrationContext
    {
        private readonly ISessionFormatArtifactDecoder _decoder;
        private readonly Optional<long> _sourceInheritedEventCount;
        private readonly ISessionFormatMigrationStream _migration;
        private readonly SessionFormatEventCollector _collector;
        private readonly Func<SessionFormatArtifact, SessionFormatArtifact> _restoreArtifact;
        private readonly SessionFormatValidation _validation;
        private readonly long _sourceVersion;
        private readonly long _currentVersion;

        internal MigratingSessionFormatRestore(
            ISessionFormatArtifactDecoder decoder,
            Optional<long> sourceInheritedEventCount,
            ISessionFormatMigrationStream migration,
            SessionFormatEventCollector collector,
            Func<SessionFormatArtifact, SessionFormatArtifact> restoreArtifact,
            SessionFormatValidation validation,
            long sourceVersion,
            long currentVersion)
        {
            _decoder = decoder;
            _sourceInheritedEventCount = sourceInheritedEventCount;
            _migration = migration;
            _collector = collector;
            _restoreArtifact = restoreArtifact;
            _validation = validation;
            _sourceVersion = sourceVersion;
            _currentVersion = currentVersion;
            Header = migration.Header;
        }

        public SessionFormatHeader Header { get; }

        public void DecodeRow(SessionJsonValue rowValue) => _decoder.DecodeRow(rowValue, this);

        public void EmitEvent(SessionFormatEvent @event) => _migration.EmitEvent(@event);

        public void EmitRun(ISessionFormatEventRun run) => _migration.EmitRun(run);

        public SessionFormatArtifact Finish()
        {
            FinishDecoder(_decoder, this, _sourceInheritedEventCount);
            var artifact = new SessionFormatArtifact(Header, _migration.Finish(), _collector.Values);

            SessionFormatArtifact restored;
            try
            {
                restored = _restoreArtifact(artifact);
            }
            catch (Exception error)
            {
                // 迁移产物的校验失败一律是"这份历史数据读不动"，
                // 除非调用方明确要按当前格式校验（那就照原样抛，让程序员看见）。
                if (_validation == SessionFormatValidation.Current
                    || error is SessionFormatUnsupportedMigrationException)
                {
                    throw;
                }

                throw new SessionFormatUnsupportedMigrationException(
                    $"Session migration from v{_sourceVersion} to v{_currentVersion} refuses the transformed artifact: {error.Message}",
                    error);
            }

            return RestoreCurrentVersion(restored, _currentVersion);
        }
    }
}
