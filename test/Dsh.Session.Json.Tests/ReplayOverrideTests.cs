namespace Dsh.Session.Json.Tests;

using Dsh.Ai;
using Dsh.Session.Format;
using Dsh.Session.Json;

/// <summary>
/// 回放脚本 override sidecar 的判据（§623）。
/// </summary>
/// <remarks>
/// <para>
/// <b>它解决"录下来的脚本不够用"：</b>一条流当时是抛出去的（没有 <c>finish</c>）、
/// 或者某个场景要故意挂住——这些从会话日志推不出来，必须由人写 sidecar 补。
/// </para>
/// <para>
/// <b>这组判据的重心在三个"看起来可以宽松一点"的地方：</b>
/// ①<code>at == 长度</code> 是追加不是越界；②同一个 <c>at</c> 两次必须拒绝；
/// ③键集必须**恰好**相等（多一个键就非法）。
/// </para>
/// </remarks>
public sealed class ReplayOverrideTests
{
    private static SessionJsonValue Json(string text) => SessionJsonText.Parse(text);

    private static ReplayEntry Chunks(string text) =>
        new ReplayEntry.ChunksEntry([new TextDeltaChunk(0, text)]);

    [Fact]
    public void ABareArrayIsAWholeScriptReplacement()
    {
        var doc = ReplayOverride.Parse(
            Json("[{\"kind\":\"chunks\",\"chunks\":[{\"type\":\"text-delta\",\"index\":0,\"text\":\"a\"}]}]"),
            "sidecar.json");

        var whole = Assert.IsType<ReplayOverrideDoc.WholeScript>(doc);
        var entry = Assert.IsType<ReplayEntry.ChunksEntry>(Assert.Single(whole.Entries));
        Assert.Equal("a", Assert.IsType<TextDeltaChunk>(entry.Chunks[0]).Text);
    }

    [Fact]
    public void APatchesObjectIsAnAugmentation()
    {
        var doc = ReplayOverride.Parse(
            Json("{\"patches\":[{\"at\":1,\"entry\":{\"kind\":\"hang\"}}]}"), "sidecar.json");

        var patches = Assert.IsType<ReplayOverrideDoc.Patches>(doc);
        Assert.Equal(1, Assert.Single(patches.Items).At);
        Assert.IsType<ReplayEntry.HangEntry>(patches.Items[0].Entry);
    }

    [Fact]
    public void AtEqualLengthAppendsRatherThanFailing()
    {
        // ⚠️ **本片最要紧的一条。** `at == 长度` 是**追加**——它对应"录完之后又补的一条"
        //    （比如注入一次瞬时错误之后的那次重试）。判据是 `at > 长度` 才算越界。
        var derived = new List<ReplayEntry> { Chunks("a"), Chunks("b") };
        var patches = new List<ReplayOverridePatch> { new(2, Chunks("c")) };

        var result = ReplayOverride.Apply(derived, patches, "sidecar.json");

        Assert.Equal(3, result.Count);
        Assert.Equal("c", Assert.IsType<TextDeltaChunk>(
            Assert.IsType<ReplayEntry.ChunksEntry>(result[2]).Chunks[0]).Text);
    }

    [Fact]
    public void AtBeyondLengthIsRejected()
    {
        var derived = new List<ReplayEntry> { Chunks("a") };
        var patches = new List<ReplayOverridePatch> { new(5, Chunks("x")) };

        var error = Assert.Throws<InvalidOperationException>(
            () => ReplayOverride.Apply(derived, patches, "sidecar.json"));

        Assert.Contains("out of range", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void DuplicatePatchIndexesAreRejected()
    {
        // ⚠️ 静默让后者赢会让"我想覆盖第 2 条"变成"我覆盖了两次，不知道为什么只生效一次"，
        //    而两处写法看起来都对。
        var derived = new List<ReplayEntry> { Chunks("a"), Chunks("b") };
        var patches = new List<ReplayOverridePatch>
        {
            new(1, Chunks("x")),
            new(1, Chunks("y")),
        };

        var error = Assert.Throws<InvalidOperationException>(
            () => ReplayOverride.Apply(derived, patches, "sidecar.json"));

        Assert.Contains("duplicate", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void APatchReplacesInPlaceWithoutDisturbingNeighbours()
    {
        var derived = new List<ReplayEntry> { Chunks("a"), Chunks("b"), Chunks("c") };
        var patches = new List<ReplayOverridePatch> { new(1, Chunks("B")) };

        var result = ReplayOverride.Apply(derived, patches, "sidecar.json");

        Assert.Equal(3, result.Count);
        Assert.Equal("a", Assert.IsType<TextDeltaChunk>(Assert.IsType<ReplayEntry.ChunksEntry>(result[0]).Chunks[0]).Text);
        Assert.Equal("B", Assert.IsType<TextDeltaChunk>(Assert.IsType<ReplayEntry.ChunksEntry>(result[1]).Chunks[0]).Text);
        Assert.Equal("c", Assert.IsType<TextDeltaChunk>(Assert.IsType<ReplayEntry.ChunksEntry>(result[2]).Chunks[0]).Text);
    }

    [Fact]
    public void ApplyDoesNotMutateTheDerivedList()
    {
        // ⚠️ 入参是推导结果，可能还要被别的地方用（比如对照），改了它会静默污染。
        var derived = new List<ReplayEntry> { Chunks("a") };

        _ = ReplayOverride.Apply(derived, [new ReplayOverridePatch(0, Chunks("z"))], "s");

        Assert.Equal("a", Assert.IsType<TextDeltaChunk>(
            Assert.IsType<ReplayEntry.ChunksEntry>(derived[0]).Chunks[0]).Text);
    }

    [Fact]
    public void AThrowEntryCarriesMessageAndCode()
    {
        var doc = ReplayOverride.Parse(
            Json("""
                [{"kind":"throw","chunks":[{"type":"text-delta","index":0,"text":"a"}],
                  "message":"boom","code":"E_BOOM"}]
                """), "s.json");

        var entry = Assert.IsType<ReplayEntry.ThrowEntry>(
            Assert.Single(Assert.IsType<ReplayOverrideDoc.WholeScript>(doc).Entries));

        Assert.Equal("boom", entry.Message);
        Assert.Equal("E_BOOM", entry.Code);
        Assert.Null(entry.Accepted); // 缺席，不是 false
    }

    [Fact]
    public void AcceptedIsTriStateNotBoolean()
    {
        // ⚠️ 上游写的是 `typeof accepted === 'boolean'` 才收，且键**缺席**是合法的。
        //    缺席与 `false` 的区别在"要不要把这条当成预期内的失败"——用 bool 会压平两者。
        var doc = ReplayOverride.Parse(
            Json("""
                [{"kind":"throw","chunks":[],"message":"m","code":"c","accepted":true}]
                """), "s.json");

        var entry = Assert.IsType<ReplayEntry.ThrowEntry>(
            Assert.Single(Assert.IsType<ReplayOverrideDoc.WholeScript>(doc).Entries));

        Assert.True(entry.Accepted);
    }

    [Fact]
    public void AHangEntryCanNameAReadyFile()
    {
        var doc = ReplayOverride.Parse(
            Json("[{\"kind\":\"hang\",\"readyFile\":\"/tmp/ready\"}]"), "s.json");

        var entry = Assert.IsType<ReplayEntry.HangEntry>(
            Assert.Single(Assert.IsType<ReplayOverrideDoc.WholeScript>(doc).Entries));

        Assert.Equal("/tmp/ready", entry.ReadyFile);
    }

    [Fact]
    public void AHangEntryWithoutAReadyFileIsLegal()
    {
        var doc = ReplayOverride.Parse(Json("[{\"kind\":\"hang\"}]"), "s.json");

        var entry = Assert.IsType<ReplayEntry.HangEntry>(
            Assert.Single(Assert.IsType<ReplayOverrideDoc.WholeScript>(doc).Entries));

        Assert.Null(entry.ReadyFile);
    }

    [Fact]
    public void AnExtraKeyMakesTheEntryIllegal()
    {
        // ⚠️ 键集必须**恰好**相等（上游 hasExactKeys）。宽松一点会让"拼错字段名"
        //    变成静默忽略：写 `messsage` 的人会看到别处的报错，而不是"你多了一个键"。
        var error = Assert.Throws<InvalidOperationException>(() => ReplayOverride.Parse(
            Json("[{\"kind\":\"chunks\",\"chunks\":[],\"extra\":1}]"), "s.json"));

        Assert.Contains("invalid chunks-entry fields", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AnUnknownKindIsRejected()
    {
        var error = Assert.Throws<InvalidOperationException>(
            () => ReplayOverride.Parse(Json("[{\"kind\":\"explode\"}]"), "s.json"));

        Assert.Contains("unknown kind", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AnUnknownChunkTypeIsRejected()
    {
        var error = Assert.Throws<InvalidOperationException>(() => ReplayOverride.Parse(
            Json("[{\"kind\":\"chunks\",\"chunks\":[{\"type\":\"not-a-chunk\"}]}]"), "s.json"));

        Assert.Contains("known StreamChunk type", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ANegativeOrFractionalAtIsRejected()
    {
        Assert.Throws<InvalidOperationException>(
            () => ReplayOverride.Parse(Json("{\"patches\":[{\"at\":-1,\"entry\":{\"kind\":\"hang\"}}]}"), "s"));
        Assert.Throws<InvalidOperationException>(
            () => ReplayOverride.Parse(Json("{\"patches\":[{\"at\":1.5,\"entry\":{\"kind\":\"hang\"}}]}"), "s"));
    }

    [Fact]
    public void AMalformedDocumentIsRejected()
    {
        var error = Assert.Throws<InvalidOperationException>(
            () => ReplayOverride.Parse(Json("{\"entries\":[]}"), "s.json"));

        Assert.Contains("must be a ReplayEntry[]", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void NullArgumentsAreRejected()
    {
        Assert.Throws<ArgumentNullException>(() => ReplayOverride.Parse(null!, "s"));
        Assert.Throws<ArgumentNullException>(() => ReplayOverride.Parse(Json("[]"), null!));
        Assert.Throws<ArgumentNullException>(() => ReplayOverride.Apply(null!, [], "s"));
        Assert.Throws<ArgumentNullException>(() => ReplayOverride.Apply([], null!, "s"));
    }
}
