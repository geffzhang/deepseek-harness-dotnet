namespace Dsh.Rpc.Host.Tests;

using Dsh.Rpc;
using Dsh.Rpc.Host;

/// <summary>
/// strict codec 的二进制附件通道：JSON 留 null 占位，字节走平行附件表，一引用一取。
/// </summary>
public sealed class RemoteAttachmentCodecTests
{
    [Fact]
    public void T2501NestedBytesRoundTripThroughThePlaceholderTable()
    {
        var content = new byte[] { 137, 80, 78, 71 };
        var value = new Dictionary<string, object?>
        {
            ["files"] = new List<object?>
            {
                new Dictionary<string, object?> { ["content"] = content, ["name"] = "a" },
            },
        };

        var encoded = RemoteAttachmentCodec.Encode(value);

        Assert.Equal("{\"files\":[{\"content\":null,\"name\":\"a\"}]}", encoded.ValueJson);
        var attachment = Assert.Single(encoded.Attachments);
        Assert.Equal(
            ["files", "[0]", "content"],
            attachment.Attachment.Path.Select(step => step.ToString()));

        var decoded = Assert.IsType<Dictionary<string, object?>>(
            RemoteAttachmentCodec.Decode(encoded.ValueJson, [attachment.Attachment]));
        var files = Assert.IsType<List<object?>>(decoded["files"]);
        var file = Assert.IsType<Dictionary<string, object?>>(Assert.Single(files));
        Assert.Equal(content, Assert.IsType<byte[]>(file["content"]));
        Assert.Equal("a", file["name"]);
    }

    [Fact]
    public void T2502RootBytesRoundTripWithAnEmptyPath()
    {
        var encoded = RemoteAttachmentCodec.Encode(new byte[] { 1, 2, 3 });

        Assert.Equal("null", encoded.ValueJson);
        Assert.Empty(Assert.Single(encoded.Attachments).Attachment.Path);

        var decoded = RemoteAttachmentCodec.Decode(encoded.ValueJson,
            [Assert.Single(encoded.Attachments).Attachment]);
        Assert.Equal(new byte[] { 1, 2, 3 }, Assert.IsType<byte[]>(decoded));
    }

    [Fact]
    public void T2503ReusingOneAttachmentPathIsRejected()
    {
        var encoded = RemoteAttachmentCodec.Encode(
            new Dictionary<string, object?> { ["content"] = new byte[] { 1 } });
        var attachment = Assert.Single(encoded.Attachments).Attachment;

        Assert.Throws<RemoteAttachmentException>(() =>
            RemoteAttachmentCodec.Decode(encoded.ValueJson, [attachment, attachment]));
    }

    [Fact]
    public void T2504AnAttachmentPathThatDoesNotExistIsRejected()
    {
        var encoded = RemoteAttachmentCodec.Encode("plain");
        var missing = new RemoteAttachment(
            [RemoteAttachmentPathStep.OfField("missing")],
            [1]);

        Assert.Throws<RemoteAttachmentException>(() =>
            RemoteAttachmentCodec.Decode(encoded.ValueJson, [missing]));
    }

    [Fact]
    public void T2505AnOccupiedPlaceholderIsRejected()
    {
        var attachment = new RemoteAttachment(
            [RemoteAttachmentPathStep.OfField("content")],
            [1]);

        Assert.Throws<RemoteAttachmentException>(() =>
            RemoteAttachmentCodec.Decode("{\"content\":7}", [attachment]));
    }

    [Fact]
    public void T2506TheWireStoreHandsOutEachAttachmentExactlyOnce()
    {
        var encoded = RemoteAttachmentCodec.Encode(
            new Dictionary<string, object?> { ["content"] = new byte[] { 1 } });
        var reference = Assert.Single(encoded.Attachments).Reference;

        Assert.True(encoded.Store.TryTake(reference, out var first));
        Assert.Equal(new byte[] { 1 }, first);
        Assert.False(encoded.Store.TryTake(reference, out var second));
        Assert.Empty(second);
    }

    [Fact]
    public void T2507BytesNeverBecomeANumericJsonArray()
    {
        var encoded = RemoteAttachmentCodec.Encode(
            new Dictionary<string, object?> { ["data"] = new byte[] { 137, 80 } });

        Assert.Contains("\"data\":null", encoded.ValueJson, StringComparison.Ordinal);
        Assert.DoesNotContain("137", encoded.ValueJson, StringComparison.Ordinal);
    }
}
