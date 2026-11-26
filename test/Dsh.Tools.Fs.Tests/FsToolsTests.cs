namespace Dsh.Tools.Fs.Tests;

using Dsh.Cordis;
using Dsh.Tools.Fs;

/// <summary>
/// 工具族装配（上游 <c>tool-fs/src/index.ts</c>）。
/// </summary>
/// <remarks>
/// <b>正向装配没有判据</b>：它要把 <c>ToolRuntime</c> 真正装起来（注册表、审批、工作目录一串），
/// 那条链在 `Dsh.Cli`／boot 的集成判据里跑。这里钉的是**本层自己的两格**：
/// 缺 <c>tools</c> 时响亮失败，以及读上限的归一。
/// </remarks>
public sealed class FsToolsTests
{
    [Fact]
    public void T2366ApplyingWithoutTheToolsServiceFailsLoudly()
    {
        var ctx = new Context();

        // ⚠️ 缺 tools 时不能"装上了但一个工具都没注册"：那种组合看起来像部署成功，
        //    而模型只是永远看不到这些工具——最难查的一类故障。
        var error = Assert.Throws<InvalidOperationException>(() => FsTools.Apply(ctx, config: null));
        Assert.Contains("tools service", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void T2367TheReadCapsDefaultAndCanBeOverridden()
    {
        var defaults = FsTools.CapsFrom(null);
        Assert.Equal(FsReadToolArgs.DefaultLimit, defaults.Limit);
        Assert.Equal(FsReadRender.DefaultMaxLineLength, defaults.MaxLineLength);
        Assert.Equal(FsReadRender.DefaultMaxBytes, defaults.MaxBytes);
        Assert.Equal(FsReadToolArgs.DefaultStreamMinSize, defaults.StreamMinSize);

        // 只覆盖一格，其余保持默认——不是"给了配置就整份替换"。
        var overridden = FsTools.CapsFrom(new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["limit"] = 10,
        });
        Assert.Equal(10, overridden.Limit);
        Assert.Equal(FsReadRender.DefaultMaxBytes, overridden.MaxBytes);

        _ = Assert.Throws<InvalidOperationException>(() => FsTools.CapsFrom("not a config"));
    }
}
