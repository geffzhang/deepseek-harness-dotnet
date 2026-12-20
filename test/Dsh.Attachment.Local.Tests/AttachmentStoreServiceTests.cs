namespace Dsh.Attachment.Local.Tests;

using Dsh.Ai;
using Dsh.Cordis;

/// <summary>§1093：本地附件存储的 Cordis 服务装配、配置解析与占位拒绝。</summary>
public sealed class AttachmentStoreServiceTests
{
    [Fact]
    public async Task PluginMountsRealStoreAsAttachmentsServiceAndOverridesAllOperations()
    {
        var temp = TestSupport.NewTempRoot();
        var ctx = new Context();
        try
        {
            var fiber = await ctx.Plugin(
                LocalAttachmentStore.Plugin,
                new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["dshHome"] = temp,
                    ["maxImagesPerMessage"] = 3,
                    ["imageCompressionConcurrency"] = 1,
                }).AwaitAsync();

            var service = ctx.Get<AttachmentStore>(AttachmentStore.ServiceName, strict: false);
            var store = Assert.IsType<LocalAttachmentStore>(service);
            Assert.True(service!.IsMounted);
            Assert.Equal(Path.Join(temp, "attachments", "v1"), store.Root);
            Assert.Equal(3, store.ImageLimits.MaxImagesPerMessage);
            Assert.Equal(1, store.ImageCompressionConcurrency);

            var png = TestSupport.Png();
            await service.ValidateImageAsync(new SaveImageAttachment(png, ImageMediaType.Png));
            var references = await service.SaveImagesAsync(
                [new SaveImageAttachment(png, ImageMediaType.Png, "one.png")]);
            var reference = Assert.Single(references);
            Assert.Equal(png, (await service.ReadImageAsync(reference)).Data);
            Assert.Equal(store.ImageHostPath(reference), service.ImageHostPath(reference));
            Assert.StartsWith(store.Root, service.ImageHostPath(reference), StringComparison.Ordinal);

            var fileBytes = new byte[] { 1, 2, 3 };
            var file = await service.SaveFileAsync(new SaveFileAttachment(fileBytes, "a.bin"));
            Assert.Equal(store.FileHostPath(file), service.FileHostPath(file));
            Assert.Contains("files", service.FileHostPath(file), StringComparison.Ordinal);
            var chunks = new List<byte[]>();
            await foreach (var chunk in service.ReadFileStream(file))
            {
                chunks.Add(chunk);
            }
            Assert.Equal(fileBytes, chunks.SelectMany(chunk => chunk).ToArray());

            var request = await service.ReadImageRequestAsync(
                reference, new ImageRequestTarget(1, 1, 1024));
            Assert.Equal(png, request.Data);

            await fiber.DisposeAsync();
            Assert.Null(ctx.Get<AttachmentStore>(AttachmentStore.ServiceName, strict: false));
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
            TestSupport.ForceDelete(temp);
        }
    }

    [Fact]
    public void ParseConfigReadsEveryUpstreamKeyDefaultsTypedAndRejectsInvalidShapes()
    {
        var typed = new AttachmentLocalConfig
        {
            DshHome = "/tmp/dsh-home",
            MaxImageBytes = 1,
            MaxImagesPerMessage = 2,
            MaxMessageImageBytes = 3,
            MaxImagePixels = 4,
            MaxImageDimension = 5,
            NormalizedImageMaxPixels = 6,
            NormalizedImageMaxDimension = 7,
            NormalizedImageMaxBytes = 8,
            ImageCompressionConcurrency = 2,
        };
        Assert.Same(typed, LocalAttachmentStore.ParseConfig(typed));
        Assert.Equal(new AttachmentLocalConfig(), LocalAttachmentStore.ParseConfig(null));

        var parsed = LocalAttachmentStore.ParseConfig(new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["dshHome"] = "/tmp/dsh-home",
            ["maxImageBytes"] = 1L,
            ["maxImagesPerMessage"] = 2,
            ["maxMessageImageBytes"] = 3L,
            ["maxImagePixels"] = 4L,
            ["maxImageDimension"] = 5,
            ["normalizedImageMaxPixels"] = 6L,
            ["normalizedImageMaxDimension"] = 7,
            ["normalizedImageMaxBytes"] = 8L,
            ["imageCompressionConcurrency"] = 2,
        });
        Assert.Equal(typed, parsed);

        Assert.Throws<InvalidOperationException>(() => LocalAttachmentStore.ParseConfig("not-a-config"));
        Assert.Throws<InvalidOperationException>(() => LocalAttachmentStore.ParseConfig(
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["dshHome"] = 42 }));
        Assert.Throws<InvalidOperationException>(() => LocalAttachmentStore.ParseConfig(
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["maxImageBytes"] = "12" }));
        Assert.Throws<InvalidOperationException>(() => LocalAttachmentStore.ParseConfig(
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["maxImagesPerMessage"] = 1.5 }));
        Assert.Throws<InvalidOperationException>(() => LocalAttachmentStore.ParseConfig(
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["maxImageDimension"] = 1L << 40 }));
    }

    [Fact]
    public async Task InstallIsIdempotentAndRefusesPlaceholderRegisteredByModelRuntime()
    {
        var temp = TestSupport.NewTempRoot();
        var ctx = new Context();
        var placeholderCtx = new Context();
        try
        {
            var first = LocalAttachmentStore.Install(
                ctx, new AttachmentLocalConfig { DshHome = temp });
            Assert.IsType<LocalAttachmentStore>(first);
            Assert.True(first.IsMounted);
            Assert.Same(first, LocalAttachmentStore.Install(ctx, new AttachmentLocalConfig()));

            _ = placeholderCtx.Provide(AttachmentStore.ServiceName, new HostPathAttachmentStore());
            var error = Assert.Throws<InvalidOperationException>(
                () => LocalAttachmentStore.Install(placeholderCtx));
            Assert.Equal(
                "attachment-local: an attachments placeholder is already registered; mount attachment-local before constructing LlmRuntime",
                error.Message);
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
            await placeholderCtx.Fiber.DisposeAsync();
            TestSupport.ForceDelete(temp);
        }
    }
}
