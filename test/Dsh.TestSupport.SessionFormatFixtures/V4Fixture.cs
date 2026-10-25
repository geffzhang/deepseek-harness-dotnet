namespace Dsh.TestSupport.SessionFormatFixtures;

using System.Globalization;
using System.Text;
using Dsh.Cosmokit;
using Dsh.Session.Format;
using Dsh.Session.Format.V0ToV1;
using Dsh.Session.Format.V1ToV2;
using Dsh.Session.Format.V2ToV3;
using Dsh.Session.Format.V3ToV4;
using Xunit;

/// <summary>造 v3/v4 逻辑产物、跑单条边的小工具。</summary>
/// <remarks>
/// <para>
/// <b>夹具里有一台极小的 JSON 解析器（<see cref="J"/>），这不是偷懒。</b> 这一代的上游
/// 用例几乎每一条都是"一份 JSON 字面量进、一份 JSON 字面量出"，而本仓没有
/// <c>JSON.parse</c> 的对等物（落盘读取器要到 B3.1h 才有）。把上百份字面量手写成
/// 构造器调用，最贵的代价不是长度，是**转写错误**——而"测试错、实现对"正是这个移植
/// 里出现最多的一类返工。用解析器可以把上游字面量逐个字符抄过来。
/// </para>
/// <para>
/// <b>解析器本身是被测的。</b> <c>FixtureTests</c> 里有一条往返断言：解析出来的值
/// 再渲染成文本必须与原文一致。它一旦出错，那一条会先红。
/// </para>
/// </remarks>
public static class V4
{
    /// <summary>造一条逻辑事件（时间取 <c>seq + 1</c>）。</summary>
    public static SessionFormatEvent Event(string type, long seq, SessionJsonValue? data) =>
        new(
        [
            new("type", Str(type)),
            new("seq", Num(seq)),
            new("time", Num(seq + 1)),
            new("data", data ?? Null),
        ]);

    /// <summary>造一条逻辑事件，并追加额外信封字段。</summary>
    public static SessionFormatEvent Event(
        string type,
        long seq,
        SessionJsonValue? data,
        params (string Key, SessionJsonValue Value)[] extra) =>
        Event(type, seq, seq + 1, data, extra);

    /// <summary>造一条逻辑事件，指定时间。</summary>
    public static SessionFormatEvent Event(
        string type,
        long seq,
        long time,
        SessionJsonValue? data,
        params (string Key, SessionJsonValue Value)[] extra)
    {
        var entries = new List<KeyValuePair<string, SessionJsonValue>>
        {
            new("type", Str(type)),
            new("seq", Num(seq)),
            new("time", Num(time)),
            new("data", data ?? Null),
        };
        foreach (var (key, value) in extra)
        {
            entries.Add(new(key, value));
        }

        return new SessionFormatEvent(entries);
    }

    /// <summary>表面操作：追加。</summary>
    public static (string, SessionJsonValue) Append() => ("surfaceOp", Str("append"));

    /// <summary>追加一个信封字段。</summary>
    public static (string, SessionJsonValue) Extra(string key, SessionJsonValue value) => (key, value);

    public static SessionJsonObject Obj(params (string Key, SessionJsonValue Value)[] entries) =>
        SessionJson.Object(entries);

    public static SessionJsonArray Arr(params SessionJsonValue[] items) => SessionJson.Array(items);

    public static SessionJsonString Str(string value) => new(value);

    public static SessionJsonNumber Num(long value) => SessionJsonNumber.Of(value);

    public static SessionJsonNumber Num(double value) => SessionJsonNumber.Of(value);

    public static SessionJsonBoolean Bool(bool value) => SessionJsonBoolean.Of(value);

    public static SessionJsonValue Null => SessionJsonNull.Instance;

    /// <summary>解析一段 JSON 字面量（测试夹具专用）。</summary>
    public static SessionJsonValue J(string json)
    {
        var parser = new Parser(json);
        var value = parser.ParseValue();
        parser.SkipWhitespace();
        if (!parser.AtEnd)
        {
            throw new FormatException($"trailing input at {parser.Position}: {json}");
        }

        return value;
    }

    /// <summary>把 JSON 字面量解析成对象。</summary>
    public static SessionJsonObject O(string json) => (SessionJsonObject)J(json);

    /// <summary>把 JSON 字面量解析成事件。</summary>
    public static SessionFormatEvent E(string json) => SessionFormatEvent.Snapshot(J(json));

    /// <summary>一个 v4 逻辑头。</summary>
    public static SessionFormatHeader Header(
        string id = "v4-session",
        long createdAt = 1,
        bool isSeeded = false,
        string? parent = null,
        long version = 4)
    {
        var entries = new List<KeyValuePair<string, SessionJsonValue>>
        {
            new("version", Num(version)),
            new("id", Str(id)),
            new("createdAt", Num(createdAt)),
        };
        if (parent is not null)
        {
            entries.Add(new("parentSession", Str(parent)));
        }

        entries.Add(new("isSeeded", Bool(isSeeded)));
        entries.Add(new("delegationDepth", Num(0)));
        return new SessionFormatHeader(entries);
    }

    /// <summary>一个 v3 逻辑头。</summary>
    public static SessionFormatHeader Source(
        string id = "stage",
        long createdAt = 1,
        bool isSeeded = false,
        string? parent = null) =>
        Header(id, createdAt, isSeeded, parent, version: 3);

    /// <summary>物理头记录。</summary>
    public static SessionJsonObject Physical(SessionFormatHeader header)
    {
        var entries = new List<KeyValuePair<string, SessionJsonValue>> { new("type", Str("session")) };
        foreach (var (key, value) in header.Entries)
        {
            entries.Add(new(key, value));
        }

        return new SessionJsonObject(entries);
    }

    /// <summary>物理头记录，版本号单独给（用来造旧日志）。</summary>
    public static SessionJsonObject Physical(SessionFormatHeader header, long version)
    {
        var physical = Physical(header);
        return physical.With("version", Num(version));
    }

    /// <summary>一份逻辑产物。</summary>
    public static SessionFormatArtifact Artifact(
        IReadOnlyList<SessionFormatEvent> events,
        SessionFormatHeader? header = null,
        long inheritedEventCount = 0) =>
        new(header ?? Header(), inheritedEventCount, events);

    /// <summary>按下标重排序号（上游多处 <c>map((row, seq) =&gt; ({...row, seq}))</c>）。</summary>
    public static IReadOnlyList<SessionFormatEvent> Dense(IEnumerable<SessionFormatEvent> events)
    {
        ArgumentNullException.ThrowIfNull(events);
        var output = new List<SessionFormatEvent>();
        foreach (var @event in events)
        {
            output.Add(@event.With("seq", Num(output.Count)));
        }

        return output;
    }

    /// <summary>直接拿到 v3→v4 的正文阶段与收集器。</summary>
    public static (ISessionFormatMigrationStage Stage, SessionFormatEventCollector Collector) Start(
        SessionFormatHeader? source = null,
        long? sourceCut = 0,
        params SessionJsonValue[] children)
    {
        var sourceHeader = source ?? Source();
        var migration = SessionFormatV3ToV4Migration.Create(children);
        var target = migration.MigrateHeader(sourceHeader);
        var stage = migration.CreateStage(new SessionFormatMigrationStageInput(
            sourceHeader,
            target,
            sourceCut is null ? Optional<long>.Unset : Optional<long>.Of(sourceCut.Value),
            SessionFormatSourceKind.Decoded));
        return (stage, new SessionFormatEventCollector());
    }

    /// <summary>跑一遍正文阶段。</summary>
    public static (IReadOnlyList<SessionFormatEvent> Events, long Cut) Migrate(
        IEnumerable<SessionFormatEvent> rows,
        SessionFormatHeader? source = null,
        long? sourceCut = 0,
        params SessionJsonValue[] children)
    {
        var (stage, collector) = Start(source, sourceCut, children);
        foreach (var @event in rows)
        {
            stage.TransformEvent(@event, collector);
        }

        return (collector.Values, stage.Finish(collector));
    }

    /// <summary>把一份 v4 产物过一遍编解码，再原样还原。</summary>
    public static SessionFormatArtifact RoundTrip(SessionFormatArtifact artifact)
    {
        var codec = ReleasedV4SessionFormatCodec.Instance;
        var decoder = codec.CreateDecoder(
            codec.EncodeHeader(artifact.Header, artifact.InheritedEventCount),
            SessionFormatRecovery.Strict);
        var collector = new SessionFormatEventCollector();
        foreach (var @event in artifact.Events)
        {
            decoder.DecodeRow(codec.EncodeEvent(@event), collector);
        }

        return new SessionFormatArtifact(decoder.Header, decoder.Finish(collector), collector.Values);
    }

    /// <summary>造一条还没编号的行：序号与时刻由 <see cref="Timed"/> 决定。</summary>
    public static SessionFormatEvent Row(
        string type,
        SessionJsonValue? data,
        params (string Key, SessionJsonValue Value)[] extra) =>
        Event(type, 0, 0, data, extra);

    /// <summary>把一份子会话产物压成"描述符证据"（上游 <c>historicalChildCatalogSource</c>）。</summary>
    /// <param name="artifact">子会话产物。</param>
    /// <param name="childCreatedAt">覆盖时钟；省略时用产物头里的 <c>createdAt</c>。</param>
    /// <returns>`{childId, childCreatedAt, descriptorCount, descriptor}`。</returns>
    /// <exception cref="SessionFormatUnsupportedMigrationException">不是带直接父会话的子会话产物。</exception>
    /// <remarks>
    /// <b>这是 `ChildrenCatalog.Create` 唯一接受的形状。</b> 描述符只取**切点之后**的
    /// <c>subagent/descriptor</c>：切点之前的是祖先的，不是这个子会话自己的。
    /// 没有描述符时 <c>descriptor</c> 是 **JSON null**（不是缺键，也不是空数组）——
    /// 上游 `descriptors[0]?.data ?? null` 就是这个意思，`ChildCatalogFact` 会校验它。
    /// </remarks>
    public static SessionJsonObject ChildSource(SessionFormatArtifact artifact, long? childCreatedAt = null)
    {
        ArgumentNullException.ThrowIfNull(artifact);
        var header = artifact.Header;
        if (header.Origin.Or(string.Empty) != "subagent" || !header.ParentSession.HasValue)
        {
            throw new SessionFormatUnsupportedMigrationException(
                "catalog migration requires a subagent child with a direct parent");
        }

        var descriptors = artifact.Events
            .Where(@event => @event.Type == "subagent/descriptor" && @event.Seq >= artifact.InheritedEventCount)
            .ToArray();
        var source = Obj(
            ("childId", Str(header.Id)),
            ("childCreatedAt", Num(childCreatedAt ?? header.CreatedAt)),
            ("descriptorCount", Num(descriptors.Length)),
            ("descriptor", descriptors.Length == 0 ? SessionJsonNull.Instance : descriptors[0].Data));
        V4Facts.ChildCatalogFact(source);
        return source;
    }

    /// <summary>按下标给 <c>seq</c>，时刻取 <c>seq + offset</c>。</summary>
    /// <param name="rows">还没编号的行。</param>
    /// <param name="offset">时刻相对序号的偏移。</param>
    /// <returns>编号后的事件。</returns>
    /// <remarks>
    /// <b>偏移是个参数，因为上游两份 spec 不一样。</b> <c>interrupted-turn</c> 用
    /// <c>time: seq + 10</c>，<c>open-vocabulary</c> / <c>retired-content</c> 用
    /// <c>time: seq</c>。时刻本身不参与任何断言，但把它抄成同一个值等于**悄悄抹掉**
    /// "上游这两处不同"这个事实——而这一代里"位置"处处是契约。
    /// </remarks>
    public static IReadOnlyList<SessionFormatEvent> Timed(IReadOnlyList<SessionFormatEvent> rows, long offset = 10)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var output = new SessionFormatEvent[rows.Count];
        for (var index = 0; index < rows.Count; index++)
        {
            output[index] = rows[index]
                .With("seq", Num(index))
                .With("time", Num(index + offset));
        }

        return output;
    }

    /// <summary>只解码、不迁移（上游的历史目录读者：读完停在源版本）。</summary>
    /// <param name="rows">逻辑事件。</param>
    /// <param name="physical">物理头。</param>
    /// <returns>源格式的产物。</returns>
    public static SessionFormatArtifact Decode(IReadOnlyList<SessionFormatEvent> rows, SessionFormatHeader physical)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var decoder = OpenDecoder(physical);
        var collector = new SessionFormatEventCollector();
        foreach (var row in rows)
        {
            decoder.DecodeRow(row, collector);
        }

        return new SessionFormatArtifact(decoder.Header, decoder.Finish(collector), collector.Values);
    }

    /// <summary>把一串逻辑行按版本解码、沿链迁移、再用 v4 校验一遍（上游的 <c>createRestore</c>）。</summary>
    /// <param name="rows">逻辑事件（不是物理行——上游 <c>decodeRow</c> 也是收逻辑事件）。</param>
    /// <param name="physical">物理头；它的 <c>version</c> 决定从哪一代开始读。</param>
    /// <param name="children">v3→v4 那条边的历史子会话证据。</param>
    /// <returns>校验过的 v4 产物。</returns>
    /// <remarks>
    /// <para>
    /// <b>这条通道是四段上游拼起来的，缺一段就假绿。</b> 按版本分派编解码器（<c>artifactCodec</c>）、
    /// 整条相邻链的流（<c>chain.createStream</c>）、解码器的收尾核对
    /// （<c>finishDecoder</c> 里那句"流式解码器改了它预声明的切点"）、以及
    /// <c>restoreReleasedV4Artifact</c> 的头/信封/关系校验。
    /// 少掉最后一段，<c>interrupted-turn</c> 里那七个 <c>refuses</c> 一条都不会红——
    /// 它们的错误全部来自关系层（未闭合的轮次、跨着压缩开轮次、未解的工具调用），不是迁移层。
    /// </para>
    /// <para>
    /// <b>流式而不是"先读完再迁移"。</b> 解码器的通道就是迁移流的入口，于是解码器在
    /// <c>Finish</c> 里补交的尾巴也会经过迁移；先攒后迁会漏掉那一批。
    /// </para>
    /// </remarks>
    public static SessionFormatArtifact Restore(
        IReadOnlyList<SessionFormatEvent> rows,
        SessionFormatHeader? physical = null,
        params SessionJsonValue[] children)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var header = physical ?? Source();
        var decoder = OpenDecoder(header);
        var sourceCut = decoder.HeaderInheritedEventCount;
        var collector = new SessionFormatEventCollector();

        if (header.Version == 4)
        {
            foreach (var row in rows)
            {
                decoder.DecodeRow(row, collector);
            }

            var count = decoder.Finish(collector);
            AssertDeclaredCut(sourceCut, count);
            return ReleasedV4Validation.RestoreReleasedV4Artifact(
                new SessionFormatArtifact(decoder.Header, count, collector.Values),
                KnownTypes());
        }

        var stream = Chain(children).CreateStream(decoder.Header, sourceCut, collector);
        foreach (var row in rows)
        {
            decoder.DecodeRow(row, stream);
        }

        AssertDeclaredCut(sourceCut, decoder.Finish(stream));
        return ReleasedV4Validation.RestoreReleasedV4Artifact(
            new SessionFormatArtifact(stream.Header, stream.Finish(), collector.Values),
            KnownTypes());
    }

    /// <summary>整条相邻链：v0→v1→v2→v3→v4，最后一条边绑定这份历史子会话证据。</summary>
    private static ISessionFormatChain Chain(SessionJsonValue[] children) =>
        SessionFormatChain.Create(new SessionFormatChainOptions(
            4,
            [
                SessionFormatV0ToV1Migration.Instance,
                SessionFormatV1ToV2Migration.Instance,
                SessionFormatV2ToV3Migration.Instance,
                SessionFormatV3ToV4Migration.Create(children),
            ],
            static header => header));

    /// <summary>物理头预声明的继承切点与解码器算出来的必须一致（上游 <c>finishDecoder</c>）。</summary>
    private static void AssertDeclaredCut(Optional<long> declared, long actual)
    {
        if (declared.HasValue && declared.Value != actual)
        {
            throw new SessionFormatException("streaming decoder changed its predeclared inherited cut");
        }
    }

    /// <summary>按物理头的 <c>version</c> 挑编解码器（上游 catalog 的版本分派）。</summary>
    private static ISessionFormatArtifactDecoder OpenDecoder(SessionFormatHeader header)
    {
        if (header.Version == 4)
        {
            var v4 = ReleasedV4SessionFormatCodec.Instance;
            return v4.CreateDecoder(v4.EncodeHeader(header, 0), SessionFormatRecovery.Strict);
        }

        if (header.Version == 2)
        {
            var v2 = ReleasedV2SessionFormatCodec.Instance;
            return v2.CreateDecoder(v2.EncodeHeader(header, 0), SessionFormatRecovery.Strict);
        }

        var v3 = ReleasedV3SessionFormatCodec.Instance;
        return v3.CreateDecoder(v3.EncodeHeader(header, 0), SessionFormatRecovery.Strict);
    }

    /// <summary>逐条按**值**比较两份事件序列（上游 <c>toEqual</c>：不看键序，看内容）。</summary>
    /// <param name="expected">期望的事件。</param>
    /// <param name="actual">实际的事件。</param>
    /// <remarks>
    /// <b>为什么不比渲染文本。</b> 上游 <c>toEqual</c> 不判键序，比文本必然判——于是"期望值
    /// 要按写者序排"这种与语义无关的要求会反复咬人（<c>tool-role</c> 已经咬过一次）。
    /// <see cref="SessionJsonValue.DeepEquals"/> 恰好是同一个口径：对象比键并集，数组比下标。
    /// 失败消息里才渲染成文本，因为那是给人看的。
    /// </remarks>
    public static void SameEvents(
        IReadOnlyList<SessionFormatEvent> expected,
        IReadOnlyList<SessionFormatEvent> actual)
    {
        ArgumentNullException.ThrowIfNull(expected);
        ArgumentNullException.ThrowIfNull(actual);
        Assert.Equal(expected.Count, actual.Count);
        for (var index = 0; index < expected.Count; index++)
        {
            Assert.True(
                expected[index].DeepEquals(actual[index]),
                $"event {index} differs\n  expected: {SessionJsonText.Render(expected[index])}\n  actual:   {SessionJsonText.Render(actual[index])}");
        }
    }

    /// <summary>按值比较两个 JSON 值（<c>toEqual</c> 口径，失败时渲染两侧）。</summary>
    public static void SameValue(SessionJsonValue? expected, SessionJsonValue? actual, string subject)
    {
        if (expected is null)
        {
            Assert.Null(actual);
            return;
        }

        Assert.NotNull(actual);
        Assert.True(
            expected.DeepEquals(actual),
            $"{subject} differs\n  expected: {SessionJsonText.Render(expected)}\n  actual:   {SessionJsonText.Render(actual)}");
    }

    /// <summary>部分匹配（上游 <c>toMatchObject</c>）：期望里的键都在，值都对得上；数组比长度。</summary>
    /// <param name="expected">期望的**子集**。</param>
    /// <param name="actual">实际的值。</param>
    /// <param name="subject">断言失败时定位用的名字。</param>
    /// <remarks>
    /// <b>"部分"只作用在对象上，不作用在数组上。</b> 这正是 <c>toMatchObject</c> 的口径：
    /// 对象里没写的键不参与比较，但数组必须等长且逐下标匹配——否则"三条系统消息"里的
    /// 每一条都用同一份期望去套，套到多余的元素也不会红。
    /// </remarks>
    public static void Partial(SessionJsonValue expected, SessionJsonValue? actual, string subject)
    {
        ArgumentNullException.ThrowIfNull(expected);
        Assert.True(
            PartialMatch(expected, actual),
            $"{subject} does not match\n  expected ⊂ {SessionJsonText.Render(expected)}\n  actual:      "
            + (actual is null ? "null" : SessionJsonText.Render(actual)));
    }

    private static bool PartialMatch(SessionJsonValue expected, SessionJsonValue? actual)
    {
        switch (expected)
        {
            case SessionJsonObject record:
                if (actual is not SessionJsonObject target)
                {
                    return false;
                }

                foreach (var (key, value) in record.Entries)
                {
                    var candidate = target.Get(key);
                    if (candidate is null || !PartialMatch(value, candidate))
                    {
                        return false;
                    }
                }

                return true;
            case SessionJsonArray array:
                if (actual is not SessionJsonArray actualArray || actualArray.Items.Count != array.Items.Count)
                {
                    return false;
                }

                for (var index = 0; index < array.Items.Count; index++)
                {
                    if (!PartialMatch(array.Items[index], actualArray.Items[index]))
                    {
                        return false;
                    }
                }

                return true;
            default:
                return actual is not null && expected.DeepEquals(actual);
        }
    }

    /// <summary>把一段定长序列包成迁移阶段的输入。</summary>
    private sealed class RowsRun(IReadOnlyList<SessionFormatEvent> events, string runType) : ISessionFormatEventRun
    {
        public string RunType => runType;

        public long FirstSeq => events[0].Seq;

        public long EventCount => events.Count;

        public IEnumerable<SessionFormatEvent> Expand() => events;
    }

    /// <summary>v4 的全部事件类型（这一代读者认识的东西）。</summary>
    public static HashSet<string> KnownTypes(params string[] extra)
    {
        var known = new HashSet<string>(V4ExtensionIdentities.ReleasedV3EventTypes, StringComparer.Ordinal)
        {
            "developer/message",
        };
        known.UnionWith(extra);
        return known;
    }

    /// <summary>事件自己用到的类型集合（上游 <c>new Set(events.map(e =&gt; e.type))</c>）。</summary>
    public static HashSet<string> TypesOf(IEnumerable<SessionFormatEvent> events) =>
        new(events.Select(@event => @event.Type), StringComparer.Ordinal);

    private sealed class Parser(string text)
    {
        private int _index;

        internal int Position => _index;

        internal bool AtEnd => _index >= text.Length;

        internal void SkipWhitespace()
        {
            while (_index < text.Length && text[_index] is ' ' or '\t' or '\n' or '\r')
            {
                _index++;
            }
        }

        internal SessionJsonValue ParseValue()
        {
            SkipWhitespace();
            if (AtEnd)
            {
                throw new FormatException("unexpected end of input");
            }

            return text[_index] switch
            {
                '{' => ParseObject(),
                '[' => ParseArray(),
                '"' => new SessionJsonString(ParseString()),
                't' => ParseKeyword("true", SessionJsonBoolean.True),
                'f' => ParseKeyword("false", SessionJsonBoolean.False),
                'n' => ParseKeyword("null", SessionJsonNull.Instance),
                _ => ParseNumber(),
            };
        }

        private SessionJsonValue ParseKeyword(string keyword, SessionJsonValue value)
        {
            if (_index + keyword.Length > text.Length
                || string.CompareOrdinal(text, _index, keyword, 0, keyword.Length) != 0)
            {
                throw new FormatException($"expected {keyword} at {_index}");
            }

            _index += keyword.Length;
            return value;
        }

        private SessionJsonObject ParseObject()
        {
            _index++;
            var entries = new List<KeyValuePair<string, SessionJsonValue>>();
            SkipWhitespace();
            if (!AtEnd && text[_index] == '}')
            {
                _index++;
                return new SessionJsonObject(entries);
            }

            while (true)
            {
                SkipWhitespace();
                var key = ParseString();
                SkipWhitespace();
                if (AtEnd || text[_index] != ':')
                {
                    throw new FormatException($"expected ':' at {_index}");
                }

                _index++;
                entries.Add(new(key, ParseValue()));
                SkipWhitespace();
                if (AtEnd)
                {
                    throw new FormatException("unterminated object");
                }

                if (text[_index] == ',')
                {
                    _index++;
                    continue;
                }

                if (text[_index] == '}')
                {
                    _index++;
                    return new SessionJsonObject(entries);
                }

                throw new FormatException($"expected ',' or '}}' at {_index}");
            }
        }

        private SessionJsonArray ParseArray()
        {
            _index++;
            var items = new List<SessionJsonValue>();
            SkipWhitespace();
            if (!AtEnd && text[_index] == ']')
            {
                _index++;
                return new SessionJsonArray(items);
            }

            while (true)
            {
                items.Add(ParseValue());
                SkipWhitespace();
                if (AtEnd)
                {
                    throw new FormatException("unterminated array");
                }

                if (text[_index] == ',')
                {
                    _index++;
                    continue;
                }

                if (text[_index] == ']')
                {
                    _index++;
                    return new SessionJsonArray(items);
                }

                throw new FormatException($"expected ',' or ']' at {_index}");
            }
        }

        private string ParseString()
        {
            if (AtEnd || text[_index] != '"')
            {
                throw new FormatException($"expected '\"' at {_index}");
            }

            _index++;
            var buffer = new StringBuilder();
            while (true)
            {
                if (AtEnd)
                {
                    throw new FormatException("unterminated string");
                }

                var character = text[_index++];
                if (character == '"')
                {
                    return buffer.ToString();
                }

                if (character != '\\')
                {
                    buffer.Append(character);
                    continue;
                }

                var escape = text[_index++];
                switch (escape)
                {
                    case '"': buffer.Append('"'); break;
                    case '\\': buffer.Append('\\'); break;
                    case '/': buffer.Append('/'); break;
                    case 'b': buffer.Append('\b'); break;
                    case 'f': buffer.Append('\f'); break;
                    case 'n': buffer.Append('\n'); break;
                    case 'r': buffer.Append('\r'); break;
                    case 't': buffer.Append('\t'); break;
                    case 'u':
                        buffer.Append((char)ushort.Parse(
                            text.AsSpan(_index, 4),
                            NumberStyles.HexNumber,
                            CultureInfo.InvariantCulture));
                        _index += 4;
                        break;
                    default: throw new FormatException($"bad escape \\{escape}");
                }
            }
        }

        private SessionJsonNumber ParseNumber()
        {
            var start = _index;
            while (_index < text.Length && text[_index] is >= '0' and <= '9' or '-' or '+' or '.' or 'e' or 'E')
            {
                _index++;
            }

            if (start == _index)
            {
                throw new FormatException($"expected a value at {start}");
            }

            return SessionJsonNumber.Of(double.Parse(
                text.AsSpan(start, _index - start),
                NumberStyles.Float,
                CultureInfo.InvariantCulture));
        }
    }
}
