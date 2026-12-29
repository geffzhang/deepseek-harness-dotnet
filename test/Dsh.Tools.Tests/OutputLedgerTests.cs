using System.Text.Json.Nodes;
using Dsh.Ptc.Runtime;

namespace Dsh.Tools.Tests;

/// <summary>
/// PTC 外层输出账本判据（上游 <c>ptc-runtime-node/tests/output-ledger.spec.ts</c> 2 条 it 全落）。
/// </summary>
/// <remarks>
/// <b>⚠️ 账本记的是整个 <c>logs</c> 数组的 JSON 字节。</b> 起点 2（<c>[]</c>），每条先算分隔逗号。
/// <b>⚠️ 超限不是截断，而是换一条诊断</b>：给固定诊断留空间，再把剩余预算贪心填日志。
/// </remarks>
public sealed class OutputLedgerTests
{
    [Fact]
    public void AccountsForExactJsonEscapingSeparatorsAndOptionalCompletionValues()
    {
        // 精确预算："first"=7、"second"=8、逗号 1 ⇒ 2+7=9，9+1+8=18；再加 ",third"(1+7)=26 > 20。
        // 若起点不是 2 或逗号不计，第三条就会进得去（或被拒得更早）。
        var ledger = new OutputLedger(20);
        var logs = new List<string>();

        Assert.True(ledger.Admit("first", logs));
        Assert.True(ledger.Admit("second", logs));
        Assert.False(ledger.Admit("third", logs)); // 超 20 字节

        // 紧一档：19 字节预算下第二条都进不去（18 刚好、19 也够，但 17 就只够一条）。
        var tight = new OutputLedger(17);
        var tightLogs = new List<string>();
        Assert.True(tight.Admit("first", tightLogs));
        Assert.False(tight.Admit("second", tightLogs)); // 2+7=9，9+1+8=18 > 17

        // 无值：logs 原样、Value 缺席、ValuePresent 推断为假
        var plain = ledger.Success(logs);
        Assert.Equal(["first", "second"], plain.Logs);
        Assert.Null(plain.Value);
        Assert.False(plain.HasValue);

        // 有值（1）：值缺席不了，但 ValuePresent 显式为真
        var withValue = ledger.Success(logs, JsonValue.Create(1));
        Assert.Equal(["first", "second"], withValue.Logs);
        Assert.Equal("1", withValue.Value!.ToJsonString());
        Assert.True(withValue.HasValue);

        // 值太长：降级为 output-limit
        Assert.Equal(PtcFailureKind.OutputLimit, ledger.Success(logs, JsonValue.Create("too long")).Error!.Kind);
    }

    [Fact]
    public void RetainsABoundedPrefixWhenLogsOrAFailureDiagnosticExceedTheLimit()
    {
        foreach (var maxBytes in new[] { 4, 8, 40, 80 })
        {
            var ledger = new OutputLedger(maxBytes);
            var result = ledger.Limit([new string('a', 1), "b", Repeat("你好🙂", 50)]);

            Assert.Equal(PtcFailureKind.OutputLimit, result.Error!.Kind);
            // 上游断言：JSON.stringify(logs) 与 JSON.stringify(message) 的 UTF-8 字节和 ≤ maxBytes。
            var logsJson = new PtcJsonArray(result.Logs.Select(l => (PtcJsonValue)new PtcJsonString(l)).ToArray());
            var bytes = JsonByteMeter.ValueBytesUpTo(logsJson, int.MaxValue) ?? int.MaxValue;
            var messageBytes = JsonByteMeter.StringBytesUpTo(result.Error.Message, int.MaxValue) ?? int.MaxValue;
            Assert.True(bytes + messageBytes <= maxBytes, $"budget {maxBytes}: {bytes}+{messageBytes}");

            // 诊断必须给日志让路：能放下就完整保留（80 字节预算放得下默认诊断）。
            if (maxBytes >= 40)
            {
                Assert.Equal($"outer output exceeded {maxBytes} bytes", result.Error.Message);
                // 长串绝不能整条原样出现（放不下时必须被截断或止步）——这是 M6 的判别点。
                var longText = Repeat("你好🙂", 50);
                Assert.DoesNotContain(longText, result.Logs);
                // 若收到了长串的前缀，必须真以它开头。
                Assert.All(
                    result.Logs.Where(l => l.StartsWith("你好", StringComparison.Ordinal)),
                    prefix => Assert.StartsWith(prefix, longText, StringComparison.Ordinal));
            }
        }

        var fitting = new OutputLedger(80);
        var failure = fitting.Failure([], new PtcRunFailure(PtcFailureKind.Exception, "short"));
        Assert.Empty(failure.Logs);
        Assert.Equal(PtcFailureKind.Exception, failure.Error!.Kind);
        Assert.Equal("short", failure.Error.Message);

        var overflowed = fitting.Failure([], new PtcRunFailure(PtcFailureKind.Exception, new string('x', 100)));
        Assert.Equal(PtcFailureKind.OutputLimit, overflowed.Error!.Kind);

        // 精确截断：60 预算 - 诊断(30 字符+2 引号=32) - [] (2) = 26 字节给日志；
        // "你好🙂" 每单元 10 字节 ⇒ 只放得下 2 个单元，第三条止步。这是 M6 的判别点：
        // 不截前缀时后缀日志会整个消失，这里就会 Empty。
        var exact = new OutputLedger(60).Limit([Repeat("你好🙂", 50)]);
        Assert.Single(exact.Logs);
        // 26 字节预算 ⇒ 放得下 2 个完整单元 + 半个第三单元的"你"（23 字节），止步于此。
        Assert.Equal(Repeat("你好🙂", 2) + "你", exact.Logs[0]);
        Assert.True(exact.Logs[0].Length < 50 * 3, "必须被截断而不是整条放进去");
    }

    [Theory]
    [InlineData(5, true, true)]
    [InlineData(6, true, false)]
    [InlineData(5, false, false)]
    public void T2995CountsJsonNullCompletionAgainstTheOuterBudget(int maxBytes, bool valuePresent, bool expectLimit)
    {
        // 上游 output-ledger.ts:23-26 的 value !== undefined：JSON null 也是一个完成值，占 4 字节。
        // [] 已占 2 字节 ⇒ 6 字节刚好装下 null，5 字节必须折成 output-limit；无值则只需 2 字节。
        var result = new OutputLedger(maxBytes).Success([], new PtcJsonNull(), valuePresent);
        if (expectLimit)
        {
            Assert.Equal(PtcFailureKind.OutputLimit, result.Error?.Kind);
            Assert.False(result.HasValue);
        }
        else
        {
            Assert.Null(result.Error);
            Assert.Equal(valuePresent, result.HasValue);
            Assert.Null(result.Value);
        }
    }

    [Fact]
    public void T3006FromJsonNodeRejectsNegativeZero()
    {
        // 上游 snapshotJsonValue(-0) 与 decodePtcJsonWire([-0]) 都拒绝负零。
        var root = Assert.Throws<ArgumentException>(() => OutputLedger.FromJsonNode(JsonNode.Parse("-0")));
        Assert.Contains("lossless", root.Message);
        Assert.Throws<ArgumentException>(() => OutputLedger.FromJsonNode(JsonNode.Parse("{\"n\":-0}")));
        Assert.Throws<ArgumentException>(() =>
            new OutputLedger(32).Success([], JsonNode.Parse("-0")));

        Assert.Equal(new PtcJsonNumber(0.0), OutputLedger.FromJsonNode(JsonNode.Parse("0")));
    }

    private static string Repeat(string unit, int count)
    {
        var builder = new System.Text.StringBuilder(unit.Length * count);
        for (var i = 0; i < count; i += 1) builder.Append(unit);
        return builder.ToString();
    }
}
