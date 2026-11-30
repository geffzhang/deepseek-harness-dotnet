namespace Dsh.Rpc.Host.Tests;

using System.Text.Json;
using System.Text.Json.Nodes;
using Dsh.Rpc;
using Dsh.Rpc.Host;

/// <summary>
/// multipart 帧化：metadata 表 + bytes-N part，严格校验重复/越界/占用。
/// </summary>
public sealed class RemoteMultipartCodecTests
{
    [Fact]
    public void T2515NestedBytesSurviveTheMultipartRoundTrip()
    {
        var bytes = new byte[] { 137, 80, 78, 71 };
        var encoded = RemoteAttachmentCodec.Encode(
            new Dictionary<string, object?>
            {
                ["files"] = new List<object?>
                {
                    new Dictionary<string, object?> { ["content"] = bytes, ["name"] = "a" },
                },
            });

        var message = RemoteMultipartCodec.Frame(encoded);
        var decoded = Assert.IsType<Dictionary<string, object?>>(RemoteMultipartCodec.Parse(message));
        var files = Assert.IsType<List<object?>>(decoded["files"]);
        var file = Assert.IsType<Dictionary<string, object?>>(Assert.Single(files));

        Assert.Equal(bytes, Assert.IsType<byte[]>(file["content"]));
        Assert.Equal("a", file["name"]);
    }

    [Fact]
    public void T2516TheMetadataTableCarriesPathCodecAndPartId()
    {
        var encoded = RemoteAttachmentCodec.Encode(
            new Dictionary<string, object?> { ["content"] = new byte[] { 1 } });

        var message = RemoteMultipartCodec.Frame(encoded);
        using var document = JsonDocument.Parse(message.MetadataJson);
        var root = document.RootElement;
        var metadata = Assert.Single(root.GetProperty("attachments").EnumerateArray());

        Assert.Equal("{\"content\":null}", root.GetProperty("value").GetRawText());
        Assert.Equal(["content"], metadata.GetProperty("path").EnumerateArray().Select(x => x.GetString()));
        Assert.Equal("bytes", metadata.GetProperty("codec").GetString());
        Assert.Equal("bytes-0", metadata.GetProperty("part").GetString());
        Assert.True(message.Parts.ContainsKey("bytes-0"));
    }

    [Fact]
    public void T2517DuplicatePartIdsAreRejected()
    {
        var message = WithMetadata(RemoteMultipartCodec.Frame(
            RemoteAttachmentCodec.Encode(new Dictionary<string, object?> { ["a"] = new byte[] { 1 } })),
            metadata =>
            {
                metadata["value"]!["b"] = null;
                var table = metadata["attachments"]!.AsArray();
                var clone = table[0]!.DeepClone();
                clone["path"] = new JsonArray("b");
                table.Add(clone);
            });

        Assert.Throws<RemoteAttachmentException>(() => RemoteMultipartCodec.Parse(message));
    }

    [Fact]
    public void T2518AnUnclaimedPartIsRejected()
    {
        var framed = RemoteMultipartCodec.Frame(
            RemoteAttachmentCodec.Encode(new Dictionary<string, object?> { ["a"] = new byte[] { 1 } }));
        var message = new RemoteMultipartMessage(
            framed.MetadataJson,
            new Dictionary<string, byte[]>(framed.Parts)
            {
                ["bytes-99"] = [9],
            });

        Assert.Throws<RemoteAttachmentException>(() => RemoteMultipartCodec.Parse(message));
    }

    [Fact]
    public void T2519AMissingPartIsRejected()
    {
        var framed = RemoteMultipartCodec.Frame(
            RemoteAttachmentCodec.Encode(new Dictionary<string, object?> { ["a"] = new byte[] { 1 } }));
        var message = new RemoteMultipartMessage(
            framed.MetadataJson,
            new Dictionary<string, byte[]>(StringComparer.Ordinal));

        Assert.Throws<RemoteAttachmentException>(() => RemoteMultipartCodec.Parse(message));
    }

    [Fact]
    public void T2520OverlappingPathsAreRejected()
    {
        var encoded = RemoteAttachmentCodec.Encode(
            new Dictionary<string, object?> { ["a"] = new byte[] { 1 } });
        var framed = RemoteMultipartCodec.Frame(encoded);
        var message = WithMetadata(framed, metadata =>
        {
            var table = metadata["attachments"]!.AsArray();
            var nested = table[0]!.DeepClone();
            nested["path"] = new JsonArray("a", "child");
            nested["part"] = "bytes-1";
            table.Add(nested);
        });
        var parts = new Dictionary<string, byte[]>(framed.Parts) { ["bytes-1"] = [2] };
        message = message with { Parts = parts };

        var failure = Assert.Throws<RemoteAttachmentException>(() => RemoteMultipartCodec.Parse(message));
        Assert.Contains("overlap", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void T2521AStringZeroAndAnArrayIndexAreDifferentPaths()
    {
        var encoded = RemoteAttachmentCodec.Encode(
            new Dictionary<string, object?>
            {
                ["0"] = new byte[] { 1 },
                ["list"] = new List<object?> { new byte[] { 2 } },
            });

        var decoded = Assert.IsType<Dictionary<string, object?>>(
            RemoteMultipartCodec.Parse(RemoteMultipartCodec.Frame(encoded)));

        Assert.Equal(new byte[] { 1 }, Assert.IsType<byte[]>(decoded["0"]));
        var list = Assert.IsType<List<object?>>(decoded["list"]);
        Assert.Equal(new byte[] { 2 }, Assert.IsType<byte[]>(Assert.Single(list)));
    }

    [Fact]
    public void T2522AFrameCannotTakeTheSameAttachmentTwice()
    {
        var encoded = RemoteAttachmentCodec.Encode(
            new Dictionary<string, object?> { ["content"] = new byte[] { 1 } });
        _ = RemoteMultipartCodec.Frame(encoded);

        Assert.Throws<RemoteAttachmentException>(() => RemoteMultipartCodec.Frame(encoded));
    }

    [Fact]
    public void T2523AnRpcIdBindsTheResponseToItsCall()
    {
        var encoded = RemoteAttachmentCodec.Encode(
            new Dictionary<string, object?> { ["content"] = new byte[] { 1 } });
        var message = RemoteMultipartCodec.Frame(encoded, "rpc-7");

        var decoded = Assert.IsType<Dictionary<string, object?>>(
            RemoteMultipartCodec.Parse(message, "rpc-7"));
        Assert.Equal(new byte[] { 1 }, Assert.IsType<byte[]>(decoded["content"]));

        var failure = Assert.Throws<RemoteAttachmentException>(
            () => RemoteMultipartCodec.Parse(message, "rpc-9"));
        Assert.Contains("another rpc id", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void T2524ACancelledCallDiscardsItsLateBinaryResponse()
    {
        var encoded = RemoteAttachmentCodec.Encode(
            new Dictionary<string, object?> { ["content"] = new byte[] { 1 } });
        var message = RemoteMultipartCodec.Frame(encoded, "rpc-7");

        Assert.False(RemoteMultipartCodec.TryParse(message, "rpc-7", cancelled: true, out var result));
        Assert.Null(result);
        Assert.True(RemoteMultipartCodec.TryParse(message, "rpc-7", cancelled: false, out _));
    }

    [Fact]
    public void T2525AnAttachmentCannotOccupyTheMetadataPart()
    {
        var framed = RemoteMultipartCodec.Frame(
            RemoteAttachmentCodec.Encode(new Dictionary<string, object?> { ["content"] = new byte[] { 1 } }));
        var message = WithMetadata(framed, metadata =>
        {
            metadata["attachments"]![0]!["part"] = "metadata";
        });
        var parts = new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["metadata"] = [1],
        };
        message = message with { Parts = parts };

        Assert.Throws<RemoteAttachmentException>(() => RemoteMultipartCodec.Parse(message));
    }

    [Fact]
    public void T2526AnInvalidPathSegmentIsRejected()
    {
        var message = WithMetadata(RemoteMultipartCodec.Frame(
            RemoteAttachmentCodec.Encode(new Dictionary<string, object?> { ["content"] = new byte[] { 1 } })),
            metadata =>
            {
                metadata["attachments"]![0]!["path"] = new JsonArray("content", true);
            });

        var failure = Assert.Throws<RemoteAttachmentException>(() => RemoteMultipartCodec.Parse(message));
        Assert.Contains("path segment", failure.Message, StringComparison.Ordinal);
    }

    private static RemoteMultipartMessage WithMetadata(
        RemoteMultipartMessage message,
        Action<JsonObject> change)
    {
        var metadata = JsonNode.Parse(message.MetadataJson)!.AsObject();
        change(metadata);
        return new RemoteMultipartMessage(metadata.ToJsonString(), message.Parts, message.RpcId);
    }
}
