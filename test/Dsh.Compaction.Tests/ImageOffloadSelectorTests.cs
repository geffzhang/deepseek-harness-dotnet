namespace Dsh.Compaction.Tests;

using Dsh.Ai;
using Dsh.Session;

/// <summary>
/// 图片卸载选择的判据（上游 <c>compaction-image-offload/src/image-offload.ts</c> 的选择部分）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 这一组最要紧的是「索引含已卸载」。</b> 索引是"这条消息里的第几张图"这个**位置身份**，
/// 不是"第几张还没卸载的图"。若只数未卸载的，写入的索引会指到别的图上——
/// 而占位符替换按索引匹配，那时卸载的就是**错的那张**。
/// </para>
/// </remarks>
public sealed class ImageOffloadSelectorTests
{
    private static ImageBlock Img(string id = "att", bool offloaded = false) =>
        new(
            new ImageAttachmentRef(
                AttachmentId: new AttachmentId(id),
                MediaType: ImageMediaType.Png,
                Bytes: 1,
                Width: 1,
                Height: 1),
            Offloaded: offloaded);

    private static ImageOffloadSource Input(int seq, params ContentBlock[] blocks) =>
        new(new SessionSeq(seq), IsInputEvent: true, blocks);

    private static ImageOffloadSource Assistant(int seq, params ContentBlock[] blocks) =>
        new(new SessionSeq(seq), IsInputEvent: false, blocks);

    [Fact]
    public void SelectsTheOldestImageOccurrences()
    {
        var sources = new[]
        {
            Input(1, Img("a")),
            Input(2, Img("b")),
            Input(3, Img("c")),
        };

        var targets = ImageOffloadSelector.SelectOldest(sources, count: 2);

        Assert.Equal(2, targets.Count);
        Assert.Equal(new SessionSeq(1), targets[0].Seq);
        Assert.Equal([0], targets[0].ImageIndexes);
        Assert.Equal(new SessionSeq(2), targets[1].Seq);
    }

    [Fact]
    public void ExcludesAssistantEvents()
    {
        // ⚠️ Assistant 节点承载模型输出。卸载它不解决"输入太大"，只会让历史不完整。
        var sources = new[]
        {
            Assistant(1, Img("a")),
            Input(2, Img("b")),
        };

        var targets = ImageOffloadSelector.SelectOldest(sources, count: 1);

        Assert.Single(targets);
        Assert.Equal(new SessionSeq(2), targets[0].Seq);
    }

    [Fact]
    public void CountsImageIndexesIncludingAlreadyOffloadedOnes()
    {
        // ⚠️ 本片最要紧的一格。
        //    一条消息里： [图0 已卸载] [图1 未卸载]
        //    要卸载的目标是**索引 1**，不是索引 0——索引是位置身份，含已卸载的那些。
        //    若只数未卸载的，会写成索引 0 ⇒ 替换到那张已经卸载的图上，而真正该卸的没卸。
        var sources = new[] { Input(1, Img("a", offloaded: true), Img("b")) };

        var targets = ImageOffloadSelector.SelectOldest(sources, count: 1);

        var target = Assert.Single(targets);
        Assert.Equal([1], target.ImageIndexes);
    }

    [Fact]
    public void SkipsAlreadyOffloadedOccurrences()
    {
        // 已卸载的跳过（不重复卸载），但它的索引照数。
        var sources = new[] { Input(1, Img("a", offloaded: true), Img("b")) };

        var targets = ImageOffloadSelector.SelectOldest(sources, count: 5);

        // 只有一个未卸载的出现可挑，所以只挑到它一个。
        var target = Assert.Single(targets);
        Assert.Equal([1], target.ImageIndexes);
    }

    [Fact]
    public void PicksMultipleImagesWithinOneMessage()
    {
        var sources = new[] { Input(1, Img("a"), new TextBlock("x"), Img("b"), Img("c")) };

        var targets = ImageOffloadSelector.SelectOldest(sources, count: 2);

        var target = Assert.Single(targets);
        Assert.Equal([0, 1], target.ImageIndexes);
    }

    [Fact]
    public void StopsOnceTheCountIsReached()
    {
        // ⚠️ 够了就停，不多挑——卸载是持久修复，多卸一张就是多丢一张图。
        var sources = new[]
        {
            Input(1, Img("a")),
            Input(2, Img("b")),
            Input(3, Img("c")),
        };

        var targets = ImageOffloadSelector.SelectOldest(sources, count: 1);

        Assert.Single(targets);
        Assert.Equal(new SessionSeq(1), targets[0].Seq);
    }

    [Fact]
    public void ReturnsEmptyWhenNothingRemainsToOffload()
    {
        var sources = new[] { Input(1, Img("a", offloaded: true)) };

        Assert.Empty(ImageOffloadSelector.SelectOldest(sources, count: 1));
    }

    [Fact]
    public void ReturnsEmptyForAZeroCount()
    {
        var sources = new[] { Input(1, Img("a")) };

        Assert.Empty(ImageOffloadSelector.SelectOldest(sources, count: 0));
    }

    [Fact]
    public void IgnoresMessagesWithNoImages()
    {
        // 没有图片的事件不该产生目标项——空目标列表会被写进一个无意义的 decision 事件。
        var sources = new[]
        {
            Input(1, new TextBlock("no images here")),
            Input(2, Img("a")),
        };

        var targets = ImageOffloadSelector.SelectOldest(sources, count: 1);

        var target = Assert.Single(targets);
        Assert.Equal(new SessionSeq(2), target.Seq);
    }

    [Fact]
    public void PreservesRequestOrderAcrossMessages()
    {
        // 顺序按传入顺序（= 失败请求里的顺序），不是按序号大小重排。
        var sources = new[]
        {
            Input(5, Img("a")),
            Input(2, Img("b")),
        };

        var targets = ImageOffloadSelector.SelectOldest(sources, count: 2);

        Assert.Equal(new SessionSeq(5), targets[0].Seq);
        Assert.Equal(new SessionSeq(2), targets[1].Seq);
    }

    [Fact]
    public void RejectsANegativeCount()
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => ImageOffloadSelector.SelectOldest([], count: -1));
    }

    [Fact]
    public void HandlesAnEmptySourceList()
    {
        Assert.Empty(ImageOffloadSelector.SelectOldest([], count: 3));
    }
}
