namespace Dsh.Session.Format;

using Dsh.Cosmokit;

/// <summary>相邻迁移边的声明校验，以及整条链的编译（上游 <c>chain.ts</c>）。</summary>
public static class SessionFormatChain
{
    /// <summary>校验一份相邻边声明，并原样交回。</summary>
    /// <param name="migration">声明。</param>
    /// <returns>同一个声明。</returns>
    /// <exception cref="SessionFormatException">
    /// 名字为空、版本号非法，或目标版本不是源版本加一。
    /// </exception>
    /// <remarks>
    /// <b>上游在这里多做了一次 <c>Object.freeze({...migration})</c>。</b> 那一步在 JS 里
    /// 既复制又冻结；本仓交回同一个实例，于是"声明在编译之后被别人改掉"这件事
    /// 挡不住——但那需要调用方拿着自己的对象中途改属性，而 C# 里一个
    /// <see cref="ISessionFormatMigration"/> 实现通常本来就是不可变的。
    /// 代价只落在写错的人身上，不值得为此包一层转发。
    /// </remarks>
    public static ISessionFormatMigration Define(ISessionFormatMigration migration)
    {
        ArgumentNullException.ThrowIfNull(migration);
        if (string.IsNullOrEmpty(migration.Name))
        {
            throw new SessionFormatException("Session migration name must be a non-empty string");
        }

        var from = SessionFormatJson.Version(SessionJsonNumber.Of(migration.FromVersion), $"{migration.Name} fromVersion");
        var to = SessionFormatJson.Version(SessionJsonNumber.Of(migration.ToVersion), $"{migration.Name} toVersion");
        if (to != from + 1)
        {
            throw new SessionFormatException($"{migration.Name} must declare adjacent v{from}->v{from + 1}");
        }

        return migration;
    }

    /// <summary>编译一条唯一、完整的相邻迁移链。</summary>
    /// <param name="options">当前版本、相邻声明与当前格式的还原器。</param>
    /// <returns>不可变的规划器与流式编译器。</returns>
    /// <exception cref="SessionFormatException">版本号非法、声明重复，或有边不指向当前版本。</exception>
    /// <exception cref="SessionFormatUnsupportedMigrationException">缺某一段相邻边。</exception>
    public static ISessionFormatChain Create(SessionFormatChainOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return new CompiledSessionFormatChain(options);
    }
}

/// <summary>编译好的链。</summary>
/// <remarks>
/// 构造期就把"v0 到当前版本每一段都在"这件事查完。这条判断放在构造期而不是
/// 读取期，是因为它关于**这个构建**，与任何一份日志无关：缺边意味着这份构建
/// 根本读不了旧日志，应该在装配阶段就炸，而不是等第一个用户打开旧会话。
/// </remarks>
internal sealed class CompiledSessionFormatChain : ISessionFormatChain
{
    private readonly ISessionFormatMigration[] _migrations;
    private readonly Func<SessionFormatHeader, SessionFormatHeader> _restoreCurrentHeader;

    internal CompiledSessionFormatChain(SessionFormatChainOptions options)
    {
        ArgumentNullException.ThrowIfNull(options.RestoreCurrentHeader);
        ArgumentNullException.ThrowIfNull(options.Migrations);

        CurrentVersion = SessionFormatJson.Count(
            SessionJsonNumber.Of(options.CurrentVersion),
            "current Session format version");
        _restoreCurrentHeader = options.RestoreCurrentHeader;

        var byFrom = new Dictionary<long, ISessionFormatMigration>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        var order = new List<long>();
        foreach (var candidate in options.Migrations)
        {
            var migration = SessionFormatChain.Define(candidate);
            if (byFrom.ContainsKey(migration.FromVersion))
            {
                throw new SessionFormatException(
                    $"Session migration v{migration.FromVersion}->v{migration.ToVersion} is duplicated");
            }

            if (!names.Add(migration.Name))
            {
                throw new SessionFormatException($"Session migration name \"{migration.Name}\" is duplicated");
            }

            byFrom[migration.FromVersion] = migration;
            order.Add(migration.FromVersion);
        }

        var ordered = new List<ISessionFormatMigration>();
        for (var version = 0L; version < CurrentVersion; version++)
        {
            if (!byFrom.TryGetValue(version, out var migration))
            {
                throw new SessionFormatUnsupportedMigrationException(
                    $"Session migration v{version}->v{version + 1} is missing");
            }

            ordered.Add(migration);
        }

        if (byFrom.Count != ordered.Count)
        {
            var invalid = order.First(version => version >= CurrentVersion);
            throw new SessionFormatException(
                $"Session migration from v{invalid} does not lead to current v{CurrentVersion}");
        }

        _migrations = [.. ordered];
    }

    /// <inheritdoc />
    public long CurrentVersion { get; }

    /// <inheritdoc />
    public ISessionFormatMigrationStream CreateStream(
        SessionFormatHeader sourceHeader,
        Optional<long> sourceCut,
        ISessionFormatMigrationContext output)
    {
        ArgumentNullException.ThrowIfNull(sourceHeader);
        ArgumentNullException.ThrowIfNull(output);

        var validatedSourceCut = sourceCut.HasValue
            ? Optional<long>.Of(SessionFormatJson.Count(SessionJsonNumber.Of(sourceCut.Value), "Session inherited event count"))
            : Optional<long>.Unset;

        var header = sourceHeader;
        var inheritedEventCount = validatedSourceCut;
        var stages = new List<CompiledMigrationStage>();
        var plan = Plan(header.Version);
        for (var index = 0; index < plan.Length; index++)
        {
            var migration = plan[index];
            var targetHeader = AdvanceHeader(migration, header);
            ISessionFormatMigrationStage stage;
            try
            {
                stage = migration.CreateStage(new SessionFormatMigrationStageInput(
                    header,
                    targetHeader,
                    inheritedEventCount,
                    index == 0 ? SessionFormatSourceKind.Decoded : SessionFormatSourceKind.Transformed));
            }
            catch (Exception error)
            {
                throw UnsupportedRefusal(migration, error);
            }

            header = targetHeader;
            stages.Add(new CompiledMigrationStage(migration, stage));

            // 每一条边声明的目标切点就是下一条边的源切点。声明了就必须守住——
            // 那一段承诺在 Finish 里核对（见 ChainedMigrationContext.Finish）。
            inheritedEventCount = stage.HeaderInheritedEventCount;
        }

        return new CompiledSessionFormatMigrationStream(header, validatedSourceCut, stages, output);
    }

    /// <inheritdoc />
    public SessionFormatHeader MigrateHeader(SessionFormatHeader source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var current = source;
        foreach (var migration in Plan(current.Version))
        {
            current = AdvanceHeader(migration, current);
        }

        current = _restoreCurrentHeader(current);
        ArgumentNullException.ThrowIfNull(current);
        if (current.Version != CurrentVersion)
        {
            throw new SessionFormatException(
                $"current Session header restorer returned v{current.Version}; expected v{CurrentVersion}");
        }

        return current;
    }

    private ISessionFormatMigration[] Plan(long fromVersion)
    {
        var from = SessionFormatJson.Count(SessionJsonNumber.Of(fromVersion), "stored Session format version");
        if (from > CurrentVersion)
        {
            throw new SessionFormatUnsupportedMigrationException(
                $"stored Session uses newer format v{from}; this build writes v{CurrentVersion}");
        }

        return _migrations[(int)from..];
    }

    private SessionFormatHeader AdvanceHeader(ISessionFormatMigration migration, SessionFormatHeader source)
    {
        SessionFormatHeader target;
        try
        {
            target = migration.MigrateHeader(source);
            ArgumentNullException.ThrowIfNull(target);
        }
        catch (Exception error)
        {
            throw UnsupportedRefusal(migration, error, "Session header");
        }

        // 版本核对**在 catch 外面**：它是"这条边没遵守自己的声明"，
        // 属于编程错误，不该被当成"读不懂这份日志"。
        if (target.Version != migration.ToVersion)
        {
            throw new SessionFormatException(
                $"{migration.Name} header returned v{target.Version}; expected v{migration.ToVersion}");
        }

        try
        {
            migration.ValidateTargetHeader(target);
        }
        catch (Exception error)
        {
            throw UnsupportedRefusal(migration, error, "Session header");
        }

        return target;
    }

    private static SessionFormatUnsupportedMigrationException UnsupportedRefusal(
        ISessionFormatMigration migration,
        Exception error,
        string subject = "Session")
    {
        if (error is SessionFormatUnsupportedMigrationException refusal)
        {
            return refusal;
        }

        return new SessionFormatUnsupportedMigrationException(
            $"{migration.Name} refuses this format v{migration.FromVersion} {subject}: {error.Message}",
            error);
    }
}

/// <summary>一条边与它的阶段。</summary>
/// <param name="Migration">声明。</param>
/// <param name="Stage">正文阶段。</param>
internal sealed record CompiledMigrationStage(
    ISessionFormatMigration Migration,
    ISessionFormatMigrationStage Stage);

/// <summary>把一段阶段包成"下游的输入通道"。</summary>
/// <remarks>
/// 每一段只做一件事：把异常提成"这条边读不懂"。于是"是第几条边拒的"这件事
/// 在消息里永远清楚——链一长，不这么做的症状是"某处抛了个 NullReference"。
/// </remarks>
internal sealed class ChainedMigrationContext : ISessionFormatMigrationContext
{
    private readonly CompiledMigrationStage _entry;
    private readonly ISessionFormatMigrationContext _output;

    internal ChainedMigrationContext(CompiledMigrationStage entry, ISessionFormatMigrationContext output)
    {
        _entry = entry;
        _output = output;
    }

    /// <inheritdoc />
    public void EmitEvent(SessionFormatEvent @event)
    {
        try
        {
            _entry.Stage.TransformEvent(@event, _output);
        }
        catch (Exception error)
        {
            throw Unsupported(_entry, error);
        }
    }

    /// <inheritdoc />
    public void EmitRun(ISessionFormatEventRun run)
    {
        try
        {
            _entry.Stage.TransformRun(run, _output);
        }
        catch (Exception error)
        {
            throw Unsupported(_entry, error);
        }
    }

    internal long Finish()
    {
        long targetCut;
        try
        {
            targetCut = _entry.Stage.Finish(_output);
        }
        catch (Exception error)
        {
            throw Unsupported(_entry, error);
        }

        if (_entry.Stage.HeaderInheritedEventCount.HasValue
            && _entry.Stage.HeaderInheritedEventCount.Value != targetCut)
        {
            throw new SessionFormatException(
                $"{_entry.Migration.Name} changed its predeclared inherited cut");
        }

        return targetCut;
    }

    private static Exception Unsupported(CompiledMigrationStage entry, Exception error) =>
        error is SessionFormatUnsupportedMigrationException
            ? error
            : new SessionFormatUnsupportedMigrationException(
                $"{entry.Migration.Name} refuses this format v{entry.Migration.FromVersion} Session: {error.Message}",
                error);
}

/// <summary>拼好的流：入口在最上游那一段。</summary>
internal sealed class CompiledSessionFormatMigrationStream : ISessionFormatMigrationStream
{
    private readonly Optional<long> _sourceInheritedEventCount;
    private readonly ChainedMigrationContext[] _stages;
    private readonly ISessionFormatMigrationContext _input;

    internal CompiledSessionFormatMigrationStream(
        SessionFormatHeader header,
        Optional<long> sourceInheritedEventCount,
        IReadOnlyList<CompiledMigrationStage> entries,
        ISessionFormatMigrationContext output)
    {
        Header = header;
        _sourceInheritedEventCount = sourceInheritedEventCount;

        // 从最下游往上包：最后一条边的输出是调用方的通道，第一条边的输入才是本流的入口。
        var stages = new ChainedMigrationContext[entries.Count];
        var downstream = output;
        for (var index = entries.Count - 1; index >= 0; index--)
        {
            var context = new ChainedMigrationContext(entries[index], downstream);
            stages[index] = context;
            downstream = context;
        }

        _stages = stages;
        _input = downstream;
    }

    /// <inheritdoc />
    public SessionFormatHeader Header { get; }

    /// <inheritdoc />
    public void EmitEvent(SessionFormatEvent @event) => _input.EmitEvent(@event);

    /// <inheritdoc />
    public void EmitRun(ISessionFormatEventRun run) => _input.EmitRun(run);

    /// <inheritdoc />
    /// <remarks>
    /// <b>按从上游到下游的顺序收尾。</b> 每一段的 <c>Finish</c> 会把尾部项交付给
    /// **下一段**，所以顺序反了就会出现"下一条边已经收完尾，又收到一批项"。
    /// 返回的是最后一段给出的切点：中间那些返回值只用来推进链条。
    /// </remarks>
    public long Finish()
    {
        var inheritedEventCount = _sourceInheritedEventCount;
        foreach (var stage in _stages)
        {
            inheritedEventCount = Optional<long>.Of(stage.Finish());
        }

        if (!inheritedEventCount.HasValue)
        {
            throw new SessionFormatException(
                "finished Session inherited event count must be a non-negative safe integer");
        }

        return SessionFormatJson.Count(
            SessionJsonNumber.Of(inheritedEventCount.Value),
            "finished Session inherited event count");
    }
}
