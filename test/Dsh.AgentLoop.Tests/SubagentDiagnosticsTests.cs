namespace Dsh.AgentLoop.Tests;

using System.Text;

/// <summary>
/// 外部 provider 诊断的 4096 UTF-8 字节截断（上游 <c>out-of-process.ts</c> 的
/// <c>limitSubagentDiagnostic</c>／<c>normalizeSubagentDiagnostic</c> 纯函数层，
/// 判据对应 <c>types.ts</c> 的「截到 4096 UTF-8 字节、不劈序列」契约）。
/// </summary>
/// <remarks>
/// <b>§1205 改判背景：</b> 本仓原先在运行时把超长诊断当 <see cref="InvalidDataException"/> 拒绝
/// （<c>OversizedDiagnosticFailsResultAfterProviderCleanup</c>）；上游语义是**截断**并加可见后缀，
/// 消费方把诊断与输出分开呈现。运行时入口（<c>CompleteExternalActivationAsync</c>）改走
/// <see cref="SubagentDiagnostics.Normalize"/>，端到端判据同文件改名
/// <c>OversizedDiagnosticIsTruncatedAndResultStillSettles</c>。
/// </remarks>
public sealed class SubagentDiagnosticsTests
{
    /// <summary>超长 ASCII 诊断被截到恰好 4096 字节，后缀完整、可见。</summary>
    [Fact]
    public void T3253TruncatesOversizedAsciiDiagnosticWithinTheByteLimitWithVisibleSuffix()
    {
        var suffixBytes = Encoding.UTF8.GetByteCount(SubagentDiagnostics.TruncationSuffix);
        var limited = SubagentDiagnostics.Limit(new string('x', SubagentDiagnostics.MaxBytes + 1));

        Assert.Equal(
            new string('x', SubagentDiagnostics.MaxBytes - suffixBytes) + SubagentDiagnostics.TruncationSuffix,
            limited);
        Assert.Equal(SubagentDiagnostics.MaxBytes, Encoding.UTF8.GetByteCount(limited));
    }

    /// <summary>多字节字符在边界处整字回退，前缀以完整码位结尾、解码干净。</summary>
    [Fact]
    public void T3254TruncationFallsBackToAWholeUtf8CharacterBoundary()
    {
        // '中' 是 3 字节：4096 − 23 的前缀落在第 2 个 continuation 字节上，必须整字回退。
        var limited = SubagentDiagnostics.Limit(new string('中', 3000));

        var suffixBytes = Encoding.UTF8.GetByteCount(SubagentDiagnostics.TruncationSuffix);
        // 3 字节字符整字回退：前缀留到 4073 字节的边界再退回整字（4071），总数 ≤ 上限而不是恰好等于。
        var wholeCharacters = (SubagentDiagnostics.MaxBytes - suffixBytes) / 3;
        Assert.Equal(
            new string('中', wholeCharacters) + SubagentDiagnostics.TruncationSuffix,
            limited);
        Assert.Equal(wholeCharacters * 3 + suffixBytes, Encoding.UTF8.GetByteCount(limited));
        Assert.True(Encoding.UTF8.GetByteCount(limited) <= SubagentDiagnostics.MaxBytes);
    }

    /// <summary>不超限的诊断原样返回，不加后缀、不换引用。</summary>
    [Fact]
    public void T3255KeepsDiagnosticWithinTheLimitUnchanged()
    {
        var exact = new string('x', SubagentDiagnostics.MaxBytes);
        Assert.Same(exact, SubagentDiagnostics.Limit(exact));
        Assert.Same("fine", SubagentDiagnostics.Limit("fine"));
    }

    /// <summary>Normalize 只动带诊断的结果；诊断缺席时返回同一个结果对象。</summary>
    [Fact]
    public void T3256NormalizeTruncatesProviderDiagnosticsOnResult()
    {
        var bare = new SubagentResult([], SubagentStopReason.Completed);
        Assert.Same(bare, SubagentDiagnostics.Normalize(bare));

        var diagnosed = new SubagentResult(
            [],
            SubagentStopReason.Error,
            Diagnostic: new string('中', 3000));
        var normalized = SubagentDiagnostics.Normalize(diagnosed);
        Assert.NotSame(diagnosed, normalized);
        Assert.True(Encoding.UTF8.GetByteCount(normalized.Diagnostic!) <= SubagentDiagnostics.MaxBytes);
        Assert.EndsWith(SubagentDiagnostics.TruncationSuffix, normalized.Diagnostic, StringComparison.Ordinal);
        Assert.Equal(SubagentStopReason.Error, normalized.StopReason);
    }
}
