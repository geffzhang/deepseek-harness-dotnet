namespace Dsh.Llm.Tests;

using Dsh.Ai;
using Dsh.Cordis;

/// <summary>§1093：<see cref="LlmRuntime"/> 对 <c>attachments</c> 服务的占位与不覆盖语义。</summary>
public sealed class AttachmentServicePlaceholderTests
{
    private sealed class MountedStore : AttachmentStore
    {
        public override bool IsMounted => true;

        public override ImageAttachmentLimits ImageLimits =>
            throw new NotSupportedException("not used by this fixture");

        public override Task ValidateImageAsync(SaveImageAttachment input) =>
            Task.CompletedTask;

        public override Task<ImageAttachmentRef> SaveImageAsync(SaveImageAttachment input) =>
            Task.FromException<ImageAttachmentRef>(new NotSupportedException("not used by this fixture"));

        public override Task<StoredImageAttachment> ReadImageAsync(
            ImageAttachmentRef reference,
            CancellationToken cancellationToken = default) =>
            Task.FromException<StoredImageAttachment>(new NotSupportedException("not used by this fixture"));
    }

    [Fact]
    public async Task ModelRuntimeProvidesHostPathPlaceholderWhenAttachmentsServiceIsAbsent()
    {
        var ctx = new Context();
        try
        {
            _ = new LlmRuntime(ctx);
            var store = ctx.Get<AttachmentStore>(AttachmentStore.ServiceName);
            var placeholder = Assert.IsType<HostPathAttachmentStore>(store);
            Assert.False(placeholder.IsMounted);

            var file = new FileAttachmentRef(
                new AttachmentId("sha256:" + new string('a', 64)), "notes.txt", 3);
            Assert.Null(placeholder.FileHostPath(file));
            placeholder.Register(file, "/host/notes.txt");
            Assert.Equal("/host/notes.txt", placeholder.FileHostPath(file));
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task ModelRuntimeDoesNotOverwriteAnAlreadyMountedAttachmentStore()
    {
        var ctx = new Context();
        try
        {
            var mounted = new MountedStore();
            _ = ctx.Provide(AttachmentStore.ServiceName, mounted);
            _ = new LlmRuntime(ctx);

            Assert.Same(mounted, ctx.Get<AttachmentStore>(AttachmentStore.ServiceName, strict: false));
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
        }
    }
}
