namespace Dsh.Tools.Tests;

/// <summary>
/// §1172 vendored 真 Node 资产 seam 校验门判据（上游
/// <c>packages/ptc-runtime/ptc-runtime-node/lib/process.js</c>／
/// <c>persistent-process.js</c> 经 <c>porting/scripts/vendor_persistent_process_1152.py</c> 逐字 vendoring）。
/// 校验门在 <see cref="PtcRealNodeProvider.CreateHostRuntime"/> 装配时 fail-closed，
/// 防止宿主控制通道或 TS 剥离 seam 漂移而静默偏离上游执行体。
/// </summary>
public sealed class PtcVendoredAssetSeamTests
{
    private static readonly string PerCallSource = PtcRealNodeProvider.ResolveBootstrapPath(persistent: false);
    private static readonly string PersistentSource = PtcRealNodeProvider.ResolveBootstrapPath(persistent: true);

    [Fact]
    public void T2969VendoredAssetsPassSeamVerificationAndHostRuntimeAssembly()
    {
        PtcRealNodeProvider.VerifyVendoredAssets();
        var host = PtcRealNodeProvider.CreateHostRuntime();
        Assert.True(host.UseNamedPipeControl);
        Assert.Equal(PersistentSource, Assert.IsType<PtcLaunchConfig.NodeScript>(host.Launch).BootstrapPath);
    }

    [Theory]
    [InlineData("Reflect.deleteProperty(process.env, \"DSH_PTC_CONTROL_NAMED_PIPE\")")]
    [InlineData("return openInheritedControlChannel();")]
    public async Task T2966CommonControlChannelSeamDriftIsRejected(string seam)
    {
        var copy = await CopyWithDriftAsync(PerCallSource, seam);
        try
        {
            var error = Assert.Throws<InvalidOperationException>(() =>
                PtcRealNodeProvider.VerifyVendoredAssets(perCallPath: copy));
            Assert.Contains("asset drifted", error.Message);
            Assert.Contains(seam, error.Message);
        }
        finally
        {
            File.Delete(copy);
        }
    }

    [Theory]
    [InlineData("stripProgram(data.code)")]
    [InlineData("const STRIP_PREFIX = \"async function __dsh_program__() {\\n\";")]
    public async Task T2967PerCallTypeStrippingSeamDriftIsRejected(string seam)
    {
        var copy = await CopyWithDriftAsync(PerCallSource, seam);
        try
        {
            var error = Assert.Throws<InvalidOperationException>(() =>
                PtcRealNodeProvider.VerifyVendoredAssets(perCallPath: copy));
            Assert.Contains("asset drifted", error.Message);
            Assert.Contains(seam, error.Message);
        }
        finally
        {
            File.Delete(copy);
        }
    }

    [Theory]
    [InlineData("stripTypeScriptTypes(data.code);")]
    [InlineData("evaluation.finish(prepareException(error, logs.remainingOutputBytes(), data.maxOutputBytes));")]
    public async Task T2968PersistentTypeStrippingSeamDriftIsRejected(string seam)
    {
        var copy = await CopyWithDriftAsync(PersistentSource, seam);
        try
        {
            var error = Assert.Throws<InvalidOperationException>(() =>
                PtcRealNodeProvider.VerifyVendoredAssets(persistentPath: copy));
            Assert.Contains("asset drifted", error.Message);
            Assert.Contains(seam, error.Message);
        }
        finally
        {
            File.Delete(copy);
        }
    }

    private static async Task<string> CopyWithDriftAsync(string source, string seam)
    {
        var text = await File.ReadAllTextAsync(source);
        Assert.Contains(seam, text, StringComparison.Ordinal);
        var path = Path.Combine(Path.GetTempPath(), $"ptc-asset-seam-{Guid.NewGuid():N}.js");
        await File.WriteAllTextAsync(path, text.Replace(seam, "// seam drifted", StringComparison.Ordinal));
        return path;
    }
}
