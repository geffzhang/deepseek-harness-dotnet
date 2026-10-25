namespace Dsh.Session.Format.V3ToV4.Tests;

using Dsh.Session.Format;
using Dsh.Session.Format.V1ToV2;
using Dsh.Session.Format.V3ToV4;
using Xunit;

/// <summary>v4 的物理帧、头校验与恢复（上游 <c>codec.spec.ts</c>）。</summary>
/// <remarks>
/// <para>
/// <b>v4 没有自己的行格式。</b> 头写 <c>version: 4</c>，行形状与 v2 完全一致——所以这里有一条
/// 断言直接比"v4 编码出来的同一行等于 v2 编码出来的"（<c>releasedV2SessionFormatCodec</c>）。
/// 这条断言是"升级不改动已落盘的东西"的可执行版本。
/// </para>
/// <para>
/// <b>头是九键白名单。</b> 五个必填（<c>version/id/createdAt/isSeeded/delegationDepth</c>）+
/// 四个可选（<c>cwd/parentSession/origin/agentPreset</c>），多一个就报 <c>unexpected field</c>。
/// </para>
/// <para>
/// 上游在 <c>rejects malformed active delivery coordinates</c> 里有一小段走的是会话格式目录的
/// <c>finish()</c>（<c>N013</c>）；这里用 <see cref="ReleasedV4Validation.RestoreReleasedV4Artifact"/>
/// ——目录的 <c>finish()</c> 最后调的就是它。
/// </para>
/// </remarks>
public sealed class CodecTests
{
    private static ReleasedV4SessionFormatCodec Codec => ReleasedV4SessionFormatCodec.Instance;

    private static SessionFormatEvent Fact => V4.Event("feedback/record", 0, 1, V4.O("""{"text":"retained"}"""));

    private static SessionFormatEvent CatalogEvent => V4.Event(
        "subagent/catalog",
        0,
        1,
        V4.O("""{"version":0,"childId":"child","childCreatedAt":2,"mode":"one-shot"}"""));

    private static HashSet<string> Types => new(StringComparer.Ordinal)
    {
        "subagent/catalog",
        "feedback/record",
        "session-log-deepseek/delivery-accepted",
        "session/end-seed",
    };

    private static SessionJsonObject HeaderJson => V4.O(
        """{"version":4,"id":"parent","createdAt":1,"isSeeded":false,"delegationDepth":0}""");

    private static SessionJsonObject PhysicalHeader => V4.Physical(V4.Header(id: "parent", createdAt: 1));

    /// <summary>一条交付标记事件（上游 <c>delivery()</c>）。</summary>
    private static SessionFormatEvent Delivery(string? versionJson, string sessionId = "parent") => V4.Event(
        "session-log-deepseek/delivery-accepted",
        1,
        2,
        V4.O("""{"sessionId":"@id@","throughSeq":0@version@}"""
            .Replace("@id@", sessionId, StringComparison.Ordinal)
            .Replace(
                "@version@",
                versionJson is null ? string.Empty : ",\"sessionFormatVersion\":" + versionJson,
                StringComparison.Ordinal)));

    private static SessionFormatArtifact Restore(
        IReadOnlyList<SessionFormatEvent> events,
        IReadOnlySet<string>? known = null,
        SessionFormatHeader? header = null,
        long inherited = 0) =>
        ReleasedV4Validation.RestoreReleasedV4Artifact(
            V4.Artifact(events, header ?? V4.Header(id: "parent", createdAt: 1), inherited),
            known ?? Types);

    [Fact]
    public void ReusesReleasedV2PhysicalFramingAndRoundTripsNativeV4Rows()
    {
        var physical = Codec.EncodeHeader(V4.Header(id: "parent", createdAt: 1), 0);
        Assert.Equal(SessionJsonText.Render(PhysicalHeader), SessionJsonText.Render(physical));
        var decoded = Codec.DecodeHeader(physical);
        Assert.Equal("parent", decoded.Id);
        Assert.Equal(4, decoded.Version);
        Assert.Equal(1, decoded.CreatedAt);
        Assert.False(decoded.IsSeeded);

        var decoder = Codec.CreateDecoder(physical, SessionFormatRecovery.Strict);
        var collector = new SessionFormatEventCollector();
        Assert.Equal(4, decoder.Header.Version);
        var row = Codec.EncodeEvent(Fact);
        Assert.Equal(
            SessionJsonText.Render(ReleasedV2SessionFormatCodec.Instance.EncodeEvent(Fact)),
            SessionJsonText.Render(row));
        decoder.DecodeRow(row, collector);
        Assert.Equal(0, decoder.Finish(collector));
        Assert.Equal(SessionJsonText.Render(V4.Arr(Fact)), SessionJsonText.Render(V4.Arr([.. collector.Values])));

        var artifact = V4.Artifact([.. collector.Values]);
        Assert.Same(artifact, ReleasedV4Validation.RestoreReleasedV4Artifact(artifact, Types));
    }

    [Fact]
    public void RejectsMismatchedVersionsAndMalformedLogicalAndPhysicalMetadata()
    {
        var version = Assert.Throws<SessionFormatException>(() =>
            ReleasedV4Validation.AssertReleasedV4Header(HeaderJson.With("version", V4.Num(3))));
        Assert.Contains("v4 header", version.Message, StringComparison.Ordinal);

        var createdAt = Assert.Throws<SessionFormatException>(() =>
            ReleasedV4Validation.AssertReleasedV4Header(HeaderJson.With("createdAt", V4.Num(-1))));
        Assert.Contains("createdAt", createdAt.Message, StringComparison.Ordinal);

        var missing = Assert.Throws<SessionFormatException>(() => Codec.DecodeHeader(V4.Null));
        Assert.Contains("v4 physical", missing.Message, StringComparison.Ordinal);

        var mismatch = Assert.Throws<SessionFormatException>(() =>
            Codec.CreateDecoder(HeaderJson.With("version", V4.Num(3)), SessionFormatRecovery.Strict));
        Assert.Contains("v4 physical", mismatch.Message, StringComparison.Ordinal);

        var extra = Assert.Throws<SessionFormatException>(() =>
            Codec.DecodeHeader(PhysicalHeader.With("extra", V4.Num(1))));
        Assert.True(
            extra.Message.Contains("field", StringComparison.Ordinal)
            || extra.Message.Contains("member", StringComparison.Ordinal),
            extra.Message);
    }

    [Fact]
    public void RejectsMalformedOptionalAndRequiredNativeHeaderFields()
    {
        var malformed = new (SessionJsonObject Value, string Message)[]
        {
            (V4.O("""{"version":4,"createdAt":1,"isSeeded":false,"delegationDepth":0}"""), "lacks required field id"),
            (HeaderJson.With("extra", V4.Bool(true)), "unexpected field extra"),
            (HeaderJson.With("id", V4.Num(7)), "id must be a string"),
            (HeaderJson.With("isSeeded", V4.Str("no")), "isSeeded must be boolean"),
            (HeaderJson.With("cwd", V4.Str("relative")), "cwd must be absolute"),
            (HeaderJson.With("cwd", V4.Num(7)), "cwd must be absolute"),
            (HeaderJson.With("parentSession", V4.Num(7)), "parentSession must be a string"),
            (HeaderJson.With("agentPreset", V4.Num(7)), "agentPreset must be a string"),
            (HeaderJson.With("origin", V4.Str("parent")), "origin must be \"subagent\""),
        };
        foreach (var (value, message) in malformed)
        {
            var error = Assert.Throws<SessionFormatException>(() =>
                ReleasedV4Validation.AssertReleasedV4Header(value));
            Assert.Contains(message, error.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void RejectsReleasedWrapperRowsBeforeStructuralRecoveryCanAdmitThem()
    {
        var wrapper = V4.Event(
            "tool/result",
            0,
            1,
            V4.O("""{"message":{"role":"user"}}"""));
        var error = Assert.ThrowsAny<Exception>(() => ReleasedV4SessionFormatCodec.AssertV4RowAdmission(wrapper));
        Assert.Contains("first-class message", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("0")]
    [InlineData("1")]
    [InlineData("2")]
    [InlineData("3")]
    [InlineData("5")]
    public void RetainsPredecessorAndFutureDeliveryGenerationsWithoutActivatingTheirWatermarks(string? versionJson)
    {
        var marker = V4.Event(
            "session-log-deepseek/delivery-accepted",
            1,
            2,
            V4.O("""{"sessionId":"foreign","throughSeq":500@version@}"""
                .Replace(
                    "@version@",
                    versionJson is null ? string.Empty : ",\"sessionFormatVersion\":" + versionJson,
                    StringComparison.Ordinal)));
        Assert.Same(marker, Restore([Fact, marker]).Events[1]);
    }

    [Fact]
    public void RetainsTheCurrentGenerationAndRejectsAForeignActiveDelivery()
    {
        var current = Delivery("4");
        Assert.Same(current, Restore([Fact, current]).Events[1]);
        var error = Assert.ThrowsAny<Exception>(() => Restore([Fact, Delivery("4", "foreign")]));
        Assert.Contains("wrong Session", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RejectsMalformedActiveDeliveryCoordinatesAndGenerationIdentifiers()
    {
        foreach (var throughSeq in new[] { "-1", "1", "1.5" })
        {
            var marker = V4.Event(
                "session-log-deepseek/delivery-accepted",
                1,
                2,
                V4.O("""{"sessionId":"parent","throughSeq":@seq@,"sessionFormatVersion":4}"""
                    .Replace("@seq@", throughSeq, StringComparison.Ordinal)));
            var error = Assert.ThrowsAny<Exception>(() => Restore([Fact, marker]));
            Assert.Contains("throughSeq", error.Message, StringComparison.Ordinal);
        }

        foreach (var sessionId in new[] { "\"\"", "null", "3" })
        {
            var marker = V4.Event(
                "session-log-deepseek/delivery-accepted",
                1,
                2,
                V4.O("""{"sessionId":@id@,"throughSeq":0,"sessionFormatVersion":4}"""
                    .Replace("@id@", sessionId, StringComparison.Ordinal)));
            var error = Assert.ThrowsAny<Exception>(() => Restore([Fact, marker]));
            Assert.Contains("nonempty", error.Message, StringComparison.Ordinal);
        }

        // 上游这一列的候选里还有一个 `-0`：本仓的值模型在构造期就拒负零（`C123`），
        // 所以那条根本走不到交付校验，这里不列（结局仍是"这条记录进不来"）。
        foreach (var version in new[] { "-1", "1.5", "\"4\"", "null" })
        {
            var marker = V4.Event(
                "session-log-deepseek/delivery-accepted",
                1,
                2,
                V4.O("""{"sessionId":"parent","throughSeq":0,"sessionFormatVersion":@version@}"""
                    .Replace("@version@", version, StringComparison.Ordinal)));
            var error = Assert.ThrowsAny<Exception>(() => Restore([Fact, marker]));
            Assert.Contains("sessionFormatVersion", error.Message, StringComparison.Ordinal);
        }

        var nullData = V4.Event("session-log-deepseek/delivery-accepted", 1, 2, V4.Null);
        var nullDataError = Assert.ThrowsAny<Exception>(() => Restore([Fact, nullData]));
        Assert.Contains("data must be an object", nullDataError.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RejectsAForeignActiveDeliveryWatermarkAtRestoreTime()
    {
        // 上游这一段走的是目录 `finish()`；这里用同一位置的 restore（它逐条跑同一份交付校验）。
        var marker = V4.Event(
            "session-log-deepseek/delivery-accepted",
            1,
            2,
            V4.O("""{"sessionId":"parent","throughSeq":1,"sessionFormatVersion":4}"""));
        var error = Assert.ThrowsAny<Exception>(() => Restore([Fact, marker]));
        Assert.Contains("throughSeq", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void PreservesInheritedAndLocalEventsAndAdmitsForeignActiveDeliveriesInsideTheSeedOnly()
    {
        var inherited = V4.Event(
            "session-log-deepseek/delivery-accepted",
            1,
            2,
            V4.O("""{"sessionId":"ancestor","throughSeq":0,"sessionFormatVersion":4}"""));
        var header = V4.Header(id: "parent", createdAt: 1, isSeeded: true, parent: "ancestor");
        SessionFormatEvent[] events =
        [
            Fact,
            inherited,
            V4.Event("session/end-seed", 2, 3, V4.O("""{"inherited":true}""")),
            V4.Event("feedback/record", 3, 4, V4.O("""{"text":"retained"}""")),
        ];
        var artifact = V4.Artifact(events, header, 2);
        Assert.Same(artifact, ReleasedV4Validation.RestoreReleasedV4Artifact(artifact, Types));
        var error = Assert.ThrowsAny<Exception>(() =>
            ReleasedV4Validation.RestoreReleasedV4Artifact(V4.Artifact(events, header, 1), Types));
        Assert.Contains("marker", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RejectsInvalidInheritedCutsSparseRowsAndUnseededInheritedMarkers()
    {
        var header = V4.Header(id: "parent", createdAt: 1);
        var exceeds = Assert.ThrowsAny<Exception>(() =>
            ReleasedV4Validation.RestoreReleasedV4Artifact(V4.Artifact([], header, 1), Types));
        Assert.Contains("exceeds its events", exceeds.Message, StringComparison.Ordinal);

        var unseededInherited = Assert.ThrowsAny<Exception>(() =>
            ReleasedV4Validation.RestoreReleasedV4Artifact(V4.Artifact([Fact], header, 1), Types));
        Assert.Contains("unseeded format v4 Session has inherited events", unseededInherited.Message, StringComparison.Ordinal);

        var sparse = Assert.ThrowsAny<Exception>(() =>
            ReleasedV4Validation.RestoreReleasedV4Artifact(
                V4.Artifact([Fact.With("seq", V4.Num(1))], header, 0),
                Types));
        Assert.Contains("not dense", sparse.Message, StringComparison.Ordinal);

        var marker = Assert.ThrowsAny<Exception>(() =>
            ReleasedV4Validation.RestoreReleasedV4Artifact(
                V4.Artifact([V4.Event("session/end-seed", 0, 1, V4.O("""{"inherited":true}"""))], header, 0),
                Types));
        Assert.Contains("unseeded Session contains an inherited end-seed marker", marker.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void PreservesUnknownIgnorableValuesAndRequiresInstalledVocabularyForUnknownRequiredEvents()
    {
        var opaque = V4.Event(
            "external/opaque",
            0,
            1,
            V4.O("""{"untouched":["a",3]}"""),
            ("ignorable", V4.Bool(true)));
        Assert.Same(opaque, Restore([opaque]).Events[0]);

        var required = V4.Event("external/required", 0, 1, V4.Null);
        var error = Assert.ThrowsAny<Exception>(() => Restore([required]));
        Assert.Contains("unknown event type", error.Message, StringComparison.Ordinal);

        var artifact = V4.Artifact([required]);
        Assert.Same(artifact, ReleasedV4Validation.RestoreReleasedV4Artifact(artifact, new HashSet<string>(["external/required"], StringComparer.Ordinal)));
    }

    [Fact]
    public void RefusesWrapperShapedAndMalformedNativeToolResultsBeforeRecovery()
    {
        var rows = new[]
        {
            V4.Event(
                "tool/result",
                0,
                1,
                V4.O("""{"message":{"id":"result","role":"user","source":{"kind":"tool","callId":"call"},"content":[]}}""")),
            V4.Event(
                "tool/result",
                0,
                1,
                V4.O("""
                    {"message":{"id":"result","role":"tool","source":{"kind":"tool","callId":"call"},
                     "toolCallId":"call","content":[],"isError":"yes"}}
                    """)),
        };
        foreach (var row in rows)
        {
            Assert.ThrowsAny<Exception>(() => ReleasedV4SessionFormatCodec.AssertV4RowAdmission(row));
            var decoder = Codec.CreateDecoder(PhysicalHeader, SessionFormatRecovery.Recoverable);
            Assert.ThrowsAny<Exception>(() => decoder.DecodeRow(row, new SessionFormatEventCollector()));
        }
    }

    [Fact]
    public void LeavesOrdinaryFramingRecoveryToTheReleasedDecoder()
    {
        ReleasedV4SessionFormatCodec.AssertV4RowAdmission(null);
        ReleasedV4SessionFormatCodec.AssertV4RowAdmission(Fact);
        var decoder = Codec.CreateDecoder(PhysicalHeader, SessionFormatRecovery.Recoverable);
        var collector = new SessionFormatEventCollector();
        decoder.DecodeRow(Fact, collector);
        Assert.Equal(0, decoder.Finish(collector));
        Assert.Equal(SessionJsonText.Render(V4.Arr(Fact)), SessionJsonText.Render(V4.Arr([.. collector.Values])));
    }

    [Fact]
    public void RejectsDuplicateOwnCatalogMembership()
    {
        var error = Assert.ThrowsAny<Exception>(() =>
            Restore([CatalogEvent, CatalogEvent.With("seq", V4.Num(1))]));
        Assert.Contains("duplicate catalog child", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void KeepsInheritedCatalogEntriesOutsideOwnUniquenessChecks()
    {
        var header = V4.Header(id: "parent", createdAt: 1, isSeeded: true, parent: "ancestor");
        var artifact = V4.Artifact(
        [
            CatalogEvent,
            V4.Event("session/end-seed", 1, 2, V4.O("""{"inherited":true}""")),
            CatalogEvent.With("seq", V4.Num(2)),
        ], header, 1);
        Assert.Same(artifact, ReleasedV4Validation.RestoreReleasedV4Artifact(artifact, Types));
    }

    [Fact]
    public void RestoresExternalMembershipAndRejectsDuplicateCatalogChildren()
    {
        var entry = CatalogEvent.With("data", V4.O(
            """{"version":2,"childId":"child","childCreatedAt":2,"mode":"external","label":"External"}"""));
        Assert.Equal(
            SessionJsonText.Render(V4.Arr(entry)),
            SessionJsonText.Render(V4.Arr([.. Restore([entry]).Events])));
        var error = Assert.ThrowsAny<Exception>(() => Restore([entry, entry.With("seq", V4.Num(1))]));
        Assert.Contains("duplicate catalog child", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{"version":0,"mode":"external"}""")]
    [InlineData("""{"version":1,"mode":"external"}""")]
    [InlineData("""{"version":2,"mode":"one-shot"}""")]
    [InlineData("""{"version":2,"mode":"continuable"}""")]
    [InlineData("""{"version":2,"mode":"unknown"}""")]
    public void RejectsACatalogModeOutsideItsPayloadVersion(string descriptor)
    {
        var data = (SessionJsonObject)CatalogEvent.Data!;
        var merge = V4.O(descriptor);
        foreach (var (key, value) in merge.Entries)
        {
            data = data.With(key, value);
        }

        var row = CatalogEvent.With("data", data);
        var error = Assert.ThrowsAny<Exception>(() => Restore([row]));
        Assert.Contains("supported versioned catalog fact", error.Message, StringComparison.Ordinal);
    }
}
