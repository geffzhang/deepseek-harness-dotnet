namespace Dsh.Ai.DeepSeek.Tests;

/// <summary>原生思考元数据的构造与校验。</summary>
public sealed class ReplayTests
{
    private static AssistantMessage Assistant(object? replay, params ContentBlock[] blocks) =>
        Msg.Assistant(Fixtures.Flash, replay, blocks);

    private static IReadOnlyList<DeepSeekReplayBlock>? Read(
        AssistantMessage message,
        string model = Fixtures.Flash,
        Action<string>? onDegrade = null) =>
        DeepSeekReplay.ReadReplay(message, model, onDegrade);

    [Fact]
    public void State_BuildsVersionedEnvelope()
    {
        var envelope = DeepSeekReplay.State(Fixtures.Flash, [new DeepSeekReplayBlock("reasoning", "s")]);
        var response = Assert.IsType<DeepSeekReplayResponse>(envelope.Response);

        Assert.Equal("deepseek-messages", response.Kind);
        Assert.Equal(1, response.Version);
        Assert.Equal(Fixtures.Flash, response.Model);
        Assert.IsType<DeepSeekReplayBlock>(Assert.Single(envelope.Blocks!));
    }

    [Fact]
    public void ReadReplay_ReturnsNullWithoutReplayState()
    {
        Assert.Null(Read(Assistant(null, new TextBlock("x"))));
    }

    [Fact]
    public void ReadReplay_ReturnsNullForNonAssistant()
    {
        Assert.Null(DeepSeekReplay.ReadReplay(Msg.User("hi"), Fixtures.Flash));
    }

    [Fact]
    public void ReadReplay_ReturnsAlignedBlocks()
    {
        var replay = DeepSeekReplay.State(
            Fixtures.Flash,
            [new DeepSeekReplayBlock("text"), new DeepSeekReplayBlock("reasoning", "sig")]);
        var message = Assistant(replay, new TextBlock("a"), new ReasoningBlock("b"));

        var blocks = Read(message);

        Assert.Equal(2, blocks!.Count);
        Assert.Equal("sig", blocks[1].Signature);
    }

    [Fact]
    public void ReadReplay_DegradesForeignKind()
    {
        var replay = new ReplayEnvelope(
            new DeepSeekReplayResponse("other", 1, Fixtures.Flash),
            [new DeepSeekReplayBlock("text")]);

        AssertDegrades(Assistant(replay, new TextBlock("a")), "unsupported kind or version");
    }

    [Fact]
    public void ReadReplay_DegradesUnsupportedVersion()
    {
        var replay = new ReplayEnvelope(
            new DeepSeekReplayResponse("deepseek-messages", 2, Fixtures.Flash),
            [new DeepSeekReplayBlock("text")]);

        AssertDegrades(Assistant(replay, new TextBlock("a")), "unsupported kind or version");
    }

    [Fact]
    public void ReadReplay_DegradesNonEnvelopeState()
    {
        AssertDegrades(Assistant("not an envelope", new TextBlock("a")), "unsupported kind or version");
    }

    [Fact]
    public void ReadReplay_DegradesModelMismatchWithSource()
    {
        var replay = DeepSeekReplay.State(Fixtures.Pro, [new DeepSeekReplayBlock("text")]);

        AssertDegrades(Assistant(replay, new TextBlock("a")), "model does not match assistant source model");
    }

    [Fact]
    public void ReadReplay_DegradesBlockCountMismatch()
    {
        var replay = DeepSeekReplay.State(
            Fixtures.Flash,
            [new DeepSeekReplayBlock("text"), new DeepSeekReplayBlock("text")]);

        AssertDegrades(Assistant(replay, new TextBlock("a")), "block count mismatch");
    }

    [Fact]
    public void ReadReplay_DegradesBlockTypeMismatch()
    {
        var replay = DeepSeekReplay.State(Fixtures.Flash, [new DeepSeekReplayBlock("reasoning")]);

        AssertDegrades(Assistant(replay, new TextBlock("a")), "block type mismatch");
    }

    [Fact]
    public void ReadReplay_DegradesSignatureOnNonReasoningBlock()
    {
        var replay = DeepSeekReplay.State(
            Fixtures.Flash,
            [new DeepSeekReplayBlock("text", "sig")]);

        AssertDegrades(Assistant(replay, new TextBlock("a")), "invalid signature");
    }

    [Fact]
    public void ReadReplay_DegradesUnknownBlockType()
    {
        var replay = DeepSeekReplay.State(Fixtures.Flash, [new DeepSeekReplayBlock("image")]);

        AssertDegrades(Assistant(replay, new TextBlock("a")), "block type mismatch");
    }

    [Fact]
    public void ReadReplay_ReturnsNullSilentlyForCrossModelTarget()
    {
        var replay = DeepSeekReplay.State(Fixtures.Flash, [new DeepSeekReplayBlock("text")]);
        var reasons = new List<string>();

        // 信封与来源模型一致（所以校验通过），但目标模型不同 → 静默不带签名，不算降级。
        Assert.Null(Read(Assistant(replay, new TextBlock("a")), Fixtures.Pro, reasons.Add));
        Assert.Empty(reasons);
    }

    [Fact]
    public void ReadReplay_ReportsOnlyTheFixedPhrase()
    {
        var replay = new ReplayEnvelope(
            new DeepSeekReplayResponse("other", 1, Fixtures.Flash),
            [new DeepSeekReplayBlock("reasoning", "secret-signature")]);
        var reasons = new List<string>();

        Read(Assistant(replay, new ReasoningBlock("secret content")), onDegrade: reasons.Add);

        var reason = Assert.Single(reasons);
        Assert.DoesNotContain("secret-signature", reason, StringComparison.Ordinal);
        Assert.DoesNotContain("secret content", reason, StringComparison.Ordinal);
    }

    private static void AssertDegrades(AssistantMessage message, string expected)
    {
        var reasons = new List<string>();
        Assert.Null(Read(message, onDegrade: reasons.Add));
        Assert.Contains(expected, Assert.Single(reasons), StringComparison.Ordinal);
    }
}
