namespace Dsh.Desktop.Host.Tests;

using Dsh.Ai;
using Dsh.Attachment.Local;
using Dsh.TestSupport.Fixtures;

/// <summary>§1093：桌面宿主装配本地附件存储服务。</summary>
public sealed class DesktopAttachmentTests
{
    private const string PngBase64 =
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAIAAACQd1PeAAAACXBIWXMAAAPoAAAD6AG1e1JrAAAADElEQVQImWNgZGIGAAAOAAeCcsnOAAAAAElFTkSuQmCC";

    [Fact]
    public async Task DesktopMountsConfiguredLocalAttachmentStoreAsAttachmentsService()
    {
        using var fixture = FileSystemFixture.Create("dsh-desktop-attachment");
        var dshHome = fixture.PathOf("dsh-home");
        var result = await DesktopHost.StartAsync(
            fixture.Root,
            fixture.PathOf("config.json"),
            new DesktopHostOptions
            {
                Attachments = new AttachmentLocalConfig { DshHome = dshHome },
            });

        var service = result.Context.Get<AttachmentStore>(AttachmentStore.ServiceName, strict: false);
        var store = Assert.IsType<LocalAttachmentStore>(service);
        Assert.True(store.IsMounted);
        Assert.Equal(Path.Join(dshHome, "attachments", "v1"), store.Root);

        var png = Convert.FromBase64String(PngBase64);
        var reference = await store.SaveImageAsync(
            new SaveImageAttachment(png, ImageMediaType.Png, "pixel.png"));
        Assert.Equal(png, await File.ReadAllBytesAsync(store.ImageHostPath(reference)));
    }
}
