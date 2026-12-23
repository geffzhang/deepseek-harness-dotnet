namespace Dsh.Tools.Tests;

using Dsh.Ptc.Runtime;

/// <summary>
/// 子进程侧输出缓冲与完成/异常报文准备（上游
/// <c>ptc-runtime-node/tests/bootstrap.spec.ts</c> 的 <c>LogBuffer</c>／
/// <c>prepareCompletion</c>／<c>prepareException</c> 判据面）。
/// </summary>
/// <remarks>
/// 上游用来防御 JS 全局篡改的 intrinsics 捕获在 C# 无可观察对应；
/// 函数／环／稀疏数组／getter 抛错等非无损形态由 <see cref="PtcJsonUndefined"/>
/// 与非有限数（含 <c>-0</c>）表达。
/// </remarks>
public sealed class PtcProgramOutputTests
{
    [Fact]
    public void T2700LogBufferStreamsEntriesUntilBudgetThenEmitsOneFittingPrefixAndReportsLimitOnce()
    {
        var seen = new List<string>();
        var limits = 0;
        var buffer = new PtcLogBuffer(15, seen.Add, () => limits += 1);
        buffer.Push("12345");
        buffer.Push("123456");
        buffer.Push("dropped");
        Assert.Equal(["12345", "123"], seen);
        Assert.Equal(1, limits);
        Assert.Equal(0, buffer.RemainingOutputBytes());

        var exactlyFull = new List<string>();
        var fullBuffer = new PtcLogBuffer(6, exactlyFull.Add);
        fullBuffer.Push("12");
        fullBuffer.Push("no-prefix-fits");
        Assert.Equal(["12"], exactlyFull);
    }

    [Fact]
    public void T2701LogBufferTruncatesOnCodePointBoundaryAndChargesEscapingBytes()
    {
        var seen = new List<string>();
        var limits = 0;
        var buffer = new PtcLogBuffer(17, seen.Add, () => limits += 1);
        buffer.Push("A😀B"); // [] 2 + "A😀B" 8 = 10 bytes
        Assert.Equal(["A😀B"], seen);
        Assert.Equal(7, buffer.RemainingOutputBytes());
        buffer.Push("😀x"); // 逗号 1 + "😀" 6 = 7，余 0 装不下 x
        buffer.Push("ignored");
        Assert.Equal(["A😀B", "😀"], seen);
        Assert.Equal(1, limits);
        Assert.Equal(0, buffer.RemainingOutputBytes());
    }

    [Fact]
    public void T2702LogBufferDropsAllWritesAfterLimitIsReported()
    {
        var seen = new List<string>();
        var limits = 0;
        var buffer = new PtcLogBuffer(6, seen.Add, () => limits += 1);
        buffer.Push("xx"); // [] 2 + "xx" 4 = 6 bytes，刚好装满
        Assert.Equal(["xx"], seen);
        Assert.Equal(0, buffer.RemainingOutputBytes());
        buffer.Push("y"); // 余 0，无前缀
        buffer.Push("z");
        Assert.Equal(["xx"], seen);
        Assert.Equal(1, limits);
        Assert.Equal(0, buffer.RemainingOutputBytes());
    }

    [Fact]
    public void T2703PrepareCompletionOmitsUndefinedAndPassesLosslessValuesExactly()
    {
        var absent = PtcProgramOutput.PrepareCompletion(null, 100);
        Assert.Null(absent.Value);
        Assert.Null(absent.Error);

        var value = new PtcJsonObject(new Dictionary<string, PtcJsonValue>
        {
            ["a"] = new PtcJsonArray([new PtcJsonNumber(1), new PtcJsonString("two")]),
        });
        var done = PtcProgramOutput.PrepareCompletion(value, 100);
        Assert.Null(done.Error);
        AssertWireEqual(PtcJsonWireCodec.Encode(value), done.Value);
    }

    [Fact]
    public void T2704PrepareCompletionTurnsEveryLossyShapeIntoInvalidOutput()
    {
        var lossy = new PtcJsonValue[]
        {
            new PtcJsonUndefined(),
            new PtcJsonNumber(-0d),
            new PtcJsonNumber(double.NaN),
            new PtcJsonNumber(double.PositiveInfinity),
            new PtcJsonNumber(double.NegativeInfinity),
            new PtcJsonArray([new PtcJsonNumber(1), new PtcJsonUndefined()]),
            new PtcJsonObject(new Dictionary<string, PtcJsonValue> { ["x"] = new PtcJsonNumber(-0d) }),
        };
        foreach (var value in lossy)
        {
            var done = PtcProgramOutput.PrepareCompletion(value, 1_000);
            Assert.Null(done.Value);
            Assert.Equal(new PtcRunFailure(PtcFailureKind.InvalidOutput,
                "program completion must be lossless JSON"), done.Error);
        }
    }

    [Fact]
    public void T2705PrepareCompletionReportsOversizedValueInsteadOfSubstitutingRenderedText()
    {
        var done = PtcProgramOutput.PrepareCompletion(new PtcJsonString(new string('x', 50)), 10);
        Assert.Null(done.Value);
        Assert.Equal(new PtcRunFailure(PtcFailureKind.OutputLimit,
            "outer output exceeded 10 bytes"), done.Error);
    }

    [Fact]
    public void T2706PrepareCompletionMeasuresExactSerializerBytesAtAndOverBoundary()
    {
        var value = new PtcJsonString("€");
        var fitting = PtcProgramOutput.PrepareCompletion(value, 5);
        Assert.Null(fitting.Error);
        AssertWireEqual(PtcJsonWireCodec.Encode(value), fitting.Value);

        var over = PtcProgramOutput.PrepareCompletion(value, 4);
        Assert.Null(over.Value);
        Assert.Equal(new PtcRunFailure(PtcFailureKind.OutputLimit,
            "outer output exceeded 4 bytes"), over.Error);

        var overWithCap = PtcProgramOutput.PrepareCompletion(value, 4, 64);
        Assert.Null(overWithCap.Value);
        Assert.Equal(new PtcRunFailure(PtcFailureKind.OutputLimit,
            "outer output exceeded 64 bytes"), overWithCap.Error);
    }

    [Fact]
    public void T2707PrepareCompletionUsesRemainingBudgetForInvalidOutputDiagnostics()
    {
        var done = PtcProgramOutput.PrepareCompletion(new PtcJsonUndefined(), 4, 64);
        Assert.Null(done.Value);
        Assert.Equal(new PtcRunFailure(PtcFailureKind.OutputLimit,
            "outer output exceeded 64 bytes"), done.Error);

        var fitting = PtcProgramOutput.PrepareCompletion(new PtcJsonUndefined(), 44, 64);
        Assert.Equal(new PtcRunFailure(PtcFailureKind.InvalidOutput,
            "program completion must be lossless JSON"), fitting.Error);
    }

    [Fact]
    public void T2708PrepareExceptionPassesFittingDiagnosticAndRejectsOneByteOver()
    {
        var fitting = PtcProgramOutput.PrepareException("boom", 6, 64);
        Assert.Equal(new PtcRunFailure(PtcFailureKind.Exception, "boom"), fitting.Error);

        var over = PtcProgramOutput.PrepareException("boom", 5, 64);
        Assert.Equal(new PtcRunFailure(PtcFailureKind.OutputLimit,
            "outer output exceeded 64 bytes"), over.Error);
    }

    [Fact]
    public void T2709PrepareExceptionWithNoRemainingBudgetNeverCarriesVariableText()
    {
        foreach (var remaining in new[] { 0, -1 })
        {
            var done = PtcProgramOutput.PrepareException("secret-diagnostic-text", remaining, 128);
            Assert.Equal(new PtcRunFailure(PtcFailureKind.OutputLimit,
                "outer output exceeded 128 bytes"), done.Error);
        }
    }

    [Fact]
    public void T2710PrepareCompletionMeasuresNestedLosslessValuesAtExactBoundary()
    {
        var value = new PtcJsonObject(new Dictionary<string, PtcJsonValue>
        {
            ["a"] = new PtcJsonArray([
                new PtcJsonNull(),
                new PtcJsonBool(false),
                new PtcJsonNumber(-3.5),
                new PtcJsonString("€"),
            ]),
        });
        var fitting = PtcProgramOutput.PrepareCompletion(value, 29);
        Assert.Null(fitting.Error);
        AssertWireEqual(PtcJsonWireCodec.Encode(value), fitting.Value);

        var over = PtcProgramOutput.PrepareCompletion(value, 28);
        Assert.Null(over.Value);
        Assert.Equal(new PtcRunFailure(PtcFailureKind.OutputLimit,
            "outer output exceeded 28 bytes"), over.Error);
    }

    private static void AssertWireEqual(IReadOnlyList<PtcJsonValue> expected, IReadOnlyList<PtcJsonValue>? actual)
    {
        Assert.NotNull(actual);
        Assert.Equal(expected.Count, actual.Count);
        for (var index = 0; index < expected.Count; index++)
        {
            Assert.Equal(expected[index].GetType(), actual[index].GetType());
            switch (expected[index])
            {
                case PtcJsonObject expectedObject:
                    var actualObject = Assert.IsType<PtcJsonObject>(actual[index]);
                    Assert.Equal(expectedObject.Entries.Keys, actualObject.Entries.Keys);
                    break;
                case PtcJsonArray expectedArray:
                    Assert.Equal(expectedArray.Items.Count, Assert.IsType<PtcJsonArray>(actual[index]).Items.Count);
                    break;
                default:
                    Assert.Equal(expected[index], actual[index]);
                    break;
            }
        }
    }
}
