using System.Text;

namespace Dsh.Tools.Tests;

/// <summary>
/// 子代理诊断裁剪判据（上游 <c>subagent/tests/run-settlement.spec.ts</c> 的
/// <c>bounds multibyte diagnostics and marks truncation</c> ＋ 自建切点边界）。
/// </summary>
/// <remarks>
/// <b>⚠️ 判据要看字节，不是字符。</b> 上游用 <c>Buffer.byteLength(limited,'utf8')</c> 断言上界；
/// C# 若用 <see cref="string.Length"/> 会因为多字节字符假绿。
/// </remarks>
public sealed class SubagentDiagnosticTests
{
    private static int Bytes(string s) => Encoding.UTF8.GetByteCount(s);

    [Fact]
    public void LeavesAnExactlySizedDiagnosticUntouched()
    {
        var exact = new string('x', SubagentDiagnostic.MaxBytes);
        Assert.Equal(exact, SubagentDiagnostic.Limit(exact));
    }

    [Fact]
    public void BoundsMultibyteDiagnosticsAndMarksTruncation()
    {
        // 上游：'权限'.repeat(4096) —— 每字 3 字节，远超预算。
        var oversized = string.Concat(Enumerable.Repeat("权限", SubagentDiagnostic.MaxBytes));
        var limited = SubagentDiagnostic.Limit(oversized);

        Assert.True(Bytes(limited) <= SubagentDiagnostic.MaxBytes);
        Assert.EndsWith(SubagentDiagnostic.TruncationSuffix, limited, StringComparison.Ordinal);
        Assert.False(limited.Contains('\uFFFD', StringComparison.Ordinal)); // 没有半个 UTF-8 序列被替换
        Assert.True(limited.Length < oversized.Length);
    }

    [Fact]
    public void TheSuffixIsInsideTheBudget()
    {
        var oversized = new string('x', SubagentDiagnostic.MaxBytes + 100);
        var limited = SubagentDiagnostic.Limit(oversized);

        Assert.Equal(SubagentDiagnostic.MaxBytes, Bytes(limited)); // 恰好用满，不超一分
        Assert.EndsWith(SubagentDiagnostic.TruncationSuffix, limited, StringComparison.Ordinal);
    }

    [Fact]
    public void ACodePointStraddlingTheCutIsDroppedWholeNotSplit()
    {
        // 构造一个切点正好落在 emoji（4 字节）中间的串：
        // 前缀填满到 4072，再放一个 4 字节 emoji —— 切点 4073 落在 emoji 第 2 字节。
        var prefix = new string('a', SubagentDiagnostic.MaxBytes
            - Encoding.UTF8.GetByteCount(SubagentDiagnostic.TruncationSuffix) - 1);
        var diagnostic = prefix + "😀" + new string('b', 50);
        var limited = SubagentDiagnostic.Limit(diagnostic);

        Assert.True(Bytes(limited) <= SubagentDiagnostic.MaxBytes);
        Assert.False(limited.Contains('\uFFFD', StringComparison.Ordinal));
        // 切点退回码点起点 ⇒ emoji 整个被丢，前缀全是 'a'。
        var body = limited[..^SubagentDiagnostic.TruncationSuffix.Length];
        Assert.All(body, c => Assert.Equal('a', c));
    }

    [Fact]
    public void TheByteBudgetIsUtf8NotUtf16()
    {
        // 4096 个中文字：UTF-16 码元 = 4096（恰好不超），UTF-8 = 12288（超界）。
        // 若按 string.Length 判，这条会原文返回、不做任何裁剪。
        var chinese = string.Concat(Enumerable.Repeat("中", SubagentDiagnostic.MaxBytes));
        var limited = SubagentDiagnostic.Limit(chinese);

        Assert.True(Bytes(limited) <= SubagentDiagnostic.MaxBytes);
        Assert.EndsWith(SubagentDiagnostic.TruncationSuffix, limited, StringComparison.Ordinal);
    }

    [Fact]
    public void ABudgetJustAboveTheCeilingStillTruncates()
    {
        // 5000 个 'x'：UTF-8 = 5000 > 4096，但 < 8192。
        // 若预算被翻倍成 8192（M6），这条不会裁剪。
        var diagnostic = new string('x', 5000);
        var limited = SubagentDiagnostic.Limit(diagnostic);

        Assert.EndsWith(SubagentDiagnostic.TruncationSuffix, limited, StringComparison.Ordinal);
        Assert.Equal(SubagentDiagnostic.MaxBytes, Bytes(limited));
    }

    [Fact]
    public void AnEmptyDiagnosticIsReturnedAsIs()
    {
        Assert.Equal(string.Empty, SubagentDiagnostic.Limit(string.Empty));
    }

    [Fact]
    public void ASingleEmojiAtTheBoundaryIsPreservedIntact()
    {
        // 预算边缘放一个 emoji，若切点处理错会得到 U+FFFD 或把 emoji 丢掉。
        var prefix = new string('a', SubagentDiagnostic.MaxBytes
            - Encoding.UTF8.GetByteCount(SubagentDiagnostic.TruncationSuffix) - 4);
        // 必须真的超预算才会裁剪；只有 10 个 b 时总共 4083 < 4096，不触发裁剪。
        var limited = SubagentDiagnostic.Limit(prefix + "😀" + new string('b', 100));

        Assert.False(limited.Contains('\uFFFD', StringComparison.Ordinal));
        Assert.EndsWith("😀" + SubagentDiagnostic.TruncationSuffix, limited, StringComparison.Ordinal);
    }
}
