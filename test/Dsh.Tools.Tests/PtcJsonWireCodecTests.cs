namespace Dsh.Tools.Tests;

/// <summary>
/// 扁平前序进程线格式的编解码与敌意 wire 校验（上游
/// <c>ptc-runtime-node/tests/json-wire.spec.ts</c> 的 "flat worker JSON wire" 4 条判据）。
/// </summary>
public sealed class PtcJsonWireCodecTests
{
    [Fact]
    public void T2673RoundTripsEveryJsonRootPreservingKeysAndContainerOrder()
    {
        var withPrototypeKey = Obj(("__proto__", new PtcJsonObject(new Dictionary<string, PtcJsonValue>
        {
            ["safe"] = new PtcJsonBool(true),
        })));
        var values = new PtcJsonValue[]
        {
            new PtcJsonNull(),
            new PtcJsonBool(false),
            new PtcJsonBool(true),
            new PtcJsonNumber(1.25),
            new PtcJsonString("text"),
            new PtcJsonArray([]),
            new PtcJsonObject(new Dictionary<string, PtcJsonValue>()),
            new PtcJsonArray([new PtcJsonNumber(1), Obj(("nested", new PtcJsonArray([new PtcJsonNumber(2)])))]),
            withPrototypeKey,
        };

        foreach (var value in values)
        {
            Assert.True(SameJson(value, PtcJsonWireCodec.DecodeTokens(PtcJsonWireCodec.Encode(value))));
        }

        var decoded = Assert.IsType<PtcJsonObject>(PtcJsonWireCodec.DecodeTokens(PtcJsonWireCodec.Encode(withPrototypeKey)));
        Assert.True(decoded.Entries.ContainsKey("__proto__"));
        Assert.Equal(new PtcJsonBool(true),
            Assert.IsType<PtcJsonObject>(decoded.Entries["__proto__"]).Entries["safe"]);
    }

    [Fact]
    public void T2674RoundTripsDeepValuesThroughBoundedDepthTokenArray()
    {
        PtcJsonValue value = new PtcJsonString("leaf");
        for (var depth = 0; depth < 5_000; depth++) value = new PtcJsonArray([value]);

        var wire = PtcJsonWireCodec.Encode(value);
        Assert.Equal(5_001, wire.Count);

        var cursor = PtcJsonWireCodec.DecodeTokens(wire);
        for (var depth = 0; depth < 5_000; depth++)
        {
            cursor = Assert.IsType<PtcJsonArray>(cursor).Items[0];
        }
        Assert.Equal(new PtcJsonString("leaf"), cursor);
    }

    [Fact]
    public void T2675RejectsMalformedIncompleteAndLossyWireTokens()
    {
        var bad = new PtcJsonValue?[]
        {
            null,
            new PtcJsonUndefined(),
            new PtcJsonNull(),
            new PtcJsonObject(new Dictionary<string, PtcJsonValue>()),
            new PtcJsonArray([]),
            new PtcJsonArray([new PtcJsonUndefined()]),
            new PtcJsonArray([new PtcJsonNumber(-0.0)]),
            new PtcJsonArray([new PtcJsonNumber(double.NaN)]),
            new PtcJsonArray([new PtcJsonNumber(double.PositiveInfinity)]),
            new PtcJsonArray([new PtcJsonNumber(1), new PtcJsonNumber(2)]),
            new PtcJsonArray([new PtcJsonArray([])]),
            new PtcJsonArray([Marker("array", ("length", new PtcJsonNumber(1)))]),
            new PtcJsonArray([Marker("array", ("length", new PtcJsonNumber(2))), Marker("array", ("length", new PtcJsonNumber(1))), new PtcJsonNull()]),
            new PtcJsonArray([Marker("object", ("keys", new PtcJsonArray([new PtcJsonString("x"), new PtcJsonString("x")]))), new PtcJsonNumber(1), new PtcJsonNumber(2)]),
            new PtcJsonArray([Marker("object", ("keys", new PtcJsonArray([new PtcJsonString("x")])))]),
        };

        foreach (var value in bad) Assert.Null(PtcJsonWireCodec.Decode(value));
    }

    [Fact]
    public void T2676RejectsDecoratedMarkersAndInvalidLengthsOrKeys()
    {
        var bad = new PtcJsonValue[]
        {
            Marker("unknown"),
            Marker("array", ("bogus", new PtcJsonNumber(0))),
            Marker("array"),
            Marker("array", ("length", new PtcJsonString("1"))),
            Marker("array", ("length", new PtcJsonNumber(-1))),
            Marker("array", ("length", new PtcJsonNumber(9_007_199_254_740_992d))),
            Marker("array", ("length", new PtcJsonNumber(1)), ("extra", new PtcJsonBool(true))),
            Marker("object"),
            Marker("object", ("keys", new PtcJsonString("x"))),
            Marker("object", ("keys", new PtcJsonArray([new PtcJsonNumber(1)]))),
            Marker("object", ("keys", new PtcJsonArray([])), ("extra", new PtcJsonBool(true))),
        };

        foreach (var marker in bad)
        {
            Assert.Null(PtcJsonWireCodec.Decode(new PtcJsonArray([marker])));
        }
    }

    [Fact]
    public void T2677EncodeRejectsUndefinedArrayItemsAndObjectProperties()
    {
        var sparse = Assert.Throws<ArgumentException>(() =>
            PtcJsonWireCodec.Encode(new PtcJsonArray([new PtcJsonUndefined()])));
        Assert.Contains("sparse JSON array", sparse.Message);

        var undefinedProperty = Assert.Throws<ArgumentException>(() =>
            PtcJsonWireCodec.Encode(Obj(("value", new PtcJsonUndefined()))));
        Assert.Contains("undefined JSON object property", undefinedProperty.Message);
    }

    [Fact]
    public void T3002EncodeRejectsNegativeZeroAtEveryPosition()
    {
        // 上游 json-wire.spec.ts:9 的 snapshotPtcJsonValue(-0) 拒绝：编码后的 wire 必须能往返解码。
        var candidates = new PtcJsonValue[]
        {
            new PtcJsonNumber(-0.0),
            new PtcJsonArray([new PtcJsonNumber(-0.0)]),
            Obj(("n", new PtcJsonNumber(-0.0))),
        };
        foreach (var candidate in candidates)
        {
            var error = Assert.Throws<ArgumentException>(() => PtcJsonWireCodec.Encode(candidate));
            Assert.Contains("negative-zero", error.Message);
        }

        // 正零仍然是无损 JSON，且编码后能原样往返。
        var zeroWire = PtcJsonWireCodec.Encode(new PtcJsonNumber(0.0));
        Assert.Equal(new PtcJsonNumber(0.0), PtcJsonWireCodec.DecodeTokens(zeroWire));
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void T3003EncodeRejectsNonFiniteNumbers(double number)
    {
        var error = Assert.Throws<ArgumentException>(() =>
            PtcJsonWireCodec.Encode(new PtcJsonArray([new PtcJsonNumber(number)])));
        Assert.Contains("non-finite", error.Message);
    }

    private static bool SameJson(PtcJsonValue? left, PtcJsonValue? right) => (left, right) switch
    {
        (null, null) => true,
        (PtcJsonNull, PtcJsonNull) => true,
        (PtcJsonBool a, PtcJsonBool b) => a.Value == b.Value,
        (PtcJsonNumber a, PtcJsonNumber b) => a.Value == b.Value,
        (PtcJsonString a, PtcJsonString b) => a.Value == b.Value,
        (PtcJsonArray a, PtcJsonArray b) => a.Items.Count == b.Items.Count &&
            Enumerable.Range(0, a.Items.Count).All(i => SameJson(a.Items[i], b.Items[i])),
        (PtcJsonObject a, PtcJsonObject b) => a.Entries.Count == b.Entries.Count &&
            a.Entries.All(entry => b.Entries.TryGetValue(entry.Key, out var other) && SameJson(entry.Value, other)),
        _ => false,
    };

    private static PtcJsonObject Marker(string kind, params (string Key, PtcJsonValue Value)[] entries)
    {
        var map = entries.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        map["kind"] = new PtcJsonString(kind);
        return new PtcJsonObject(map);
    }

    private static PtcJsonObject Obj(params (string Key, PtcJsonValue Value)[] entries) =>
        new(entries.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal));
}
