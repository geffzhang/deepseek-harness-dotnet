namespace Dsh.Llm.Tests;

using Dsh.Ai;
using Dsh.Fs.Local;

/// <summary>
/// `C083`：附件可读路径是**两步**——attachments 给宿主路径，fs 给执行世界路径。
/// 这里钉住真运行时的公开入口 <c>FileRequestText</c>，而不是只判 helper 或注释。
/// </summary>
public sealed class AttachmentReadPathTests
{
    [Fact]
    public void T2416ARegisteredAttachmentGetsAReadOnlyPathOnlyThroughBothServices()
    {
        using var fixture = new LlmFixture();
        var reference = new FileAttachmentRef(
            new AttachmentId("sha256:01234567"), "notes.md", 12);

        // 空表等价于上游两个基类默认同时生效的真实部署形态。
        Assert.Contains("cannot access a readable path", fixture.Runtime.FileRequestText(reference), StringComparison.Ordinal);

        var store = fixture.Context.Get<AttachmentStore>(AttachmentStore.ServiceName)
            ?? throw new InvalidOperationException("attachment service was not mounted by LlmRuntime");
        var root = Path.Combine(Path.GetTempPath(), $"dsh-attachment-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            _ = new LocalFileSystem(fixture.Context, new LocalFileSystemConfig(Cwd: root));
            var hostPath = Path.Combine(root, "notes.md");
            store.Register(reference, hostPath);

            var text = fixture.Runtime.FileRequestText(reference);
            Assert.Contains("verbatim read-only copy saved at", text, StringComparison.Ordinal);
            // 正文里的路径是 JSON 引用过的（反斜杠转义），用独立 oracle 逐字对撞。
            Assert.Equal(
                ContentProjections.FileHandleText(reference, Path.GetFullPath(hostPath)),
                text);

            // 正对照：另一个没登记过的引用仍走"无路径"那一句。
            var other = new FileAttachmentRef(new AttachmentId("sha256:89abcdef"), "other.md", 3);
            Assert.Contains("cannot access a readable path", fixture.Runtime.FileRequestText(other), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
