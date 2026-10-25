namespace Dsh.Session.Format.Tests;

using Dsh.Cosmokit;

/// <summary>编解码目录：头分类、单遍重建、写出、以及"装配期就该炸"的三条声明校验。</summary>
/// <remarks>
/// <para>
/// 判据是上游 <c>catalog.spec.ts</c>（368 行，10 条）。逐条对得上，只有一处换了写法：
/// 上游那条"还原器交回一个 <c>{version: 1}</c> 之外什么都没有的头"，本仓造不出——
/// <see cref="SessionFormatHeader"/> 的构造函数就要求 <c>id</c>/<c>createdAt</c>/<c>isSeeded</c>
/// 齐备（`C125`）。
/// </para>
/// <para>
/// 替身里 <c>decodeRow</c> 直接把行当成事件交付，这是上游 mock codec 的做法：
/// 物理行的解析规则归各个 codec，这里被测的是**目录把谁交给谁**。
/// </para>
/// </remarks>
public sealed class SessionFormatCatalogTests
{
    private static readonly SessionFormatEvent TurnStart = FormatFixtures.Event();

    private static SessionFormatHeader OldHeader => FormatFixtures.Header(0, "old");

    private static SessionFormatHeader CurrentHeader => FormatFixtures.Header(1, "old");

    private static ISessionFormatCatalog Catalog(
        ISessionFormatMigration? migration = null,
        long restoreVersion = 1,
        ISessionFormatCodec? sourceCodec = null,
        ISessionFormatCurrentEncoder? currentEncoder = null,
        Func<SessionFormatHeader, SessionFormatHeader>? restoreCurrentHeader = null)
    {
        var currentCodec = new StubCodec(1);
        return SessionFormatCatalog.Create(new SessionFormatCatalogOptions(
            CurrentVersion: 1,
            Codecs: [sourceCodec ?? new StubCodec(0), currentCodec],
            Migrations: [migration ?? FormatFixtures.Migration()],
            RestoreCurrentHeader: restoreCurrentHeader ?? (header => header),
            RestoreCurrent: artifact => artifact with { Header = artifact.Header.WithVersion(restoreVersion) },
            RestoreTransformedCurrent: artifact => artifact with { Header = artifact.Header.WithVersion(restoreVersion) },
            CurrentEncoder: currentEncoder ?? currentCodec));
    }

    private static SessionFormatCatalogOptions Options(
        IReadOnlyList<ISessionFormatCodec> codecs,
        Func<SessionFormatArtifact, SessionFormatArtifact>? restoreCurrent = null,
        Func<SessionFormatArtifact, SessionFormatArtifact>? restoreTransformed = null) =>
        new(
            CurrentVersion: 1,
            Codecs: codecs,
            Migrations: [FormatFixtures.Migration()],
            RestoreCurrentHeader: header => header,
            RestoreCurrent: restoreCurrent ?? (artifact => artifact),
            RestoreTransformedCurrent: restoreTransformed ?? (artifact => artifact),
            CurrentEncoder: new StubCodec(1));

    [Fact]
    public void ClassifiesHeadersAndRestoresRowsThroughTheCompiledChain()
    {
        var migration = FormatFixtures.Migration();
        var catalog = Catalog(migration);

        var migrated = catalog.ReadHeader(OldHeader);
        Assert.Equal(SessionFormatHeaderStatus.MigrationRequired, migrated.Status);
        Assert.Equal(0, migrated.StoredVersion.Value);
        Assert.Equal(1, migrated.TargetVersion);
        Assert.Equal(CurrentHeader, migrated.Header);

        var newer = catalog.ReadHeader(FormatFixtures.Object(("version", 2)));
        Assert.Equal(SessionFormatHeaderStatus.Unsupported, newer.Status);
        Assert.Equal(2, newer.StoredVersion.Value);
        Assert.Equal(1, newer.TargetVersion);

        var current = catalog.ReadHeader(CurrentHeader);
        Assert.Equal(SessionFormatHeaderStatus.Current, current.Status);
        Assert.Equal(1, current.StoredVersion.Value);
        Assert.Equal(CurrentHeader, current.Header);

        var broken = catalog.ReadHeader(FormatFixtures.Object(("version", "broken")));
        Assert.Equal(SessionFormatHeaderStatus.Malformed, broken.Status);
        Assert.Equal(1, broken.TargetVersion);
        Assert.False(broken.StoredVersion.HasValue);

        var restore = catalog.CreateRestore(OldHeader, SessionFormatRestoreOptions.Strict);
        restore.DecodeRow(TurnStart);
        var artifact = restore.Finish();

        Assert.Equal(CurrentHeader, artifact.Header);
        Assert.Equal(0, artifact.InheritedEventCount);
        Assert.Same(TurnStart, Assert.Single(artifact.Events));
        Assert.Equal(1, migration.StageFactoryCalls);
    }

    [Fact]
    public void RestoresCurrentRowsWithoutAMigrationAndEncodesOneRecordAtATime()
    {
        var catalog = Catalog();
        var restore = catalog.CreateRestore(CurrentHeader, SessionFormatRestoreOptions.Strict);
        restore.DecodeRow(TurnStart);
        var artifact = restore.Finish();

        Assert.Equal(CurrentHeader, artifact.Header);
        Assert.Equal(0, artifact.InheritedEventCount);
        Assert.Same(TurnStart, Assert.Single(artifact.Events));

        Assert.Equal(CurrentHeader, catalog.EncodeCurrentHeader(CurrentHeader, 0));
        Assert.Same(TurnStart, catalog.EncodeCurrentEvent(TurnStart));
        Assert.Contains(
            "requires Session format v1",
            Assert.Throws<SessionFormatException>(() => catalog.EncodeCurrentHeader(OldHeader, 0)).Message,
            StringComparison.Ordinal);

        // 当前格式 + `transformed` 校验：连后置还原都不做（它已经是当前形状了）。
        var physicalOnly = catalog.CreateRestore(
            CurrentHeader,
            new SessionFormatRestoreOptions(SessionFormatRecovery.Strict, SessionFormatValidation.Transformed));
        physicalOnly.DecodeRow(TurnStart);
        var physical = physicalOnly.Finish();
        Assert.Equal(CurrentHeader, physical.Header);
        Assert.Equal(0, physical.InheritedEventCount);
        Assert.Same(TurnStart, Assert.Single(physical.Events));

        // 需要迁移 + `transformed` 校验：走的是"已发布的那一版校验"。
        var transformed = catalog.CreateRestore(
            OldHeader,
            new SessionFormatRestoreOptions(SessionFormatRecovery.Strict, SessionFormatValidation.Transformed));
        transformed.DecodeRow(TurnStart);
        var migratedArtifact = transformed.Finish();
        Assert.Equal(CurrentHeader, migratedArtifact.Header);
        Assert.Same(TurnStart, Assert.Single(migratedArtifact.Events));
    }

    [Fact]
    public void ClassifiesMigratedTargetValidationFailuresAsUnsupported()
    {
        // 上游把"Error"与"非 Error 的抛出物"两路都测了一遍；C# 只能抛 Exception，
        // 于是这里换成"格式异常"与"随便什么异常"两种，验的还是同一件事：
        // 迁移产物的校验失败必须被提成 Unsupported，且原始错误留在 InnerException。
        AssertWrapped(new InvalidOperationException("target artifact is incompatible"));
        AssertWrapped(new Exception("non-Error target artifact refusal"));

        static void AssertWrapped(Exception targetFailure)
        {
            var catalog = SessionFormatCatalog.Create(Options(
                [new StubCodec(0), new StubCodec(1)],
                restoreTransformed: _ => throw targetFailure));
            var restore = catalog.CreateRestore(
                OldHeader,
                new SessionFormatRestoreOptions(SessionFormatRecovery.Strict, SessionFormatValidation.Transformed));
            restore.DecodeRow(TurnStart);

            var refusal = Assert.Throws<SessionFormatUnsupportedMigrationException>(() => restore.Finish());
            Assert.Same(targetFailure, refusal.InnerException);
        }
    }

    [Fact]
    public void PreservesCurrentValidationFailuresAndExplicitMigrationRefusals()
    {
        var currentFailure = new InvalidOperationException("installed current validation failed");
        var current = SessionFormatCatalog.Create(Options(
            [new StubCodec(0), new StubCodec(1)],
            restoreCurrent: _ => throw currentFailure))
            .CreateRestore(OldHeader, SessionFormatRestoreOptions.Strict);
        Assert.Same(currentFailure, Assert.Throws<InvalidOperationException>(() => current.Finish()));

        var explicitRefusal = new SessionFormatUnsupportedMigrationException("explicit target refusal");
        var transformed = SessionFormatCatalog.Create(Options(
            [new StubCodec(0), new StubCodec(1)],
            restoreTransformed: _ => throw explicitRefusal))
            .CreateRestore(
                OldHeader,
                new SessionFormatRestoreOptions(SessionFormatRecovery.Strict, SessionFormatValidation.Transformed));
        Assert.Same(explicitRefusal, Assert.Throws<SessionFormatUnsupportedMigrationException>(() => transformed.Finish()));
    }

    [Fact]
    public void RejectsACurrentEncoderThatReturnsANonCurrentHeader()
    {
        var badEncoder = new StubCodec(1) { HeaderEncoder = (header, _) => header.WithVersion(0) };
        var catalog = Catalog(currentEncoder: badEncoder);

        Assert.Contains(
            "non-current header",
            Assert.Throws<SessionFormatException>(() => catalog.EncodeCurrentHeader(CurrentHeader, 0)).Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public void RejectsDuplicateMissingAndFutureCodecDeclarations()
    {
        Assert.Contains(
            "codec v0 is duplicated",
            Assert.Throws<SessionFormatException>(
                () => SessionFormatCatalog.Create(Options([new StubCodec(0), new StubCodec(0), new StubCodec(1)]))).Message,
            StringComparison.Ordinal);

        Assert.Contains(
            "codec v1 is missing",
            Assert.Throws<SessionFormatException>(
                () => SessionFormatCatalog.Create(Options([new StubCodec(0)]))).Message,
            StringComparison.Ordinal);

        Assert.Contains(
            "codec v2 is newer",
            Assert.Throws<SessionFormatException>(
                () => SessionFormatCatalog.Create(Options([new StubCodec(0), new StubCodec(1), new StubCodec(2)]))).Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public void PreservesUnsupportedHeaderAndMigrationFailures()
    {
        var refusing = new StubCodec(0)
        {
            HeaderDecoder = _ => throw new InvalidOperationException("bad header"),
            DecoderFactory = (_, _) => throw new InvalidOperationException("bad body"),
        };
        var catalog = Catalog(sourceCodec: refusing);

        var malformed = catalog.ReadHeader(OldHeader);
        Assert.Equal(SessionFormatHeaderStatus.Malformed, malformed.Status);
        Assert.StartsWith("bad header", malformed.Reason ?? string.Empty, StringComparison.Ordinal);

        Assert.Contains(
            "bad body",
            Assert.Throws<InvalidOperationException>(
                () => catalog.CreateRestore(OldHeader, SessionFormatRestoreOptions.Strict)).Message,
            StringComparison.Ordinal);

        Assert.Contains(
            "newer",
            Assert.Throws<SessionFormatUnsupportedMigrationException>(
                () => catalog.CreateRestore(
                    FormatFixtures.Object(("version", 2)),
                    SessionFormatRestoreOptions.Strict)).Message,
            StringComparison.Ordinal);

        // 上游这里抛一个字符串（不是 Error），本仓用非 SessionFormatException 的异常代替：
        // 两者都验证"分类不抛、只记原因"。
        var nonFormat = Catalog(sourceCodec: new StubCodec(0)
        {
            HeaderDecoder = _ => throw new Exception("non-Error header failure"),
        }).ReadHeader(OldHeader);
        Assert.Equal(SessionFormatHeaderStatus.Malformed, nonFormat.Status);
        Assert.Equal("non-Error header failure", nonFormat.Reason);
    }

    [Fact]
    public void ClassifiesMigratedHeaderRefusalsAsUnsupportedAndCurrentCorruptionAsMalformed()
    {
        var unsupported = Catalog(FormatFixtures.Migration() with
        {
            TargetValidator = _ => throw new InvalidOperationException("target header lacks marker"),
        }).ReadHeader(OldHeader);
        Assert.Equal(SessionFormatHeaderStatus.Unsupported, unsupported.Status);
        Assert.Contains("target header lacks marker", unsupported.Reason ?? string.Empty, StringComparison.Ordinal);

        var malformed = Catalog(restoreCurrentHeader: _ => throw new InvalidOperationException("current header is corrupt"))
            .ReadHeader(CurrentHeader);
        Assert.Equal(SessionFormatHeaderStatus.Malformed, malformed.Status);
        Assert.Equal("current header is corrupt", malformed.Reason);
    }

    [Fact]
    public void EnforcesDecoderStageAndRestorerLifecycleResults()
    {
        var changedCut = Catalog(
            FormatFixtures.Migration() with
            {
                StageFactory = _ => new StubStage
                {
                    HeaderInheritedEventCount = Optional<long>.Of(1),
                    OnFinish = _ => 0,
                },
            },
            sourceCodec: new StubCodec(0, inheritedEventCount: 1))
            .CreateRestore(FormatFixtures.Header(0, "old"), SessionFormatRestoreOptions.Strict);
        Assert.Contains(
            "changed its predeclared inherited cut",
            Assert.Throws<SessionFormatException>(() => changedCut.Finish()).Message,
            StringComparison.Ordinal);

        // 阶段在 Finish 里补发的事件照样进产物：尾部项不是"忘了交付"。
        var trailing = Catalog(
            FormatFixtures.Migration() with
            {
                StageFactory = _ => new StubStage
                {
                    HeaderInheritedEventCount = Optional<long>.Of(0),
                    OnFinish = context =>
                    {
                        context.EmitEvent(TurnStart);
                        return 0;
                    },
                },
            })
            .CreateRestore(OldHeader, SessionFormatRestoreOptions.Strict);
        Assert.Same(TurnStart, Assert.Single(trailing.Finish().Events));

        var wrongVersion = Catalog(restoreVersion: 0)
            .CreateRestore(OldHeader, SessionFormatRestoreOptions.Strict);
        Assert.Contains(
            "returned v0",
            Assert.Throws<SessionFormatException>(() => wrongVersion.Finish()).Message,
            StringComparison.Ordinal);

        var changedDecoder = Catalog(sourceCodec: new StubCodec(0, inheritedEventCount: 0) { FinishOverride = 1 })
            .CreateRestore(OldHeader, SessionFormatRestoreOptions.Strict);
        Assert.Contains(
            "decoder changed its predeclared inherited cut",
            Assert.Throws<SessionFormatException>(() => changedDecoder.Finish()).Message,
            StringComparison.Ordinal);

        // 解码器不声明切点：要等文件末尾才算出来，于是"声明与结果不一致"这条检查不适用。
        var deferred = Catalog(sourceCodec: new StubCodec(0, inheritedEventCount: 0) { DeclaresCut = false })
            .CreateRestore(OldHeader, SessionFormatRestoreOptions.Strict);
        Assert.Equal(0, deferred.Finish().InheritedEventCount);
    }

    [Fact]
    public void ExpandsAnUnhandledCompactRunWithoutAnIntermediateArray()
    {
        var catalog = Catalog(sourceCodec: new StubCodec(0) { Run = new StubRun("test-run", TurnStart) });
        var restore = catalog.CreateRestore(OldHeader, SessionFormatRestoreOptions.Strict);
        restore.DecodeRow(FormatFixtures.Object(("ignored", true)));

        Assert.Same(TurnStart, Assert.Single(restore.Finish().Events));
    }
}
