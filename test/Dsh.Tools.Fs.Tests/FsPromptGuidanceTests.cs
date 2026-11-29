namespace Dsh.Tools.Fs.Tests;

using Dsh.Cordis;
using Dsh.Scope;
using Dsh.SystemPrompt;
using Dsh.Tools;
using Dsh.Tools.Fs;

using PromptService = Dsh.SystemPrompt.SystemPrompt;

/// <summary>
/// `C395`：文件工具的三段引导是**按作用域求值**的条件文案，不是三条静态句子。
/// </summary>
public sealed class FsPromptGuidanceTests
{
    private const string ReadLine =
        "Use the read tool — not shell commands like cat — to inspect text files.";
    private const string WriteLine =
        "Read an existing file before overwriting it with write (the default fs-observation-policy requires it)";
    private const string EditLine =
        "Read a file before editing it (the default fs-observation-policy requires it)";

    [Fact]
    public void T2405AllThreeGuidancesAppearWhereTheirToolsAreRegistered()
    {
        var (ctx, prompt, runtime) = Mount();

        var rendered = Render(prompt, null);

        Assert.Contains(ReadLine, rendered, StringComparison.Ordinal);
        Assert.Contains(WriteLine + " and prefer edit for targeted changes.", rendered, StringComparison.Ordinal);
        Assert.Contains(EditLine, rendered, StringComparison.Ordinal);
    }

    [Fact]
    public void T2406AMaskedToolTakesItsGuidanceWithIt()
    {
        var (ctx, prompt, runtime) = Mount();
        var scoped = Scope.Mint(ctx, new object());

        // ⚠️ 只遮蔽 read/edit：write 还在，但"prefer edit"那半句必须跟着 edit 一起消失。
        _ = runtime.Restrict(new ToolRestriction(Deny: ["read", "edit"]), scoped.Ctx);

        var rendered = Render(prompt, scoped.Key);

        Assert.DoesNotContain(ReadLine, rendered, StringComparison.Ordinal);
        Assert.DoesNotContain(EditLine, rendered, StringComparison.Ordinal);
        Assert.Contains(WriteLine + ".", rendered, StringComparison.Ordinal);
        Assert.DoesNotContain("prefer edit", rendered, StringComparison.Ordinal);
        // 反向对照：全局视图仍有三段，证明不是装配没生效。
        Assert.Contains(ReadLine, Render(prompt, null), StringComparison.Ordinal);
    }

    private static (Context Ctx, PromptService Prompt, ToolRuntime Runtime) Mount()
    {
        var ctx = new Context();
        var prompt = new PromptService(ctx, new SystemPromptConfig());
        var runtime = new ToolRuntime(ctx, new ToolRuntimeConfig());
        FsTools.Apply(ctx, config: null);
        return (ctx, prompt, runtime);
    }

    private static string Render(PromptService prompt, object? scope) =>
        PromptRender.RenderPrompt(prompt.Assemble(new AssembleContext { Scope = scope }));
}
