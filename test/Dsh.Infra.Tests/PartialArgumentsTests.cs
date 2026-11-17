namespace Dsh.Infra.Tests;

using System.Text;
using System.Text.Json;

/// <summary>
/// 一个 JSON 对象顶层字段的惰性扫描视图（上游
/// <c>packages/util/values/src/partial-json.ts</c> 666 行；判据
/// <c>tests/partial-json.spec.ts</c> 10 组 64 条 <c>it</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 这是一整格（§456）。</b> §455 建议的「先只落 <c>scan</c>」不成立——
/// <c>sealed views</c> 与 <c>fragmentation</c> 两组都要「全量快照相等」，
/// 只落扫描器不落读取器一条判据都写不出来。所以源码与判据都是一次落完。
/// </para>
/// <para>
/// <b>⚠️ 三条 spy 类判据的改钉（§198）。</b> 上游用
/// <c>vi.spyOn(String.prototype,'indexOf')</c>／<c>vi.spyOn(JSON,'parse')</c>／
/// <c>vi.spyOn(Array.prototype,'join')</c> 断言「某件事没发生」。C# 没有等价的全局钩子，
/// 本仓把这三条改成**读内部计数器**（<c>ScanSteps</c>／<c>ParseCount</c>）＋
/// **逻辑后果**（settle 前后 <c>Chunks</c> 只有一段）。断言的后果完全相同。
/// </para>
/// </remarks>
public sealed class PartialArgumentsTests
{
    /// <summary>完整、合法的对象：覆盖字符串、转义、标量、嵌套值与空白。</summary>
    private static readonly string[] ClosedTexts =
    [
        "{\"file_path\":\"src/a.ts\",\"content\":\"line 1\\nline \\\"2\\\"\\t\\u4e2d\\ud83d\\ude00\",\"n\":-1.5e3,\"t\":true}",
        " { \"skip\" : \"a\\\"}{b\\\\\" , \"todos\" : [ { \"content\" : \"x}\" } , [ [ ] ] ] , \"file_path\" : \"y\" , \"content\" : \"\\u00E9\" } ",
        "{\"n\":1 ,\"content\":\"\",\"m\":null}",
        "{\"o\":{\"k\":[1,2,{\"s\":\"\\u00e9]}\"}]},\"n\":-0.5e1}",
        "{\"file\\u005fpath\":\"x\",\"content\":\"a\\\\b\\/c\"}",
        "{\"__proto__\":{\"polluted\":true},\"constructor\":\"c\",\"a\":1}",
        "{}",
    ];

    /// <summary>结构或值内容非法，由全量读取器 oracle 检查。</summary>
    private static readonly string[] InvalidTexts =
    [
        "{\"file_path\":\"ab\\q\"}",
        "{\"file_path\":\"ab\\u12G4\"}",
        "{\"file_path\":\"ab\nc\"}",
        "{\"file_path\":\"ab\tc\"}",
        "{\"a\":[1,{\"b\":tru}]}",
        "{\"n\":1.}",
        "{\"a\":\"b\" x",
    ];

    /// <summary>把 <paramref name="text"/> 切成连续片段，大小由 <paramref name="nextSize"/> 给。</summary>
    private static List<string> Slices(string text, Func<int> nextSize)
    {
        var output = new List<string>();
        for (var index = 0; index < text.Length;)
        {
            var size = nextSize();
            output.Add(text.Substring(index, Math.Min(size, text.Length - index)));
            index += size;
        }

        return output;
    }

    /// <summary>1..3 的确定性片段大小（mulberry32），让失败的切分能从种子里复现。</summary>
    private static Func<int> SeededSizes(uint seed)
    {
        var state = seed;
        return () =>
        {
            state = unchecked(state + 0x6d2b79f5u);
            var t = state;
            t = unchecked((t ^ (t >>> 15)) | 1u);
            t ^= unchecked(t + ((t ^ (t >>> 7)) | 61u));
            return (int)(unchecked(t ^ (t >>> 14)) % 3) + 1;
        };
    }

    /// <summary>一个字段的全部答案（等价于上游 <c>FieldView</c>）。</summary>
    private sealed record FieldView(
        bool Has,
        bool Complete,
        int? Length,
        string? Prefix,
        bool Exceeds,
        string? Text,
        object? Value);

    /// <summary>整份视图的快照（等价于上游 <c>ViewSnapshot</c>）。</summary>
    private sealed record ViewSnapshot(
        bool Invalid,
        bool Closed,
        IReadOnlyList<string> Keys,
        IReadOnlyList<KeyValuePair<string, FieldView>> Fields);

    /// <summary>
    /// 为 <paramref name="keys"/> 读每一个答案；在流式视图上这同时登记这些读取
    /// （等价于上游 <c>snapshotOf</c>）。
    /// </summary>
    private static ViewSnapshot SnapshotOf(PartialArguments view, IReadOnlyList<string>? keys = null)
    {
        var requested = keys ?? view.Keys();
        var fields = new List<KeyValuePair<string, FieldView>>();
        foreach (var key in requested)
        {
            // ⚠️ **求值顺序是契约**（上游 `snapshotOf`）：`length`/`prefix`/`exceeds`/
            // `text`/`value` 先算（`const` 声明在前），`has`/`complete` 在对象字面量里**后算**。
            // 这个顺序决定了非法转义的可见性：`text` 读到非法转义会置 `invalidAt`，
            // 之后取的 `complete` 才是 `false`。反过来写会让 3 条判据永远对不上。
            var length = view.StringLength(key);
            var prefix = view.TextPrefix(key, 4);
            var exceeds = view.StringExceeds(key, 4);
            var text = view.Text(key);
            var value = view.Value(key);
            fields.Add(new KeyValuePair<string, FieldView>(
                key,
                new FieldView(
                    view.Has(key),
                    view.Complete(key),
                    length,
                    prefix,
                    exceeds,
                    text,
                    value)));
        }

        return new ViewSnapshot(view.Invalid, view.Closed(), [.. view.Keys()], fields);
    }

    /// <summary>用一串片段构建一个流式视图（等价于上游 <c>streamed</c>）。</summary>
    private static PartialArguments Streamed(params string[] chunks)
    {
        var view = new PartialArguments();
        foreach (var chunk in chunks)
        {
            view.Append(chunk);
        }

        return view;
    }

    /// <summary>追加一段再刷新（等价于上游 <c>appendAndRefresh</c>）。</summary>
    private static bool AppendAndRefresh(PartialArguments view, string fragment)
    {
        view.Append(fragment);
        return view.Refresh();
    }

    /// <summary>逐字段比对两个快照（等价于上游 <c>toStrictEqual</c>，给出更可读的失败信息）。</summary>

    private static void AssertSameSnapshot(ViewSnapshot expected, ViewSnapshot actual)
    {
        Assert.Equal(expected.Invalid, actual.Invalid);
        Assert.Equal(expected.Closed, actual.Closed);
        Assert.Equal(expected.Keys, actual.Keys);
        Assert.Equal(expected.Fields.Count, actual.Fields.Count);
        for (var index = 0; index < expected.Fields.Count; index += 1)
        {
            var (expectedKey, expectedField) = (expected.Fields[index].Key, expected.Fields[index].Value);
            var (actualKey, actualField) = (actual.Fields[index].Key, actual.Fields[index].Value);
            Assert.Equal(expectedKey, actualKey);
            Assert.Equal(expectedField.Has, actualField.Has);
            Assert.Equal(expectedField.Complete, actualField.Complete);
            Assert.Equal(expectedField.Length, actualField.Length);
            Assert.Equal(expectedField.Prefix, actualField.Prefix);
            Assert.Equal(expectedField.Exceeds, actualField.Exceeds);
            Assert.Equal(expectedField.Text, actualField.Text);
            AssertDeepJson(expectedField.Value, actualField.Value);
        }
    }

    /// <summary>按 JSON 纯值深比较（等价于 <c>toStrictEqual</c> 对纯值的行为）。</summary>
    private static void AssertDeepJson(object? expected, object? actual)
    {
        if (expected is IReadOnlyDictionary<string, object?> expectedMap)
        {
            var actualMap = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(actual);
            Assert.Equal(expectedMap.Count, actualMap.Count);
            foreach (var (key, value) in expectedMap)
            {
                Assert.True(actualMap.ContainsKey(key), $"missing key {key}");
                AssertDeepJson(value, actualMap[key]);
            }

            return;
        }

        if (expected is IReadOnlyList<object?> expectedList)
        {
            var actualList = Assert.IsAssignableFrom<IReadOnlyList<object?>>(actual);
            Assert.Equal(expectedList.Count, actualList.Count);
            for (var index = 0; index < expectedList.Count; index += 1)
            {
                AssertDeepJson(expectedList[index], actualList[index]);
            }

            return;
        }

        Assert.Equal(expected, actual);
    }

    // ══════════════════════════════════════════════════════════════════════
    //  sealed views（10 条）
    // ══════════════════════════════════════════════════════════════════════

    /// <summary>一比一 <c>:96</c>：封存与对象闭合互相独立，且追加拒绝保留。</summary>
    [Fact]
    public void ReportsSealingIndependentlyOfObjectClosureAndPreservesAppendRejection()
    {
        var view = Streamed("{\"a\":\"value\"}");
        Assert.True(view.Closed());
        Assert.False(view.IsSealed);
        view.Append(" ");
        Assert.Same(view, view.Settle("{\"a\":\"value\"} "));
        Assert.True(view.IsSealed);
        Assert.Throws<InvalidOperationException>(() => view.Append(string.Empty));

        Assert.True(PartialArguments.Empty.IsSealed);
        Assert.True(PartialArguments.FromText("{\"a\":\"unfinished").IsSealed);

        var partial = Streamed("{\"a\":\"old");
        Assert.True(partial.Settle("{\"a\":\"new\"}").IsSealed);
        Assert.False(partial.IsSealed);
    }

    /// <summary>
    /// 一比一 <c>:110</c>：读封存状态**不扫描、不观察**流式文本。
    /// </summary>
    /// <remarks>
    /// 上游用 <c>spyOn(String.prototype,'indexOf')</c> 断言 0 次调用；
    /// 本仓用 <see cref="PartialArguments.ScanSteps"/> 计数（等价后果）。
    /// </remarks>
    [Fact]
    public void ReadsSealingWithoutScanningOrObservingStreamedText()
    {
        var view = Streamed("{\"a\":\"value");
        var stepsBefore = view.ScanSteps;

        var sealedFlag = view.IsSealed;
        var stepsAfter = view.ScanSteps;

        Assert.False(sealedFlag);
        Assert.Equal(0, stepsAfter - stepsBefore);

        view.Append(" grows\"}");
        Assert.False(view.Refresh());
    }

    /// <summary>一比一 <c>:123</c>：<c>Empty</c> 对每个读取器都答「缺席」，并拒绝追加。</summary>
    [Fact]
    public void EmptyAnswersEveryReaderWithAbsenceAndRefusesAppends()
    {
        var empty = PartialArguments.Empty;

        Assert.Empty(empty.Keys());
        Assert.False(empty.Has("x"));
        Assert.False(empty.Complete("x"));
        Assert.Null(empty.StringLength("x"));
        Assert.Null(empty.Text("x"));
        Assert.Null(empty.Value("x"));
        Assert.False(empty.Invalid);
        Assert.Throws<InvalidOperationException>(() => empty.Append("{"));
    }

    /// <summary>一比一 <c>:134</c>：任何已封存视图都报闭合，无论它的文本说什么。</summary>
    [Fact]
    public void ReportsEverySealedViewAsClosedWhateverItsTextSays()
    {
        Assert.True(PartialArguments.Empty.Closed());
        Assert.True(PartialArguments.FromObject(new Dictionary<string, object?> { ["a"] = 1.0 }).Closed());
        Assert.True(PartialArguments.FromObject(null).Closed());

        foreach (var text in ClosedTexts.Concat(InvalidTexts).Append(string.Empty).Append("{\"a\":1"))
        {
            Assert.True(PartialArguments.FromText(text).Closed());
        }
    }

    /// <summary>一比一 <c>:141</c>：永不答出继承自 <c>Object.prototype</c> 的成员。</summary>
    [Fact]
    public void NeverAnswersWithInheritedObjectPrototypeMembers()
    {
        var views = new[]
        {
            PartialArguments.Empty,
            PartialArguments.FromObject(new Dictionary<string, object?> { ["a"] = 1.0 }),
        };

        foreach (var view in views)
        {
            foreach (var key in new[] { "constructor", "__proto__", "toString", "hasOwnProperty" })
            {
                Assert.False(view.Has(key));
                Assert.False(view.Complete(key));
                Assert.Null(view.Value(key));
                Assert.Null(view.Text(key));
                Assert.Null(view.StringLength(key));
            }
        }
    }

    /// <summary>一比一 <c>:151</c>：<c>fromObject</c> 直接从已解析对象读字符串与其他值。</summary>
    [Fact]
    public void FromObjectReadsStringsAndOtherValuesStraightFromTheParsedObject()
    {
        var view = PartialArguments.FromObject(new Dictionary<string, object?>
        {
            ["file_path"] = "src/a.ts",
            ["empty"] = string.Empty,
            ["n"] = 12.5,
            ["z"] = null,
            ["o"] = new Dictionary<string, object?> { ["k"] = new List<object?> { 1.0 } },
            ["a"] = new List<object?> { 1.0, "x" },
        });

        Assert.Equal(["file_path", "empty", "n", "z", "o", "a"], view.Keys());
        Assert.Equal(8, view.StringLength("file_path"));
        Assert.Equal("src/a.ts", view.Text("file_path"));
        Assert.Null(view.Value("file_path"));
        Assert.Equal(0, view.StringLength("empty"));
        Assert.Equal(string.Empty, view.Text("empty"));
        Assert.Equal(12.5, view.Value("n"));
        Assert.Null(view.Value("z"));
        AssertDeepJson(
            new Dictionary<string, object?> { ["k"] = new List<object?> { 1.0 } },
            view.Value("o"));
        AssertDeepJson(new List<object?> { 1.0, "x" }, view.Value("a"));
        Assert.Null(view.StringLength("n"));
        Assert.Null(view.Text("n"));

        foreach (var key in view.Keys())
        {
            Assert.True(view.Has(key));
            Assert.True(view.Complete(key));
        }

        Assert.False(view.Has("missing"));
        Assert.False(view.Complete("missing"));
        Assert.Null(view.Value("missing"));
        Assert.False(view.Invalid);
        Assert.Throws<InvalidOperationException>(() => view.Append("{"));
    }

    /// <summary>一比一 <c>:181</c>：<c>fromObject</c> 把非对象一律当成「没有字段的调用」。</summary>
    [Fact]
    public void FromObjectTreatsAnythingButAnObjectAsACallWithoutFields()
    {
        foreach (var input in new object?[] { null, "str", 42.0, true, new List<object?> { 1.0, 2.0 } })
        {
            var view = PartialArguments.FromObject(input);
            Assert.Empty(view.Keys());
            Assert.False(view.Has("0"));
            Assert.Null(view.Value("0"));
        }
    }

    /// <summary>
    /// 一比一 <c>:189</c>：<c>fromText</c> 的答案与「解析后再 <c>fromObject</c>」完全一致，并拒绝追加。
    /// </summary>
    /// <remarks>
    /// 上游逐档比对 <c>snapshotOf(fromText(text))</c> 与
    /// <c>snapshotOf(fromObject(JSON.parse(text)))</c>——这是本片**最重要的 oracle**：
    /// 两条独立路径必须给出同一个全量快照。
    /// </remarks>
    [Fact]
    public void FromTextAnswersExactlyLikeFromObjectOverTheParsedTextAndRefusesAppends()
    {
        foreach (var text in ClosedTexts)
        {
            var fromText = PartialArguments.FromText(text);
            var fromObject = PartialArguments.FromObject(ToJsonValue(text));

            AssertSameSnapshot(SnapshotOf(fromObject), SnapshotOf(fromText));
            Assert.Throws<InvalidOperationException>(() => fromText.Append(" "));
        }
    }

    /// <summary>一比一 <c>:196</c>：<c>fromText</c> 在被读时报告非法内容，并保留独立字段。</summary>
    [Fact]
    public void FromTextReportsInvalidContentsWhenReadAndRetainsIndependentFields()
    {
        foreach (var text in InvalidTexts)
        {
            Assert.True(SnapshotOf(PartialArguments.FromText(text)).Invalid);
        }

        var view = PartialArguments.FromText("{\"n\":1,\"b\":tru}");
        Assert.False(view.Invalid);
        Assert.Equal(1.0, view.Value("n"));
        Assert.True(view.Has("b"));
        Assert.True(view.Complete("b"));
        Assert.Null(view.Value("b"));
        Assert.True(view.Invalid);
        Assert.False(view.Complete("b"));
    }

    /// <summary>
    /// 一比一 <c>:207</c>：**没有读取器发问之前一个字符都不扫**。
    /// </summary>
    /// <remarks>
    /// 上游用 <c>spyOn(JSON,'parse')</c>；本仓断言 <see cref="PartialArguments.ParseCount"/>
    /// 在结构读取阶段保持为 0，只在 <c>Value</c> 被请求后才增加。
    /// </remarks>
    [Fact]
    public void ScansNothingUntilAReaderAsks()
    {
        var sealedView = PartialArguments.FromText("{\"todos\":[1],\"n\":2}");
        var streaming = new PartialArguments();
        Assert.False(AppendAndRefresh(streaming, "{\"todos\":[1],"));
        Assert.False(AppendAndRefresh(streaming, "\"n\":2}"));
        Assert.Equal(0, sealedView.ParseCount);
        Assert.Equal(0, streaming.ParseCount);

        Assert.Equal(["todos", "n"], sealedView.Keys());
        Assert.True(sealedView.Has("todos"));
        Assert.True(sealedView.Complete("todos"));
        Assert.False(sealedView.Invalid);
        Assert.Equal(["todos", "n"], streaming.Keys());
        Assert.True(streaming.Has("todos"));
        Assert.True(streaming.Complete("todos"));
        Assert.Equal(0, sealedView.ParseCount);
        Assert.Equal(0, streaming.ParseCount);

        AssertDeepJson(new List<object?> { 1.0 }, streaming.Value("todos"));
        Assert.Equal(1, streaming.ParseCount);

        var todos = streaming.Value("todos");
        Assert.Same(todos, streaming.Value("todos"));
        Assert.Equal(1, streaming.ParseCount);

        Assert.Equal(2.0, streaming.Value("n"));
        Assert.Equal(2, streaming.ParseCount);
    }

    /// <summary>把一个 JSON 文本解析成 <c>object?</c>（测试侧 oracle 用）。</summary>
    private static object? ToJsonValue(string text)
    {
        using var document = JsonDocument.Parse(text);
        return Convert(document.RootElement);
    }

    private static object? Convert(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Object => element.EnumerateObject()
            .ToDictionary(p => p.Name, p => Convert(p.Value), StringComparer.Ordinal),
        JsonValueKind.Array => element.EnumerateArray().Select(Convert).ToList(),
        JsonValueKind.String => element.GetString(),
        JsonValueKind.Number => element.GetDouble(),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        _ => null,
    };

    // ══════════════════════════════════════════════════════════════════════
    //  settlement（4 条）
    // ══════════════════════════════════════════════════════════════════════

    /// <summary>一比一 <c>:250</c>：相符的片段封存时不拼接，且保留先前读到的值。</summary>
    [Fact]
    public void SealsMatchingChunksWithoutJoiningAndRetainsPreviouslyReadValues()
    {
        var view = new PartialArguments();
        view.Append("{\"command\":\"a\\u4e");
        Assert.Equal("a", view.Text("command"));
        Assert.Equal(1, view.StringLength("command"));
        Assert.Equal("a", view.TextPrefix("command", 2));
        Assert.False(view.Complete("command"));

        view.Append("2d\",\"todos\":[1]}");
        var todos = view.Value("todos");
        AssertDeepJson(new List<object?> { 1.0 }, todos);

        const string FinalText = "{\"command\":\"a\\u4e2d\",\"todos\":[1]}";
        var settled = view.Settle(FinalText);

        Assert.Same(view, settled);
        Assert.Equal(PartialArguments.FromText(FinalText), view);
        Assert.Equal("a中", view.Text("command"));
        Assert.Equal(2, view.StringLength("command"));
        Assert.Equal("a中", view.TextPrefix("command", 2));
        Assert.True(view.Complete("command"));
        Assert.Same(todos, view.Value("todos"));
        Assert.True(view.Closed());
        Assert.False(view.Invalid);
        Assert.True(view.Refresh());
        Assert.False(view.Refresh());
        Assert.Same(view, view.Settle(FinalText));
        Assert.Throws<InvalidOperationException>(() => view.Append(" "));
    }

    /// <summary>一比一 <c>:290</c>：相符的**未读容器**在 settle 之后仍然不解析。</summary>
    [Fact]
    public void LeavesMatchingUnreadContainersUnparsedUntilRequestedAfterSettlement()
    {
        var view = Streamed("{\"items\":", "[1,2]}");
        Assert.Same(view, view.Settle("{\"items\":[1,2]}"));
        Assert.Equal(["items"], view.Keys());
        Assert.True(view.Has("items"));
        Assert.True(view.Complete("items"));
        Assert.Equal(0, view.ParseCount);

        AssertDeepJson(new List<object?> { 1.0, 2.0 }, view.Value("items"));
        Assert.Equal(1, view.ParseCount);
    }

    /// <summary>一比一 <c>:304</c> 的 <c>it.each</c>（3 档）：冲突／缺失／重复增量时改用权威文本。</summary>
    [Fact]
    public void UsesFinalTextAfterConflictingDeltasWithoutChangingTheStreamingView()
    {
        (string[] Tail, string FinalText, string Before, string After)[] cases =
        [
            (["x\"}"], "{\"a\":\"y\"}", "x", "y"),
            (["x"], "{\"a\":\"xy\"}", "x", "xy"),
            (["x", "x\"}"], "{\"a\":\"x\"}", "xx", "x"),
        ];

        foreach (var (tail, finalText, before, after) in cases)
        {
            var view = new PartialArguments();
            view.Append("{\"a\":\"");
            Assert.Equal(string.Empty, view.Text("a"));
            Assert.Equal(string.Empty, view.TextPrefix("a", 1));
            foreach (var chunk in tail)
            {
                view.Append(chunk);
            }

            Assert.Equal(before, view.Text("a"));

            var original = Streamed([.. new[] { "{\"a\":\"" }, .. tail]);
            var settled = view.Settle(finalText);

            Assert.NotSame(view, settled);
            Assert.Equal(PartialArguments.FromText(finalText), settled);
            Assert.Equal(after, settled.Text("a"));
            Assert.Equal(after.Length, settled.StringLength("a"));
            Assert.True(settled.Closed());
            Assert.False(settled.Refresh());
            Assert.Equal(original, view);
            Assert.Equal(before, view.Text("a"));
            Assert.True(view.Refresh());
            Assert.False(view.Refresh());
            Assert.Null(Record.Exception(() => view.Append(" ")));
            Assert.Throws<InvalidOperationException>(() => settled.Append(" "));
        }
    }

    /// <summary>一比一 <c>:327</c>：非法的读取器缓存不会被带进修正后的权威文本。</summary>
    [Fact]
    public void DoesNotCarryAnInvalidReaderCacheIntoCorrectedAuthoritativeText()
    {
        var view = Streamed("{\"a\":\"ab\\q\"}");
        Assert.Equal("ab", view.Text("a"));
        Assert.True(view.Invalid);

        var settled = view.Settle("{\"a\":\"ab\\n\"}");
        Assert.NotSame(view, settled);
        Assert.Equal("ab\n", settled.Text("a"));
        Assert.True(settled.Complete("a"));
        Assert.False(settled.Invalid);
        Assert.Equal("ab", view.Text("a"));
        Assert.True(view.Invalid);
    }

    /// <summary>一比一 <c>:338</c>：空文本封存；对象支撑的视图改用权威文本。</summary>
    [Fact]
    public void SealsEmptyTextAndUsesAuthoritativeTextForAnObjectBackedView()
    {
        var empty = Streamed(string.Empty, string.Empty);
        Assert.Same(empty, empty.Settle(string.Empty));
        Assert.True(empty.Closed());
        Assert.Empty(empty.Keys());
        Assert.Equal(PartialArguments.FromText(string.Empty), empty);
        Assert.Throws<InvalidOperationException>(() => empty.Append("{}"));

        var objectView = PartialArguments.FromObject(new Dictionary<string, object?> { ["a"] = "old" });
        var settled = objectView.Settle("{\"a\":\"new\"}");
        Assert.NotSame(objectView, settled);
        Assert.Equal("new", settled.Text("a"));
        Assert.Equal("old", objectView.Text("a"));
    }

    // ══════════════════════════════════════════════════════════════════════
    //  structural equality（3 条）
    // ══════════════════════════════════════════════════════════════════════

    /// <summary>一比一 <c>:358</c>：只按来源比较两个视图，无论各自读到多远。</summary>
    [Fact]
    public void ComparesTwoViewsByTheirSourceAloneHoweverFarEachHasBeenRead()
    {
        foreach (var text in ClosedTexts.Concat(InvalidTexts))
        {
            var read = PartialArguments.FromText(text);
            SnapshotOf(read);
            var fresh = PartialArguments.FromText(text);
            Assert.Equal(fresh, read);
            Assert.Equal(read, fresh);

            var eager = new PartialArguments();
            SnapshotOf(eager, fresh.Keys());
            eager.Append(text);
            var untouched = new PartialArguments();
            untouched.Append(text);
            Assert.Equal(untouched, eager);
        }

        var source = new Dictionary<string, object?> { ["file_path"] = "src/a.ts", ["n"] = 1.0 };
        var readObject = PartialArguments.FromObject(source);
        SnapshotOf(readObject);
        Assert.Equal(PartialArguments.FromObject(source), readObject);
    }

    /// <summary>一比一 <c>:381</c>：即使每个读取器答案一致，流式视图也与同文本的封存视图不同。</summary>
    [Fact]
    public void DistinguishesAStreamingViewFromASealedViewOfTheSameText()
    {
        const string Text = "{\"file_path\":\"src/a.ts\",\"content\":\"a\\nb\",\"n\":1,\"todos\":[{\"content\":\"x\"}]}";
        var sealedView = PartialArguments.FromText(Text);
        var streaming = Streamed([.. Slices(Text, SeededSizes(3))]);

        Assert.NotEqual(sealedView, streaming);

        var answers = SnapshotOf(streaming);
        var expected = SnapshotOf(sealedView);
        Assert.True(answers.Closed);
        AssertSameSnapshot(expected with { Closed = expected.Closed }, answers);
    }

    /// <summary>一比一 <c>:392</c>：不同来源的视图不相等。</summary>
    [Fact]
    public void DistinguishesViewsOfDifferentSources()
    {
        Assert.NotEqual(PartialArguments.FromText("{\"a\":2}"), PartialArguments.FromText("{\"a\":1}"));
        Assert.NotEqual(PartialArguments.FromText("{\"a\":1} "), PartialArguments.FromText("{\"a\":1}"));
        Assert.NotEqual(
            PartialArguments.FromObject(new Dictionary<string, object?> { ["a"] = 2.0 }),
            PartialArguments.FromObject(new Dictionary<string, object?> { ["a"] = 1.0 }));
        Assert.NotEqual(PartialArguments.Empty, PartialArguments.FromText("{}"));
    }

    // ══════════════════════════════════════════════════════════════════════
    //  streaming readers（7 条）
    // ══════════════════════════════════════════════════════════════════════

    /// <summary>一比一 <c>:398</c>：区分打开的字符串、闭合的字符串、待定的值、闭合的值与缺席的键。</summary>
    [Fact]
    public void DistinguishesOpenStringClosedStringPendingValueClosedValueAndAbsentKey()
    {
        var view = new PartialArguments();
        view.Append("{\"file_path\":\"ab");
        Assert.Equal(["file_path"], view.Keys());
        Assert.True(view.Has("file_path"));
        Assert.False(view.Complete("file_path"));
        Assert.Equal(2, view.StringLength("file_path"));
        Assert.Equal("ab", view.Text("file_path"));
        Assert.Null(view.Value("file_path"));

        view.Append("\",\"content\":\"xy");
        Assert.True(view.Complete("file_path"));
        Assert.Equal("ab", view.Text("file_path"));
        Assert.False(view.Complete("content"));
        Assert.Equal(2, view.StringLength("content"));
        Assert.Equal("xy", view.Text("content"));

        view.Append("\",\"n\":12");
        Assert.Equal(["file_path", "content", "n"], view.Keys());
        Assert.True(view.Has("n"));
        Assert.False(view.Complete("n"));
        Assert.Null(view.Value("n"));
        Assert.Null(view.StringLength("n"));
        Assert.Null(view.Text("n"));

        view.Append("}");
        Assert.True(view.Complete("n"));
        Assert.Equal(12.0, view.Value("n"));
        Assert.False(view.Has("missing"));
        Assert.False(view.Complete("missing"));
        Assert.Null(view.StringLength("missing"));
        Assert.Null(view.Text("missing"));
        Assert.Null(view.Value("missing"));
        Assert.False(view.Invalid);
    }

    /// <summary>一比一 <c>:437</c>：报出一个已完成对象的每个顶层字段。</summary>
    [Fact]
    public void ReportsEveryTopLevelFieldOfAFinishedObject()
    {
        var view = Streamed(
            "{\"file_path\":\"src/a.ts\",\"content\":\"hello\",\"n\":1,\"o\":{\"file_path\":\"inner\"},\"a\":[1,2]}");

        Assert.Equal(["file_path", "content", "n", "o", "a"], view.Keys());
        Assert.Equal("src/a.ts", view.Text("file_path"));
        Assert.Equal(8, view.StringLength("file_path"));
        Assert.Equal(5, view.StringLength("content"));
        Assert.Equal(1.0, view.Value("n"));
        AssertDeepJson(new Dictionary<string, object?> { ["file_path"] = "inner" }, view.Value("o"));
        AssertDeepJson(new List<object?> { 1.0, 2.0 }, view.Value("a"));
        Assert.Null(view.Text("o"));
        Assert.Null(view.Value("file_path"));
        foreach (var key in view.Keys())
        {
            Assert.True(view.Complete(key));
        }

        Assert.False(view.Invalid);
    }

    /// <summary>一比一 <c>:451</c>：把 <c>__proto__</c> 与 <c>Object.prototype</c> 成员名当普通键。</summary>
    [Fact]
    public void TreatsProtoAndObjectPrototypeMemberNamesAsOrdinaryKeys()
    {
        var flat = Streamed("{\"__proto__\":\"x\",\"constructor\":\"c\",\"a\":1}");
        Assert.Equal(["__proto__", "constructor", "a"], flat.Keys());
        Assert.True(flat.Has("__proto__"));
        Assert.Equal("x", flat.Text("__proto__"));
        Assert.Equal("c", flat.Text("constructor"));
        Assert.Equal(1.0, flat.Value("a"));

        var nested = Streamed("{\"__proto__\":{\"polluted\":true}}");
        Assert.Equal(["__proto__"], nested.Keys());
        AssertDeepJson(
            new Dictionary<string, object?> { ["polluted"] = true },
            nested.Value("__proto__"));

        var parsed = PartialArguments.FromObject(ToJsonValue("{\"__proto__\":{\"polluted\":true}}"));
        Assert.Equal(["__proto__"], parsed.Keys());
        AssertDeepJson(
            new Dictionary<string, object?> { ["polluted"] = true },
            parsed.Value("__proto__"));
    }

    /// <summary>一比一 <c>:466</c>：数字与字面量在逗号、空白或闭括号结束它们时报出。</summary>
    [Fact]
    public void ReportsNumbersAndLiteralsOnceADelimiterEndsThem()
    {
        var byComma = Streamed("{\"n\":12.5,\"b\":true,\"z\":null,\"file_path\":\"p\"}");
        Assert.Equal(12.5, byComma.Value("n"));
        Assert.Equal(true, byComma.Value("b"));
        Assert.Null(byComma.Value("z"));
        Assert.True(byComma.Has("z"));
        Assert.True(byComma.Complete("z"));
        Assert.Equal("p", byComma.Text("file_path"));

        var byBrace = Streamed("{\"file_path\":\"p\",\"n\":-1e3}");
        Assert.Equal(-1000.0, byBrace.Value("n"));
        Assert.False(byBrace.Invalid);

        var byWhitespace = Streamed("{\"n\":1 ,\"file_path\":\"p\",\"m\":false\n}");
        Assert.Equal(1.0, byWhitespace.Value("n"));
        Assert.Equal(false, byWhitespace.Value("m"));
        Assert.False(byWhitespace.Invalid);
        Assert.Equal(1.0, Streamed("{\"n\":1 }").Value("n"));
    }

    /// <summary>一比一 <c>:485</c>：数字或字面量在分隔符到达前一直保持打开。</summary>
    [Fact]
    public void HoldsANumberOrLiteralOpenUntilItsDelimiterArrives()
    {
        var view = new PartialArguments();
        view.Append("{\"n\":12");
        Assert.True(view.Has("n"));
        Assert.False(view.Complete("n"));
        Assert.Null(view.Value("n"));

        view.Append(".5");
        Assert.Null(view.Value("n"));

        view.Append(",");
        Assert.True(view.Complete("n"));
        Assert.Equal(12.5, view.Value("n"));

        view.Append("\"t\":tru");
        Assert.Null(view.Value("t"));

        view.Append("e}");
        Assert.Equal(true, view.Value("t"));
        Assert.False(view.Invalid);
    }

    /// <summary>一比一 <c>:505</c>：嵌套值在配对的括号闭合时解析，忽略嵌套字符串里的括号与转义。</summary>
    [Fact]
    public void ParsesANestedValueWhenItsMatchingBracketCloses()
    {
        var view = new PartialArguments();
        view.Append("{\"todos\":[{\"content\":\"x}\"},{\"content\":\"]\\\"\\\\\"},[[]],{\"deep\":{\"a\":[1,{\"b\":\"}\"}]}}");
        Assert.True(view.Has("todos"));
        Assert.False(view.Complete("todos"));
        Assert.Null(view.Value("todos"));
        Assert.False(view.Has("content"));

        view.Append("]");
        Assert.True(view.Complete("todos"));
        AssertDeepJson(
            new List<object?>
            {
                new Dictionary<string, object?> { ["content"] = "x}" },
                new Dictionary<string, object?> { ["content"] = "]\"" + "\\" },
                new List<object?> { new List<object?>() },
                new Dictionary<string, object?>
                {
                    ["deep"] = new Dictionary<string, object?>
                    {
                        ["a"] = new List<object?>
                        {
                            1.0,
                            new Dictionary<string, object?> { ["b"] = "}" },
                        },
                    },
                },
            },
            view.Value("todos"));

        view.Append(",\"file_path\":\"y\"}");
        Assert.Equal(["todos", "file_path"], view.Keys());
        Assert.Equal("y", view.Text("file_path"));
        Assert.False(view.Invalid);
    }

    /// <summary>一比一 <c>:521</c>：字符串里被转义的引号、反斜杠与括号按已解码长度与文本报出。</summary>
    [Fact]
    public void ReportsAStringWhoseQuotesBackslashesAndBracesAreEscapedByDecodedLengthAndText()
    {
        var view = Streamed("{\"skip\":\"a\\\"}{b\\\\\",\"file_path\":\"x\"}");
        Assert.Equal(6, view.StringLength("skip"));
        Assert.Equal("a\"}{b\\", view.Text("skip"));
        Assert.Equal("x", view.Text("file_path"));
        Assert.False(view.Invalid);
    }

    // ══════════════════════════════════════════════════════════════════════
    //  escapes（5 条）
    // ══════════════════════════════════════════════════════════════════════

    /// <summary>一比一 <c>:532</c> 的 <c>it.each</c>（3 档）：被切开的转义留在它自己的字符串字段里。</summary>
    [Fact]
    public void KeepsASplitEscapeInsideItsStringField()
    {
        (string Head, string Tail, string Expected)[] cases =
        [
            // head 末尾是两个反斜杠、tail 开头是 \" ⇒ 合起来 \\\" 在 JSON 里是 \ 加 "
            ("{\"command\":\"a\\\\", "\\\"b\",\"later\":\"ok\"}", "a\\\"b"),
            // head 末尾两个反斜杠、tail 开头两个反斜杠 ⇒ 四个反斜杠在 JSON 里是两个 \
            ("{\"command\":\"a\\\\", "\\\\\",\"later\":\"ok\"}", "a\\\\"),
            ("{\"command\":\"a\\u00", "22b\",\"later\":\"ok\"}", "a\"b"),
        ];

        foreach (var (head, tail, expected) in cases)
        {
            var view = new PartialArguments();
            view.Append(head);
            Assert.Equal(["command"], view.Keys());
            Assert.False(view.Complete("command"));
            Assert.False(view.Has("later"));

            view.Text("command");
            view.StringLength("command");

            view.Append(tail);
            Assert.Equal(["command", "later"], view.Keys());
            Assert.True(view.Complete("command"));
            Assert.Equal(expected, view.Text("command"));
            Assert.Equal(expected.Length, view.StringLength("command"));
            Assert.Equal("ok", view.Text("later"));
            Assert.False(view.Invalid);
        }
    }

    /// <summary>一比一 <c>:557</c>：逐字符分块时，未读容器里的转义嵌套引号仍留在容器内。</summary>
    [Fact]
    public void KeepsEscapedNestedQuotesInsideAnUnreadContainerAcrossOneCharacterChunks()
    {
        const string Text = "{\"items\":[\"a\\\\\\\"b\",\"a\\\\\\\\\",\"\\u0022\"],\"later\":\"ok\"}";
        var view = new PartialArguments();
        foreach (var chunk in Text)
        {
            view.Append(chunk.ToString());
            view.Keys();
        }

        Assert.Equal(["items", "later"], view.Keys());
        Assert.True(view.Complete("items"));
        Assert.Equal("ok", view.Text("later"));
        AssertDeepJson(new List<object?> { "a\\\"b", "a\\\\", "\"" }, view.Value("items"));
        Assert.False(view.Invalid);
    }

    /// <summary>一比一 <c>:570</c>：解码每一个简单转义。</summary>
    [Fact]
    public void DecodesEverySimpleEscape()
    {
        var view = Streamed("{\"file_path\":\"\\\"\\\\\\/\\b\\f\\n\\r\\t\"}");
        Assert.Equal(8, view.StringLength("file_path"));
        Assert.Equal("\"\\/\b\f\n\r\t", view.Text("file_path"));
    }

    /// <summary>一比一 <c>:576</c>：解码 <c>\uXXXX</c> 的两种十六进制写法。</summary>
    [Fact]
    public void DecodesUnicodeEscapesInEitherHexCase()
    {
        var view = Streamed("{\"file_path\":\"\\u4E2D\\u00e9\"}");
        Assert.Equal(2, view.StringLength("file_path"));
        Assert.Equal("中é", view.Text("file_path"));
    }

    /// <summary>一比一 <c>:582</c>：跨追加切开的 <c>\uXXXX</c>，先前读过或读得晚都解对。</summary>
    [Fact]
    public void DecodesUnicodeEscapeSplitAcrossAppendsWhetherReadBeforeOrAfter()
    {
        string[][] chunkings =
        [
            ["{\"file_path\":\"\\u4e", "2d\"}"],
            ["{\"file_path\":\"\\", "u", "4", "e2", "d\"}"],
        ];

        foreach (var chunks in chunkings)
        {
            var lazy = Streamed(chunks);
            Assert.Equal("中", lazy.Text("file_path"));
            Assert.Equal(1, lazy.StringLength("file_path"));

            var eager = new PartialArguments();
            Assert.Null(eager.Text("file_path"));
            foreach (var chunk in chunks)
            {
                AppendAndRefresh(eager, chunk);
            }

            Assert.Equal("中", eager.Text("file_path"));
            Assert.Equal(1, eager.StringLength("file_path"));
        }
    }

    /// <summary>一比一 <c>:596</c>：两个 <c>\u</c> 转义构成的代理对解成一个码点、计两个 UTF-16 单元。</summary>
    [Fact]
    public void DecodesASurrogatePairOfTwoUnicodeEscapesIntoOneCodePoint()
    {
        var view = new PartialArguments();
        view.Append("{\"file_path\":\"\\ud83d");
        Assert.Equal("\ud83d", view.Text("file_path"));
        Assert.Equal(1, view.StringLength("file_path"));

        view.Append("\\ude00\"}");
        Assert.Equal("😀", view.Text("file_path"));
        Assert.Equal(2, view.StringLength("file_path"));

        Assert.Equal(3, PartialArguments.FromText("{\"content\":\"\\u00e9\\ud83d\\ude00\"}").StringLength("content"));
    }

    // ══════════════════════════════════════════════════════════════════════
    //  lazy text reads（4 条）
    // ══════════════════════════════════════════════════════════════════════

    /// <summary>一比一 <c>:612</c>：首次读取时解码流式前缀（含完整转义），之后保持最新。</summary>
    [Fact]
    public void DecodesTheStreamedPrefixOnFirstReadThenKeepsItCurrent()
    {
        var view = new PartialArguments();
        view.Append("{\"file_path\":\"a\\n\\u4e2d\\\"x");
        Assert.Equal("a\n中\"x", view.Text("file_path"));
        Assert.Equal(5, view.StringLength("file_path"));

        view.Append("y\"}");
        Assert.Equal("a\n中\"xy", view.Text("file_path"));
        Assert.True(view.Complete("file_path"));
    }

    /// <summary>一比一 <c>:626</c> 的 <c>it.each</c>（3 档）：首次读取时丢掉还在飞行的转义，随后补齐。</summary>
    [Fact]
    public void DropsAnEscapeStillInFlightFromTheFirstRead()
    {
        (string Head, string Tail, string Decoded)[] cases =
        [
            ("{\"file_path\":\"a\\", "n\"}", "a\n"),
            ("{\"file_path\":\"a\\u", "4e2d\"}", "a中"),
            ("{\"file_path\":\"a\\u4e", "2d\"}", "a中"),
        ];

        foreach (var (head, tail, decoded) in cases)
        {
            var view = new PartialArguments();
            view.Append(head);
            Assert.Equal(decoded[..1], view.Text("file_path"));
            Assert.Equal(1, view.StringLength("file_path"));

            view.Append(tail);
            Assert.Equal(decoded, view.Text("file_path"));
            Assert.Equal(decoded.Length, view.StringLength("file_path"));
            Assert.True(view.Complete("file_path"));
        }
    }

    /// <summary>一比一 <c>:648</c>：闭合的字符串在首次读取时一步解码。</summary>
    [Fact]
    public void DecodesAClosedStringInOneStepOnFirstRead()
    {
        var view = PartialArguments.FromText("{\"file_path\":\"a\\n\\u4e2d\\ud83d\\ude00\"}");
        Assert.Equal("a\n中😀", view.Text("file_path"));
        Assert.Equal("a\n中😀", view.Text("file_path"));
        Assert.Equal(5, view.StringLength("file_path"));
    }

    /// <summary>一比一 <c>:657</c>：非法简单转义之前的前缀，无论首次读取在失败前、中、后都一致。</summary>
    [Fact]
    public void ReturnsThePrefixBeforeAnInvalidSimpleEscape()
    {
        const string Text = "{\"file_path\":\"ab\\q\"}";

        var lazy = PartialArguments.FromText(Text);
        Assert.Equal("ab", lazy.Text("file_path"));
        Assert.Equal(2, lazy.StringLength("file_path"));
        Assert.True(lazy.Invalid);
        Assert.False(lazy.Complete("file_path"));

        var readBeforeKey = new PartialArguments();
        Assert.Null(readBeforeKey.Text("file_path"));
        Assert.True(AppendAndRefresh(readBeforeKey, Text));
        Assert.Equal("ab", readBeforeKey.Text("file_path"));
        Assert.Equal(2, readBeforeKey.StringLength("file_path"));

        var readMidString = new PartialArguments();
        readMidString.Append("{\"file_path\":\"a");
        Assert.Equal("a", readMidString.Text("file_path"));
        Assert.True(AppendAndRefresh(readMidString, "b\\q\"}"));
        Assert.Equal("ab", readMidString.Text("file_path"));
        Assert.Equal(2, readMidString.StringLength("file_path"));
        Assert.True(readMidString.Invalid);
    }

    /// <summary>一比一 <c>:678</c>：非法 unicode 转义之前的前缀，与失败前读取一致。</summary>
    [Fact]
    public void ReturnsThePrefixBeforeAnInvalidUnicodeEscape()
    {
        var lazy = PartialArguments.FromText("{\"file_path\":\"ab\\u12G4\"}");
        Assert.False(lazy.Invalid);
        Assert.Equal("ab", lazy.Text("file_path"));
        Assert.True(lazy.Invalid);
        Assert.Equal(2, lazy.StringLength("file_path"));
        Assert.False(lazy.Complete("file_path"));

        var eager = new PartialArguments();
        Assert.Null(eager.Text("file_path"));
        eager.Append("{\"file_path\":\"ab\\u12G4\"}");
        Assert.False(eager.Invalid);
        Assert.Equal("ab", eager.Text("file_path"));
        Assert.True(eager.Invalid);
        Assert.Equal(2, eager.StringLength("file_path"));
    }

    // ══════════════════════════════════════════════════════════════════════
    //  keys and whitespace（5 条）
    // ══════════════════════════════════════════════════════════════════════

    /// <summary>一比一 <c>:681</c>：转义的键与它解码后的名字匹配。</summary>
    [Fact]
    public void MatchesAnEscapedKeyAgainstItsDecodedName()
    {
        var view = Streamed("{\"file\\u005fpath\":\"x\",\"a\\\"b\":\"v\"}");
        Assert.Equal(["file_path", "a\"b"], view.Keys());
        Assert.Equal("x", view.Text("file_path"));
        Assert.Equal("v", view.Text("a\"b"));
    }

    /// <summary>一比一 <c>:688</c>：接受每个结构 token 周围的 JSON 空白。</summary>
    [Fact]
    public void AcceptsJsonWhitespaceAroundEveryStructuralToken()
    {
        var view = Streamed(" \n{\t\"file_path\"\r:\n\"x\"\t,\r\"content\" : \"y\" ,\n\"n\" : 1 ,\t\"o\" : { \"k\" : [ 1 ] } \n}\r\n");
        Assert.Equal(["file_path", "content", "n", "o"], view.Keys());
        Assert.Equal("x", view.Text("file_path"));
        Assert.Equal("y", view.Text("content"));
        Assert.Equal(1.0, view.Value("n"));
        AssertDeepJson(new Dictionary<string, object?> { ["k"] = new List<object?> { 1.0 } }, view.Value("o"));
        Assert.False(view.Invalid);
    }

    /// <summary>一比一 <c>:699</c>：接受空对象与闭合后的尾随空白，但闭合后不许有别的东西。</summary>
    [Fact]
    public void AcceptsAnEmptyObjectAndTrailingWhitespaceButNothingElseAfterTheClose()
    {
        foreach (var text in new[] { "{}", "{ \n}", "{\"a\":1} \n\t\r", string.Empty })
        {
            var view = PartialArguments.FromText(text);
            Assert.False(view.Invalid);
            Assert.False(view.Has("b"));
        }

        Assert.True(PartialArguments.FromText("{} x").Invalid);
        Assert.True(PartialArguments.FromText("{\"file_path\":\"x\"}}").Invalid);
        Assert.Equal("x", PartialArguments.FromText("{\"file_path\":\"x\"}}").Text("file_path"));
    }

    /// <summary>一比一 <c>:712</c>：外层闭括号到达时流式对象报闭合。</summary>
    [Fact]
    public void ReportsAStreamingObjectClosedWhenItsOuterClosingBraceArrives()
    {
        var view = new PartialArguments();
        Assert.False(view.Closed());
        view.Append("{\"a\":1,\"b\":\"x");
        Assert.False(view.Closed());
        view.Append("\"}");
        Assert.True(view.Closed());
        view.Append(" \n");
        Assert.True(view.Closed());
        Assert.False(view.Invalid);
        Assert.True(Streamed("{}").Closed());

        var broken = new PartialArguments();
        broken.Append("{\"a\":tru");
        Assert.False(broken.Closed());
        broken.Append("}");
        Assert.True(broken.Closed());
        Assert.False(broken.Invalid);
        Assert.Null(broken.Value("a"));
        Assert.True(broken.Invalid);
    }

    /// <summary>一比一 <c>:732</c>：重复的键替换早先的条目，但不重复这个键。</summary>
    [Fact]
    public void LetsARepeatedKeyReplaceTheEarlierEntryWithoutRepeatingTheKey()
    {
        var view = new PartialArguments();
        view.Append("{\"file_path\":\"a\",");
        Assert.Equal("a", view.Text("file_path"));

        view.Append("\"file_path\":\"");
        Assert.Equal(["file_path"], view.Keys());
        Assert.Equal(string.Empty, view.Text("file_path"));
        Assert.False(view.Complete("file_path"));

        view.Append("bc\",");
        Assert.Equal("bc", view.Text("file_path"));

        view.Append("\"file_path\":[1],");
        AssertDeepJson(new List<object?> { 1.0 }, view.Value("file_path"));
        Assert.Null(view.Text("file_path"));
        Assert.Null(view.StringLength("file_path"));

        view.Append("\"file_path\":\"d\"}");
        Assert.Equal("d", view.Text("file_path"));
        Assert.Null(view.Value("file_path"));
        Assert.Equal(["file_path"], view.Keys());
        Assert.False(view.Invalid);
    }

    // ══════════════════════════════════════════════════════════════════════
    //  fragmentation（2 条）
    // ══════════════════════════════════════════════════════════════════════

    /// <summary>一比一 <c>:759</c>：逐字符、按种子分片、整体惰性三种扫描给出同一个快照。</summary>
    [Fact]
    public void AnswersTheSameWhetherScannedPerCharacterPerSeededSliceOrLazilyAsAWhole()
    {
        foreach (var text in ClosedTexts.Concat(InvalidTexts))
        {
            var chunkings = new List<List<string>> { text.Select(c => c.ToString()).ToList() };
            for (var seed = 1u; seed <= 8; seed += 1)
            {
                chunkings.Add(Slices(text, SeededSizes(seed)));
            }

            // ⚠️ expected 只算一次（在 chunkings 之前），并且**冻结**：
            // 上游 `expectedByText` 在建表时就固定下来。非法文本的 invalidAt 是「读内容时才置」
            // 的懒状态；若每轮重算，expected 会随着自己那次读取而改变 complete 的答案，
            // 而流式视图那份是在更晚的时点读的 ⇒ 两边永远对不上。
            var expected = SnapshotOf(PartialArguments.FromText(text));
            foreach (var chunks in chunkings)
            {
                var eager = new PartialArguments();
                SnapshotOf(eager, expected.Keys);
                foreach (var chunk in chunks)
                {
                    AppendAndRefresh(eager, chunk);
                }

                
                AssertSameSnapshot(expected, SnapshotOf(Streamed([.. chunks])));
            }
        }
    }

    /// <summary>一比一 <c>:775</c>：首次读取落在任意字符边界时，文本与长度保持一致。</summary>
    [Fact]
    public void KeepsTextAndLengthConsistentWhenTheFirstReadLandsAtAnyCharacterBoundary()
    {
        foreach (var text in ClosedTexts.Concat(InvalidTexts))
        {
                var expected = SnapshotOf(PartialArguments.FromText(text));
            for (var cut = 0; cut <= text.Length; cut += 1)
            {
                var view = new PartialArguments();
                view.Append(text[..cut]);
                var midway = SnapshotOf(view, expected.Keys);

                foreach (var (_, field) in midway.Fields)
                {
                    if (field.Text is not null)
                    {
                        Assert.Equal(field.Text.Length, field.Length);
                        Assert.Equal(field.Text[..Math.Min(4, field.Text.Length)], field.Prefix);
                        Assert.Equal(field.Text.Length > 4, field.Exceeds);
                    }
                }

                view.Append(text[cut..]);
                AssertSameSnapshot(expected, SnapshotOf(view, expected.Keys));
            }
        }
    }

    // ══════════════════════════════════════════════════════════════════════
    //  change detection（19 条）
    // ══════════════════════════════════════════════════════════════════════

    /// <summary>一比一 <c>:792</c>：封存刷新时公布后来内容读取发现的完整性错误。</summary>
    [Fact]
    public void PublishesACompletionErrorDiscoveredByALaterContentReadDuringSealedRefresh()
    {
        var view = Streamed("{\"a\":\"ab\"");
        Assert.True(view.Complete("a"));
        Assert.Equal("ab", view.Text("a"));

        view.Append(",\"a\":\"ab\\q\"}");
        view.Settle("{\"a\":\"ab\",\"a\":\"ab\\q\"}");

        Assert.True(view.Refresh());
        Assert.False(view.Complete("a"));
        Assert.Equal("ab", view.Text("a"));
        Assert.False(view.Refresh());
    }

    /// <summary>一比一 <c>:805</c>：什么都没读时不报变化，首次读取时完整作答。</summary>
    [Fact]
    public void ReportsNoChangeWhileNothingHasBeenReadThenAnswersFullyOnTheFirstRead()
    {
        var view = new PartialArguments();
        Assert.False(AppendAndRefresh(view, "{\"file_path\":\"src/a.ts\",\"n\":1,"));
        Assert.False(AppendAndRefresh(view, "\"todos\":[1]}"));
        Assert.Equal(["file_path", "n", "todos"], view.Keys());
        Assert.Equal("src/a.ts", view.Text("file_path"));
        AssertDeepJson(new List<object?> { 1.0 }, view.Value("todos"));
    }

    /// <summary>一比一 <c>:813</c>：长度读取只在它向上取整的步进移动时报告。</summary>
    [Fact]
    public void ReportsALengthReadOnlyWhenItsRoundedUpStepMoves()
    {
        var view = new PartialArguments();
        view.Append("{\"content\":\"");
        Assert.Equal(0, view.StringLength("content", step: 1024));
        Assert.True(AppendAndRefresh(view, "a"));
        Assert.False(AppendAndRefresh(view, new string('a', 1022)));
        Assert.False(AppendAndRefresh(view, "a"));
        Assert.Equal(1024, view.StringLength("content", step: 1024));
        Assert.True(AppendAndRefresh(view, "a"));
        Assert.False(AppendAndRefresh(view, new string('a', 1023)));
        Assert.True(AppendAndRefresh(view, "a"));
        Assert.Equal(2049, view.StringLength("content", step: 1024));
        Assert.False(AppendAndRefresh(view, "\"}"));
    }

    /// <summary>一比一 <c>:827</c>：缺失、零与小数步进都取下限且至少为一。</summary>
    [Fact]
    public void TreatsAMissingZeroOrFractionalStepAsItsFloorOfAtLeastOne()
    {
        var perCharacter = new PartialArguments();
        perCharacter.Append("{\"c\":\"");
        perCharacter.StringLength("c");
        perCharacter.StringLength("c", step: 1);
        perCharacter.StringLength("c", step: 0);
        foreach (var c in "abc")
        {
            Assert.True(AppendAndRefresh(perCharacter, c.ToString()));
        }

        var byTwo = new PartialArguments();
        byTwo.Append("{\"c\":\"");
        byTwo.StringLength("c", step: 2);
        Assert.True(AppendAndRefresh(byTwo, "a"));
        Assert.False(AppendAndRefresh(byTwo, "b"));
        Assert.True(AppendAndRefresh(byTwo, "c"));
        Assert.False(AppendAndRefresh(byTwo, "d"));
    }

    /// <summary>一比一 <c>:845</c>：文本读取在每个已解码字符上报告，别处不报。</summary>
    [Fact]
    public void ReportsATextReadOnEveryDecodedCharacterAndNothingElse()
    {
        var view = new PartialArguments();
        view.Append("{\"description\":\"");
        Assert.Equal(string.Empty, view.Text("description"));
        foreach (var c in "hello")
        {
            Assert.True(AppendAndRefresh(view, c.ToString()));
        }

        Assert.False(AppendAndRefresh(view, "\\"));
        Assert.True(AppendAndRefresh(view, "n"));
        Assert.False(AppendAndRefresh(view, "\""));
        Assert.False(AppendAndRefresh(view, ",\"n\":1}"));
        Assert.Equal("hello\n", view.Text("description"));
    }

    /// <summary>一比一 <c>:859</c>：有界文本前缀在到达已解码上限后停止报告。</summary>
    [Fact]
    public void StopsReportingABoundedTextPrefixAfterItsDecodedLimit()
    {
        var view = new PartialArguments();
        view.Append("{\"command\":\"");
        Assert.Equal(string.Empty, view.TextPrefix("command", 4));
        Assert.True(AppendAndRefresh(view, "ab"));
        Assert.True(AppendAndRefresh(view, "cd"));
        Assert.Equal("abcd", view.TextPrefix("command", 4));
        Assert.False(AppendAndRefresh(view, "ef"));
        Assert.Equal("abcd", view.TextPrefix("command", 4));
        Assert.True(view.StringExceeds("command", 4));
        Assert.Equal("abcdef", view.Text("command"));
    }

    /// <summary>一比一 <c>:875</c>：延迟到达的片段在发布点一起求值。</summary>
    [Fact]
    public void EvaluatesDeferredFragmentsTogetherAtThePublicationPoint()
    {
        var view = new PartialArguments();
        view.Append("{\"content\":\"");
        Assert.Equal(0, view.StringLength("content", step: 4));
        view.Append("ab");
        view.Append("cd");
        Assert.True(view.Refresh());
        Assert.Equal(4, view.StringLength("content", step: 4));
        Assert.False(view.Refresh());
        view.Append("ef");
        Assert.True(view.Refresh());
        view.Append("gh");
        Assert.False(view.Refresh());
        Assert.Equal(8, view.StringLength("content", step: 4));
    }

    /// <summary>一比一 <c>:890</c>：跨 JSON 转义与已解析对象的有界前缀。</summary>
    [Fact]
    public void BoundsDecodedPrefixesAcrossJsonEscapesAndParsedObjects()
    {
        Assert.Equal("中", PartialArguments.FromText("{\"command\":\"\\u4e2d tail\"}").TextPrefix("command", 1));
        Assert.Null(PartialArguments.Empty.TextPrefix("missing", 4));
        Assert.Equal("a\n中\ud83d", PartialArguments.FromText("{\"command\":\"a\\n\\u4e2d😀z\"}").TextPrefix("command", 4));

        var sixChars = PartialArguments.FromObject(new Dictionary<string, object?> { ["command"] = "abcdef" });
        Assert.Equal("abc", sixChars.TextPrefix("command", 3));
        Assert.True(sixChars.StringExceeds("command", 3));
        Assert.False(sixChars.StringExceeds("command", 6));

        var number = PartialArguments.FromObject(new Dictionary<string, object?> { ["command"] = 1.0 });
        Assert.Null(number.TextPrefix("command", 3));
        Assert.False(number.StringExceeds("command", 3));
    }

    /// <summary>一比一 <c>:902</c>：跨切开的 unicode 转义与重复字段跟踪有界读取。</summary>
    [Fact]
    public void TracksBoundedReadsThroughSplitUnicodeEscapesAndRepeatedFields()
    {
        var view = new PartialArguments();
        (string? Prefix, bool Exceeds) Observe() => (view.TextPrefix("command", 1), view.StringExceeds("command", 1));

        Assert.Equal((null, false), Observe());

        (string Fragment, string? Prefix, bool Exceeds, bool Changed)[] steps =
        [
            ("{\"command\":\"\\ud83", string.Empty, false, true),
            ("d", "\ud83d", false, true),
            ("\\ude", "\ud83d", false, false),
            ("00", "\ud83d", true, true),
            ("x\"", "\ud83d", true, false),
            (",\"command\":\"", string.Empty, false, true),
            ("\\u4e", string.Empty, false, false),
            ("2d", "中", false, true),
            ("x\"", "中", true, true),
            (",\"command\":0}", null, false, true),
        ];

        foreach (var (fragment, prefix, exceeds, changed) in steps)
        {
            view.Append(fragment);
            Assert.Equal((prefix, exceeds), Observe());
            Assert.Equal(changed, view.Refresh());
            Assert.False(view.Refresh());
        }
    }

    /// <summary>一比一 <c>:930</c>：字段在开始时（字符串引号或另一个值的首字符）报 <c>has</c>。</summary>
    [Fact]
    public void ReportsAHasReadWhenTheFieldBegins()
    {
        var view = new PartialArguments();
        Assert.False(view.Has("x"));
        Assert.False(view.Has("y"));
        Assert.False(AppendAndRefresh(view, "{\"a\":1,\"x\""));
        Assert.False(AppendAndRefresh(view, ":"));
        Assert.True(AppendAndRefresh(view, "\""));
        Assert.False(AppendAndRefresh(view, "v\",\"y\":"));
        Assert.True(AppendAndRefresh(view, "1"));
        Assert.False(AppendAndRefresh(view, "}"));
    }

    /// <summary>一比一 <c>:945</c>：字符串闭合或值落地时报 <c>complete</c>。</summary>
    [Fact]
    public void ReportsACompleteReadWhenTheStringClosesOrTheValueLands()
    {
        var view = new PartialArguments();
        view.Append("{\"file_path\":\"a");
        Assert.False(view.Complete("file_path"));
        Assert.False(view.Complete("todos"));
        Assert.False(AppendAndRefresh(view, "b"));
        Assert.True(AppendAndRefresh(view, "\""));
        Assert.False(AppendAndRefresh(view, ",\"todos\":[1,"));
        Assert.True(AppendAndRefresh(view, "2]"));
        Assert.False(AppendAndRefresh(view, "}"));
    }

    /// <summary>一比一 <c>:959</c>：<c>value</c> 只在值落地时报告，嵌套文本流式期间不报。</summary>
    [Fact]
    public void ReportsAValueReadOnlyWhenTheValueLands()
    {
        var view = new PartialArguments();
        view.Append("{\"todos\":");
        Assert.Null(view.Value("todos"));
        Assert.False(AppendAndRefresh(view, "[{\"content\":\"x\""));
        Assert.False(AppendAndRefresh(view, "}"));
        Assert.True(AppendAndRefresh(view, "]"));
        AssertDeepJson(
            new List<object?> { new Dictionary<string, object?> { ["content"] = "x" } },
            view.Value("todos"));
        Assert.False(AppendAndRefresh(view, "}"));
    }

    /// <summary>一比一 <c>:973</c>：报空键与新键，不报重复键。</summary>
    [Fact]
    public void ReportsEmptyKeysAndNewKeysNotRepeatedKeys()
    {
        var view = new PartialArguments();
        Assert.Empty(view.Keys());
        Assert.True(AppendAndRefresh(view, "{\"\":\"x\""));
        Assert.False(AppendAndRefresh(view, ",\"\":\"y\""));
        Assert.False(AppendAndRefresh(view, ",\"b\""));
        Assert.True(AppendAndRefresh(view, ":1"));
        Assert.Equal([string.Empty, "b"], view.Keys());
    }

    /// <summary>一比一 <c>:987</c>：外层闭合或索引失败时报 <c>closed</c>。</summary>
    [Fact]
    public void ReportsAClosedReadWhenTheOuterObjectClosesOrIndexingFails()
    {
        var view = new PartialArguments();
        Assert.False(view.Closed());
        Assert.False(AppendAndRefresh(view, "{\"a\":1,\"b\":\"x\""));
        Assert.True(AppendAndRefresh(view, "}"));
        Assert.False(AppendAndRefresh(view, " "));

        var broken = new PartialArguments();
        Assert.False(broken.Closed());
        Assert.False(AppendAndRefresh(broken, "{\"a\":"));
        Assert.True(AppendAndRefresh(broken, "]"));
        Assert.True(broken.Closed());
        Assert.True(broken.Invalid);
        Assert.False(AppendAndRefresh(broken, "}"));
    }

    /// <summary>一比一 <c>:1010</c>：已观察到的文本变化一直挂起到刷新。</summary>
    [Fact]
    public void KeepsAnObservedTextChangePendingUntilRefresh()
    {
        var view = new PartialArguments();
        view.Append("{\"a\":\"");
        Assert.Equal(string.Empty, view.Text("a"));
        view.Append("xy");
        Assert.Equal("xy", view.Text("a"));
        Assert.True(view.Refresh());
        Assert.False(view.Refresh());
        view.Append("z");
        Assert.Equal("xyz", view.Text("a"));
        Assert.True(view.Refresh());
        Assert.False(view.Refresh());
    }

    /// <summary>一比一 <c>:1023</c>：多个读取器检视同一字段时变化保持一致挂起。</summary>
    [Fact]
    public void KeepsChangesPendingWhileSeveralReadersInspectTheSameField()
    {
        var view = new PartialArguments();
        view.Append("{\"command\":\"ab");
        (string? Text, string? Prefix, bool Exceeds) Observe() =>
            (view.Text("command"), view.TextPrefix("command", 3), view.StringExceeds("command", 3));

        Assert.Equal(("ab", "ab", false), Observe());
        view.Append("cd");
        Assert.Equal(("abcd", "abc", true), Observe());
        Assert.Equal(4, view.StringLength("command", step: 4));
        Assert.True(view.Refresh());
        Assert.False(view.Refresh());
        view.Append("e");
        Assert.Equal(("abcde", "abc", true), Observe());
        Assert.Equal(5, view.StringLength("command", step: 4));
        Assert.True(view.Refresh());
        Assert.False(view.Refresh());
    }

    /// <summary>一比一 <c>:1045</c>：长度观察按步进与偏移各自独立，直到刷新。</summary>
    [Fact]
    public void KeepsLengthObservationsIndependentByStepAndOffsetUntilRefresh()
    {
        var view = new PartialArguments();
        view.Append("{\"content\":\"a");
        int?[] Observe() =>
        [
            view.StringLength("content", step: 4),
            view.StringLength("content", step: 4, offset: 2),
            view.StringLength("content", step: 8),
        ];

        Assert.Equal([1, 1, 1], Observe());

        (string Fragment, int Length, bool Changed)[] steps =
        [
            ("b", 2, false),
            ("c", 3, true),
            ("d", 4, false),
            ("e", 5, true),
            ("fgh", 8, true),
            ("i", 9, true),
        ];

        foreach (var (fragment, length, changed) in steps)
        {
            view.Append(fragment);
            Assert.Equal([length, length, length], Observe());
            Assert.Equal(changed, view.Refresh());
            Assert.False(view.Refresh());
        }
    }

    /// <summary>一比一 <c>:1071</c>：结构失败后忽略后续文本，并保留非法的字符串前缀。</summary>
    [Fact]
    public void IgnoresTextAfterStructuralFailureAndRetainsAnInvalidStringPrefix()
    {
        var view = new PartialArguments();
        Assert.False(view.Has("file_path"));
        Assert.False(AppendAndRefresh(view, "{\"n\":1,\"b\":}"));
        Assert.True(view.Invalid);
        Assert.Equal(1.0, view.Value("n"));
        Assert.False(AppendAndRefresh(view, ",\"file_path\":\"x\"}"));
        Assert.False(view.Has("file_path"));
        Assert.True(view.Invalid);

        var midString = new PartialArguments();
        midString.Append("{\"file_path\":\"ab");
        Assert.Equal("ab", midString.Text("file_path"));
        Assert.False(AppendAndRefresh(midString, "\\q\"}"));
        Assert.True(midString.Invalid);
        Assert.Equal("ab", midString.Text("file_path"));
        Assert.Equal(2, midString.StringLength("file_path"));
        Assert.False(midString.Complete("file_path"));
    }

    /// <summary>
    /// 一比一 <c>:1092</c>：按 3 字符切片流式到达的写调用，与独立 oracle 的预测完全一致。
    /// </summary>
    [Fact]
    public void TracksAWriteCallStreamedInThreeCharacterSlicesExactlyAsAnIndependentOraclePredicts()
    {
        var content = string.Join(
            "\n",
            "import { a } from \"./a.ts\"",
            string.Empty,
            "export const x = `${a}\\n`\t// \"quoted\" and C:\\path",
            "bell \u0007 中文 😀",
            string.Empty);

        var text = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["file_path"] = "src/a.ts",
            ["content"] = content,
            ["overwrite"] = true,
        });

        // JSON.stringify 把控制字符写成 \uXXXX 转义，所以这段流会练到那一条。
        Assert.Contains("\\u0007", text, StringComparison.Ordinal);

        var view = new PartialArguments();
        (string? Path, bool PathDone, int? Length, int? Steps, object? Overwrite) Observe()
        {
            var length = view.StringLength("content", step: 64);
            return (
                view.Text("file_path"),
                view.Complete("file_path"),
                length,
                length is null ? null : (int)Math.Ceiling(length.Value / 64.0),
                view.Value("overwrite"));
        }

        var before = Observe();
        Assert.Equal((null, false, (int?)null, (int?)null, (object?)null), before);

        var chunks = Slices(text, () => 3);
        var reported = 0;
        var previousLength = 0;
        foreach (var chunk in chunks)
        {
            view.Append(chunk);
            var changed = view.Refresh();
            var after = Observe();
            var expectChanged = after.Path != before.Path
                || after.PathDone != before.PathDone
                || after.Steps != before.Steps
                || !Equals(after.Overwrite, before.Overwrite);
            Assert.Equal(expectChanged, changed);
            if (changed)
            {
                reported += 1;
            }

            if (after.Length is not null)
            {
                Assert.True(after.PathDone);
                Assert.True(after.Length >= previousLength);
                previousLength = after.Length.Value;
            }

            before = after;
        }

        Assert.True(reported > 0);
        Assert.True(reported < chunks.Count / 2);
        Assert.Equal(
            ("src/a.ts", true, (int?)content.Length, (int?)Math.Ceiling(content.Length / 64.0), (object?)true),
            before);
        Assert.True(view.Complete("content"));
        Assert.Equal(["file_path", "content", "overwrite"], view.Keys());
        Assert.False(view.Invalid);
    }

    // ══════════════════════════════════════════════════════════════════════
    //  invalid text（5 条）
    // ══════════════════════════════════════════════════════════════════════

    /// <summary>一比一 <c>:1114</c> 的 <c>it.each</c>（16 档）：冻成非法并忽略后续文本。</summary>
    [Fact]
    public void FreezesAsInvalidOnStructuralErrorsAndIgnoresLaterText()
    {
        string[] cases =
        [
            "x",
            "{1",
            "{\"a\":1,}",
            "{\"a\":1, 2",
            "{\"a\\q\":1}",
            "{\"a\" 1",
            "{\"a\":}",
            "{\"a\":,",
            "{\"a\"::",
            "{\"a\":]",
            "{\"a\":\"b\" x",
            "{\"file_path\":\"x\"}}",
            "{\"a\":[}",
            "{\"a\":{\"b\":[]]",
            "{\"a\\u12G4\":1}",
            "{\"a\nb\":1}",
        ];

        foreach (var text in cases)
        {
            Assert.True(PartialArguments.FromText(text).Invalid, $"text={text}");

            var view = new PartialArguments();
            Assert.False(view.Has("later"));
            view.Append(text);
            Assert.True(view.Invalid, $"streamed text={text}");
            Assert.True(view.Closed());
            Assert.False(AppendAndRefresh(view, ",\"later\":\"x\"}"));
            Assert.False(view.Has("later"));
        }
    }

    /// <summary>一比一 <c>:1138</c> 的 <c>it.each</c>（8 档）：先索引后续键，再校验畸形值。</summary>
    [Fact]
    public void IndexesLaterKeysBeforeValidatingTheMalformedValue()
    {
        (string Text, string Key, string? Prefix)[] cases =
        [
            ("{\"file_path\":\"ab\\q\",\"later\":\"x\"}", "file_path", "ab"),
            ("{\"file_path\":\"ab\\u12G4\",\"later\":\"x\"}", "file_path", "ab"),
            ("{\"file_path\":\"ab\nc\",\"later\":\"x\"}", "file_path", "ab"),
            ("{\"a\":tru,\"later\":\"x\"}", "a", null),
            ("{\"a\":1.,\"later\":\"x\"}", "a", null),
            ("{\"a\":1. ,\"later\":\"x\"}", "a", null),
            ("{\"a\":[tru],\"later\":\"x\"}", "a", null),
            ("{\"a\":{\"b\":\"\\q\"},\"later\":\"x\"}", "a", null),
        ];

        foreach (var (text, key, prefix) in cases)
        {
            var view = PartialArguments.FromText(text);
            Assert.Equal([key, "later"], view.Keys());
            Assert.True(view.Has(key));
            Assert.True(view.Complete(key));
            Assert.True(view.Has("later"));
            Assert.False(view.Invalid);
            Assert.Equal("x", view.Text("later"));
            Assert.False(view.Invalid);

            if (prefix is null)
            {
                Assert.Null(view.Value(key));
            }
            else
            {
                Assert.Equal(prefix, view.Text(key));
                Assert.Equal(prefix.Length, view.StringLength(key));
            }

            Assert.True(view.Invalid);
            Assert.False(view.Complete(key));
            Assert.Equal("x", view.Text("later"));
        }
    }

    /// <summary>一比一 <c>:1165</c> 的 <c>it.each</c>（2 档）：读到非法内容后外层对象仍保持打开。</summary>
    [Fact]
    public void KeepsTheOuterObjectOpenAfterReadingInvalidContents()
    {
        (string Head, string? Prefix)[] cases =
        [
            ("{\"bad\":\"ab\\q\",", "ab"),
            ("{\"bad\":[tru],", null),
        ];

        foreach (var (head, prefix) in cases)
        {
            var view = Streamed(head);
            Assert.False(view.Closed());
            Assert.False(view.Has("later"));
            Assert.False(view.Invalid);

            if (prefix is null)
            {
                Assert.Null(view.Value("bad"));
            }
            else
            {
                Assert.Equal(prefix, view.Text("bad"));
            }

            Assert.True(view.Invalid);
            Assert.False(view.Closed());
            Assert.False(view.Refresh());

            view.Append("\"later\":\"ok\"");
            Assert.True(view.Refresh());
            Assert.Equal(["bad", "later"], view.Keys());
            Assert.Equal("ok", view.Text("later"));
            Assert.True(view.Invalid);
            Assert.False(view.Closed());

            view.Append("}");
            Assert.True(view.Refresh());
            Assert.True(view.Closed());
            Assert.False(view.Refresh());
        }
    }

    /// <summary>一比一 <c>:1184</c>：不完整 unicode 转义在它闭合字符串首次被读时被拒。</summary>
    [Fact]
    public void RejectsAnIncompleteUnicodeEscapeWhenItsClosedStringIsFirstRead()
    {
        var view = PartialArguments.FromText("{\"a\":\"\\u12\"}");
        Assert.True(view.Complete("a"));
        Assert.False(view.Invalid);
        Assert.Equal(string.Empty, view.Text("a"));
        Assert.True(view.Invalid);
        Assert.False(view.Complete("a"));
    }

    /// <summary>一比一 <c>:1193</c>：索引越过嵌套的未转义换行，读取容器时报告。</summary>
    [Fact]
    public void IndexesPastANestedUnescapedNewlineAndReportsItWhenTheContainerIsRead()
    {
        var view = PartialArguments.FromText("{\"a\":{\"b\":\"x\ny\"},\"later\":1}");
        Assert.Equal(["a", "later"], view.Keys());
        Assert.True(view.Complete("a"));
        Assert.False(view.Invalid);
        Assert.Null(view.Value("a"));
        Assert.True(view.Invalid);
        Assert.False(view.Complete("a"));
        Assert.Equal(1.0, view.Value("later"));
    }

    /// <summary>一比一 <c>:1204</c>：只读长度也能发现畸形转义。</summary>
    [Fact]
    public void DiscoversMalformedEscapesFromALengthOnlyRead()
    {
        var view = PartialArguments.FromText("{\"content\":\"ab\\q\",\"later\":1}");
        Assert.True(view.Complete("content"));
        Assert.False(view.Invalid);
        Assert.Equal(2, view.StringLength("content"));
        Assert.True(view.Invalid);
        Assert.False(view.Complete("content"));
        Assert.Equal(1.0, view.Value("later"));
    }

    /// <summary>一比一 <c>:1215</c>：缓存畸形容器的结果，且不解析无关容器。</summary>
    [Fact]
    public void CachesAMalformedContainerResultWithoutParsingUnrelatedContainers()
    {
        var view = PartialArguments.FromText("{\"bad\":[tru],\"good\":[1]}");

        Assert.Equal(["bad", "good"], view.Keys());
        Assert.True(view.Has("bad"));
        Assert.True(view.Complete("bad"));
        Assert.True(view.Complete("good"));
        Assert.False(view.Invalid);
        Assert.Equal(0, view.ParseCount);

        Assert.Null(view.Value("bad"));
        Assert.Equal(1, view.ParseCount);
        Assert.Null(view.Value("bad"));
        Assert.False(view.Complete("bad"));
        Assert.True(view.Invalid);
        Assert.Equal(1, view.ParseCount);

        var good = view.Value("good");
        AssertDeepJson(new List<object?> { 1.0 }, good);
        Assert.Same(good, view.Value("good"));
        Assert.Equal(2, view.ParseCount);
    }

    /// <summary>一比一 <c>:1241</c>：在一个片段的第一个非法字符处停下，忽略它的其余部分。</summary>
    [Fact]
    public void StopsAtTheFirstInvalidCharacterOfAFragmentAndIgnoresTheRestOfIt()
    {
        var view = PartialArguments.FromText("{\"a\" 1,\"file_path\":\"x\"}");
        Assert.True(view.Invalid);
        Assert.Empty(view.Keys());
        Assert.False(view.Has("file_path"));
    }
}
