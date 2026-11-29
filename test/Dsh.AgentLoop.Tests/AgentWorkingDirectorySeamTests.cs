namespace Dsh.AgentLoop.Tests;

using Dsh.AgentLoop;
using Dsh.Cordis;
using Dsh.Infra;
using Dsh.Session.Projection;
using Dsh.WorkingDirectory;

/// <summary>
/// `C315`：`ensure` 一格——代理 → 会话目录，并确保目录真的存在。
/// </summary>
public sealed class AgentWorkingDirectorySeamTests
{
    [Fact]
    public async Task T2426EnsureCreatesTheDirectoryAndRejectsNonAgents()
    {
        var root = Path.Combine(Path.GetTempPath(), $"dsh-wd-seam-{Guid.NewGuid():N}");
        var target = Path.Join(root, "child");
        try
        {
            var seam = new AgentWorkingDirectorySeam(new FixedSubject(target));
            var resolved = await seam.EnsureAsync(new object(), new AbortController().Signal);

            Assert.Equal(target, resolved);
            Assert.True(Directory.Exists(target));

            var ctx = new Context();
            _ = await ctx.Plugin(SessionProjectionRegistry.Plugin).AwaitAsync();
            var directories = new WorkingDirectoryService(ctx, root);
            var subject = new WorkingDirectoryAgentSubject(directories);
            Assert.Throws<InvalidOperationException>(() => subject.DirectoryOf(new object()));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    private sealed class FixedSubject(string path) : IWorkingDirectoryAgentSubject
    {
        public string DirectoryOf(object agent) => path;
    }
}
