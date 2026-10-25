namespace Dsh.Session.Format.Tests;

using Dsh.Cosmokit;

/// <summary>迁移链的编译与组合。</summary>
/// <remarks>
/// <para>
/// 判据是上游 <c>chain.spec.ts</c>（302 行，8 条）。逐条对得上，只有两处换了写法：
/// </para>
/// <list type="number">
/// <item><description>
/// <b>"非 Error 的抛出物"</b>在本仓不存在（C# 只能抛 <see cref="Exception"/>），
/// 于是那一条改成"非 <see cref="SessionFormatException"/> 的异常也要被包成 Unsupported
/// 且消息里带上原文"——它测的是同一个动作：被迁移链吞掉的错误一律提成"读不懂"。
/// </description></item>
/// <item><description>
/// <b><c>version: -1</c> 的头造不出来</b>（<see cref="SessionFormatHeader"/> 构造期就拒），
/// 于是"负版本号"那条不可达，见 <c>C125</c>。
/// </description></item>
/// </list>
/// </remarks>
public sealed class SessionFormatChainTests
{
    private static readonly SessionFormatEvent TurnStart = FormatFixtures.Event();

    private sealed class Discard : ISessionFormatMigrationContext
    {
        public void EmitEvent(SessionFormatEvent @event)
        {
        }

        public void EmitRun(ISessionFormatEventRun run)
        {
        }
    }

    [Fact]
    public void CurrentInputBypassesAdjacentStages()
    {
        var migration = FormatFixtures.Migration();
        var chain = FormatFixtures.Chain(migration);
        var events = new SessionFormatEventCollector();
        var stream = chain.CreateStream(FormatFixtures.Header(1), Optional<long>.Of(0), events);

        stream.EmitEvent(TurnStart);

        Assert.Equal(FormatFixtures.Header(1), stream.Header);

        // 没有边可走时，切点原样返回；它仍然是"经过校验的非负安全整数"。
        Assert.Equal(0, stream.Finish());
        Assert.Same(TurnStart, Assert.Single(events.Values));

        // 当前输入不该建任何阶段——建了就是"对着自己的格式跑一遍迁移"。
        Assert.Equal(0, migration.StageFactoryCalls);
    }

    [Fact]
    public void OneAdjacentStageComposesItsHeaderConversion()
    {
        var chain = FormatFixtures.Chain();
        var events = new SessionFormatEventCollector();
        var stream = chain.CreateStream(FormatFixtures.Header(0), Optional<long>.Of(0), events);

        stream.EmitEvent(TurnStart);

        Assert.Equal(1, stream.Header.Version);
        Assert.Equal(0, stream.Finish());
        Assert.Same(TurnStart, Assert.Single(events.Values));
        Assert.Equal(1, chain.MigrateHeader(FormatFixtures.Header(0)).Version);
    }

    [Fact]
    public void RejectsInvalidDeclarationsAndIncompleteChainConstruction()
    {
        var bad = FormatFixtures.Migration(name: string.Empty);
        Assert.Contains("name", Assert.Throws<SessionFormatException>(
            () => SessionFormatChain.Define(bad)).Message, StringComparison.Ordinal);

        Assert.Contains("adjacent", Assert.Throws<SessionFormatException>(
            () => SessionFormatChain.Define(FormatFixtures.Migration(toVersion: 2))).Message, StringComparison.Ordinal);

        Assert.Contains("missing", Assert.Throws<SessionFormatUnsupportedMigrationException>(
            () => SessionFormatChain.Create(new SessionFormatChainOptions(1, [], header => header))).Message,
            StringComparison.Ordinal);

        var duplicated = FormatFixtures.Migration();
        Assert.Contains("duplicated", Assert.Throws<SessionFormatException>(
            () => SessionFormatChain.Create(new SessionFormatChainOptions(1, [duplicated, duplicated], header => header))).Message,
            StringComparison.Ordinal);

        Assert.Contains("duplicated", Assert.Throws<SessionFormatException>(
            () => SessionFormatChain.Create(new SessionFormatChainOptions(
                2,
                [duplicated, FormatFixtures.Migration(fromVersion: 1, toVersion: 2)],
                header => header))).Message,
            StringComparison.Ordinal);

        Assert.Contains("does not lead", Assert.Throws<SessionFormatException>(
            () => SessionFormatChain.Create(new SessionFormatChainOptions(
                1,
                [duplicated, FormatFixtures.Migration(name: "@test/v1-to-v2", fromVersion: 1, toVersion: 2)],
                header => header))).Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public void ComposesStagesWhoseInheritedCutIsDerivedFromTheBody()
    {
        // 第一条边**不**声明切点：它要从正文里数出来。于是第二条边拿到"还不知道"。
        var first = new StubMigration
        {
            StageFactory = _ => new StubStage { FinishCut = 0 },
        };
        var second = new StubMigration
        {
            Name = "@test/v1-to-v2",
            FromVersion = 1,
            ToVersion = 2,
        };

        var derived = SessionFormatChain.Create(new SessionFormatChainOptions(
            2,
            [first, second],
            header => header));
        Assert.Equal(0, derived.CreateStream(FormatFixtures.Header(0), Optional<long>.Of(0), new Discard()).Finish());

        var inputs = new List<SessionFormatMigrationStageInput>();
        var complete = SessionFormatChain.Create(new SessionFormatChainOptions(
            2,
            [
                first,
                new StubMigration
                {
                    Name = "@test/v1-to-v2",
                    FromVersion = 1,
                    ToVersion = 2,
                    StageFactory = input =>
                    {
                        inputs.Add(input);
                        return new StubStage { HeaderInheritedEventCount = Optional<long>.Of(0) };
                    },
                },
            ],
            header => header));
        var stream = complete.CreateStream(FormatFixtures.Header(0), Optional<long>.Of(0), new Discard());

        Assert.Equal(0, stream.Finish());
        var only = Assert.Single(inputs);
        Assert.Equal(SessionFormatSourceKind.Transformed, only.SourceKind);
        Assert.False(only.SourceInheritedEventCount.HasValue);
        Assert.Equal(1, only.SourceHeader.Version);
        Assert.Equal(2, only.TargetHeader.Version);
    }

    [Fact]
    public void RejectsNewerInputsAndWrongHeaderVersions()
    {
        var chain = FormatFixtures.Chain(new StubMigration { HeaderMigrator = header => header });
        var source = FormatFixtures.Header(0);

        Assert.Contains("newer", Assert.Throws<SessionFormatUnsupportedMigrationException>(
            () => chain.CreateStream(FormatFixtures.Header(2), Optional<long>.Of(0), new Discard())).Message,
            StringComparison.Ordinal);

        // `version: -1` 在本仓不可达：SessionFormatHeader 的构造函数就拒了负版本（`C125`）。
        Assert.Contains("header returned v0", Assert.Throws<SessionFormatException>(
            () => chain.CreateStream(source, Optional<long>.Of(0), new Discard())).Message,
            StringComparison.Ordinal);
        Assert.Contains("header returned v0", Assert.Throws<SessionFormatException>(
            () => chain.MigrateHeader(source)).Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public void ClassifiesStageFailuresAsUnsupportedAndPreservesExplicitRefusals()
    {
        var source = FormatFixtures.Header(0);
        var policyFailure = new InvalidOperationException("target relationship is invalid");
        var failed = FormatFixtures.Chain(new StubMigration { StageFactory = _ => throw policyFailure });
        var refusal = Assert.Throws<SessionFormatUnsupportedMigrationException>(
            () => failed.CreateStream(source, Optional<long>.Of(0), new Discard()));
        Assert.Contains("target relationship is invalid", refusal.Message, StringComparison.Ordinal);
        Assert.Same(policyFailure, refusal.InnerException);

        var explicitRefusal = new SessionFormatUnsupportedMigrationException("explicit edge refusal");
        var preserved = FormatFixtures.Chain(new StubMigration { StageFactory = _ => throw explicitRefusal });
        Assert.Same(explicitRefusal, Assert.Throws<SessionFormatUnsupportedMigrationException>(
            () => preserved.CreateStream(source, Optional<long>.Of(0), new Discard())));

        var finishFailure = new InvalidOperationException("finish relationship is invalid");
        var finishing = FormatFixtures.Chain(new StubMigration
        {
            StageFactory = _ => new StubStage
            {
                HeaderInheritedEventCount = Optional<long>.Of(0),
                OnFinish = _ => throw finishFailure,
            },
        }).CreateStream(source, Optional<long>.Of(0), new Discard());
        var finishRefusal = Assert.Throws<SessionFormatUnsupportedMigrationException>(() => finishing.Finish());
        Assert.Same(finishFailure, finishRefusal.InnerException);

        var eventFailure = new InvalidOperationException("event relationship is invalid");
        var eventFailing = FormatFixtures.Chain(new StubMigration
        {
            StageFactory = _ => new StubStage
            {
                HeaderInheritedEventCount = Optional<long>.Of(0),
                OnEvent = (_, _) => throw eventFailure,
            },
        }).CreateStream(source, Optional<long>.Of(0), new Discard());
        Assert.Contains("event relationship is invalid", Assert.Throws<SessionFormatUnsupportedMigrationException>(
            () => eventFailing.EmitEvent(TurnStart)).Message, StringComparison.Ordinal);

        var runFailure = new InvalidOperationException("run relationship is invalid");
        var runFailing = FormatFixtures.Chain(new StubMigration
        {
            StageFactory = _ => new StubStage
            {
                HeaderInheritedEventCount = Optional<long>.Of(0),
                OnRun = (_, _) => throw runFailure,
            },
        }).CreateStream(source, Optional<long>.Of(0), new Discard());
        var runRefusal = Assert.Throws<SessionFormatUnsupportedMigrationException>(
            () => runFailing.EmitRun(new StubRun("test-run", TurnStart)));
        Assert.Same(runFailure, runRefusal.InnerException);

        // 上游这里抛一个**字符串**（不是 Error）。C# 抛不了非 Exception，
        // 但"不是 SessionFormatException 也要被包住并带上原文"这条动作一致。
        var nonFormatFailure = new Exception("non-Error stage refusal");
        var nonError = FormatFixtures.Chain(new StubMigration { StageFactory = _ => throw nonFormatFailure });
        var nonErrorRefusal = Assert.Throws<SessionFormatUnsupportedMigrationException>(
            () => nonError.CreateStream(source, Optional<long>.Of(0), new Discard()));
        Assert.Contains("non-Error stage refusal", nonErrorRefusal.Message, StringComparison.Ordinal);
        Assert.Same(nonFormatFailure, nonErrorRefusal.InnerException);
    }

    [Fact]
    public void CollectsCompactRunsAsExpandedEvents()
    {
        var collector = new SessionFormatEventCollector();
        collector.EmitRun(new StubRun("test-run", TurnStart));

        Assert.Same(TurnStart, Assert.Single(collector.Values));
    }

    [Fact]
    public void ValidatesEveryAdjacentTargetHeaderAndTheFinalCurrentHeader()
    {
        var validationFailure = new InvalidOperationException("target header lacks marker");
        var validator = new StubMigration { TargetValidator = _ => throw validationFailure };
        var chain = SessionFormatChain.Create(new SessionFormatChainOptions(
            1,
            [validator],
            header => header));

        var refusal = Assert.Throws<SessionFormatUnsupportedMigrationException>(
            () => chain.MigrateHeader(FormatFixtures.Header(0)));
        Assert.Contains("target header lacks marker", refusal.Message, StringComparison.Ordinal);
        Assert.Same(validationFailure, refusal.InnerException);
        Assert.Equal(1, validator.TargetValidatorCalls);

        var rejecting = FormatFixtures.Chain(new StubMigration
        {
            HeaderMigrator = _ => throw new InvalidOperationException("historical header policy"),
        });
        Assert.Contains("historical header policy", Assert.Throws<SessionFormatUnsupportedMigrationException>(
            () => rejecting.MigrateHeader(FormatFixtures.Header(0))).Message, StringComparison.Ordinal);

        // 上游这里还有一条"还原器交回一个没有 id 的头"。本仓造不出这种头
        // （构造函数就要求 id），于是它只剩版本号那一半（`C125`）。
        var wrongVersion = SessionFormatChain.Create(new SessionFormatChainOptions(
            1,
            [FormatFixtures.Migration()],
            header => header.WithVersion(0)));
        Assert.Contains("header restorer returned v0", Assert.Throws<SessionFormatException>(
            () => wrongVersion.MigrateHeader(FormatFixtures.Header(1))).Message,
            StringComparison.Ordinal);
    }
}
