namespace Dsh.Sdk.Tests;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Sdk;

/// <summary>
/// SdkServer 的图片存储接线：显式实参 &gt; Context 服务 &gt; 缺席。
/// </summary>
public sealed class SdkServerImageStoreWiringTests
{
    [Fact]
    public void T2543ResolveImageStorePrefersTheExplicitArgument()
    {
        var ctx = new Context();
        var service = new FakeStore();
        var explicitStore = new FakeStore();
        _ = ctx.Provide(SdkDirectoryImageStore.ServiceName, service);

        Assert.Same(explicitStore, SdkServer.ResolveImageStore(ctx, explicitStore));
        Assert.Same(service, SdkServer.ResolveImageStore(ctx));
        Assert.Same(ctx.Get<ISdkImageStore>(SdkDirectoryImageStore.ServiceName, strict: false), service);
    }

    [Fact]
    public void T2544AnEmptyContextHasNoImageStore()
    {
        var ctx = new Context();

        Assert.Null(SdkServer.ResolveImageStore(ctx));
    }

    private sealed class FakeStore : ISdkImageStore
    {
        public Task<IReadOnlyList<ImageAttachmentRef>> SaveImagesAsync(
            IReadOnlyList<SdkImageSaveInput> inputs) =>
            Task.FromResult<IReadOnlyList<ImageAttachmentRef>>([]);
    }
}
