namespace Dsh.Tools.Fs.Tests;

using Dsh.Tools;

using Dsh.Fs;

using Xunit;

/// <summary>
/// <c>fs/tool-fs/tests/error.spec.ts</c> 的 <c>remediateFsError</c> 一族（4 条）。
/// </summary>
/// <remarks>
/// 这一层的产物会**直接进模型上下文**：多一个字、少一句补救，模型下一步就不同。
/// 所以判据钉的是**整句字面量**，不是「包含某关键词」。
/// </remarks>
public sealed class FsDiagnosticsTests
{
    /// <summary>一比一 <c>:13</c>：<c>FS_STALE_VERSION</c> 追加复读补救、保码、仍链原错。</summary>
    [Fact]
    public void AppendsTheRereadRemedyToStaleVersion()
    {
        var original = new FsError("cannot edit \"x\": file changed since it was read", "FS_STALE_VERSION");

        var remedied = Assert.IsType<FsError>(FsDiagnostics.RemediateFsError(original, "x"));

        Assert.Equal("cannot edit \"x\": file changed since it was read — re-read the file, then retry", remedied.Message);
        Assert.Equal("FS_STALE_VERSION", remedied.Code);
        Assert.Same(original, remedied.InnerException);
    }

    /// <summary>
    /// 一比一 <c>:23</c>：两种 <c>FS_NOT_OBSERVED</c> 措辞归一成同一句诊断。
    /// </summary>
    [Fact]
    public void NormalizesPolicyAndProviderNotObservedFailures()
    {
        FsError[] sources =
        [
            new("edit requires reading \"x\" first", "FS_NOT_OBSERVED"),
            new("cannot overwrite existing \"x\" without reading it first", "FS_NOT_OBSERVED"),
        ];

        var remedied = sources.Select(error => Assert.IsType<FsError>(FsDiagnostics.RemediateFsError(error, "x"))).ToArray();

        Assert.Equal(
            [
                "cannot modify \"x\": file has not been read — read the file, then retry",
                "cannot modify \"x\": file has not been read — read the file, then retry",
            ],
            remedied.Select(error => error.Message));
        Assert.Equal(["FS_NOT_OBSERVED", "FS_NOT_OBSERVED"], remedied.Select(error => error.Code));
        // cause 必须指回各自的原错，不是第一条。
        Assert.Equal([sources[0], sources[1]], remedied.Select(error => error.InnerException!));
    }

    /// <summary>一比一 <c>:39</c>：其它码的 <see cref="FsError"/> 原样返回同一个对象。</summary>
    [Fact]
    public void LeavesOtherCodesUntouched()
    {
        var original = new FsError("no match anywhere", "FS_EDIT_NOT_FOUND");

        Assert.Same(original, FsDiagnostics.RemediateFsError(original, "x"));
    }

    /// <summary>一比一 <c>:44</c>：非 <see cref="FsError"/> 原样返回同一个对象。</summary>
    [Fact]
    public void LeavesNonFsErrorValuesUntouched()
    {
        var original = new InvalidOperationException("boom");

        Assert.Same(original, FsDiagnostics.RemediateFsError(original, "x"));
        Assert.Null(FsDiagnostics.RemediateFsError(null, "x"));
    }
}
