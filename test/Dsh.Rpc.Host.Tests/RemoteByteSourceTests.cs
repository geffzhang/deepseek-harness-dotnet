namespace Dsh.Rpc.Host.Tests;

using System.Text.Json;
using Dsh.Cordis;
using Dsh.Fs;
using Dsh.Fs.Local;
using Dsh.Rpc;
using Dsh.Rpc.Host;

/// <summary>
/// N029 最后一格：真字节源（Fs）经普通一元远端端点走完附件通道（上游
/// <c>packages/api/workspace-files/tests/binary-rpc.spec.ts</c>）。
/// </summary>
/// <remarks>
/// <b>判的是整条链，不是 codec 单元测试。</b> 真文件 → <see cref="LocalFsByteSource"/> →
/// <see cref="RemoteByteSourceAdapter"/> → <see cref="RemoteInvocationExecutor.InvokeEncodedAsync"/> →
/// <see cref="RemoteMultipartCodec.Frame"/> → <see cref="RemoteMultipartCodec.Parse"/> →
/// 原生 <see cref="byte[]"/>。任何一格把字节退化成文本或数字数组，T2528 都会红。
/// </remarks>
public sealed class RemoteByteSourceTests
{
    [Fact]
    public async Task T2528RealFileBytesTravelThroughTheRemoteAttachmentChannel()
    {
        using var dir = TempDir.Create();
        var data = new byte[] { 0, 128, 255, 1 };
        await File.WriteAllBytesAsync(Path.Combine(dir.Root, "bytes.bin"), data);
        var ctx = Mount(dir.Root, maxBytes: 8, maxFileBytes: 4);

        var frame = RemoteMultipartCodec.Frame(
            await RemoteInvocationExecutor.InvokeEncodedAsync(ctx, Prepare(dir.Root, "bytes.bin")), "rpc-1");

        using var metadata = JsonDocument.Parse(frame.MetadataJson);
        var root = metadata.RootElement;
        // JSON 里是 null 占位，字节走平行 part；metadata.value 是业务的 Result，
        // 所以字节的完整路径是 metadata.value → result.value → data。
        Assert.Equal(JsonValueKind.Null,
            root.GetProperty("value").GetProperty("value").GetProperty("data").ValueKind);
        var entry = Assert.Single(root.GetProperty("attachments").EnumerateArray());
        Assert.Equal("bytes", entry.GetProperty("codec").GetString());
        Assert.Equal("bytes-0", entry.GetProperty("part").GetString());
        Assert.Equal(
            new[] { "value", "data" },
            entry.GetProperty("path").EnumerateArray().Select(step => step.GetString()).ToArray());

        var decoded = Assert.IsType<Dictionary<string, object?>>(RemoteMultipartCodec.Parse(frame, "rpc-1"));
        var value = Assert.IsType<Dictionary<string, object?>>(decoded["value"]);
        Assert.Equal(0, Convert.ToInt64(value["offset"]));
        Assert.Equal(4, Convert.ToInt64(value["bytes"]));
        Assert.True((bool)value["eof"]!);
        Assert.Equal(data, Assert.IsType<byte[]>(value["data"]));
    }

    [Fact]
    public async Task T2529AByteRangeReadsOnlyTheWindowWithoutReadingTheWholeOversizedFile()
    {
        using var dir = TempDir.Create();
        await File.WriteAllBytesAsync(
            Path.Combine(dir.Root, "large.bin"), Enumerable.Range(0, 10).Select(i => (byte)i).ToArray());
        // maxFileBytes=4 小于文件长度：一旦误走整文件读就会 workspace-file/too-large。
        var ctx = Mount(dir.Root, maxBytes: 8, maxFileBytes: 4);

        var window = await ReadAsync(ctx, Prepare(dir.Root, "large.bin", "{\"offset\":7,\"length\":8}"), "rpc-2");
        Assert.Equal(7, Convert.ToInt64(window["offset"]));
        Assert.Equal(10, Convert.ToInt64(window["bytes"]));
        Assert.True((bool)window["eof"]!);
        Assert.Equal(new byte[] { 7, 8, 9 }, Assert.IsType<byte[]>(window["data"]));

        var pastEnd = await ReadAsync(ctx, Prepare(dir.Root, "large.bin", "{\"offset\":10}"), "rpc-3");
        Assert.Equal(10, Convert.ToInt64(pastEnd["offset"]));
        Assert.True((bool)pastEnd["eof"]!);
        Assert.Empty(Assert.IsType<byte[]>(pastEnd["data"]));
    }

    [Fact]
    public async Task T2530FullFileSizeFailureSurfacesTheWorkspaceTooLargeCodeAndDetails()
    {
        using var dir = TempDir.Create();
        await File.WriteAllBytesAsync(Path.Combine(dir.Root, "large"), "12345"u8.ToArray());
        var ctx = Mount(dir.Root, maxBytes: 8, maxFileBytes: 4);

        var failure = await Assert.ThrowsAsync<RemoteInvocationException>(
            () => RemoteInvocationExecutor.InvokeEncodedAsync(ctx, Prepare(dir.Root, "large")));

        Assert.Equal("workspace-file/too-large", failure.Code);
        Assert.NotNull(failure.Details);
        Assert.Equal("large", failure.Details["path"]!.GetValue<string>());
        Assert.Equal(4L, failure.Details["limit"]!.GetValue<long>());
    }

    [Fact]
    public async Task T2531CancellationReachesTheByteSourceWhileAReadIsInFlight()
    {
        using var dir = TempDir.Create();
        await File.WriteAllBytesAsync(Path.Combine(dir.Root, "bytes.bin"), new byte[] { 1, 2, 3 });
        var ctx = new Context();
        var fs = new LocalFileSystem(ctx, new LocalFileSystemConfig(dir.Root, 10 * 1024 * 1024));
        var observer = new CancellationObservingSource(new LocalFsByteSource(fs, 8, 8));
        ctx.Provide(RemoteByteSourceAdapter.RemoteServiceName, new RemoteByteSourceAdapter(observer));

        using var cts = new CancellationTokenSource();
        var pending = RemoteInvocationExecutor.InvokeEncodedAsync(
            ctx, Prepare(dir.Root, "bytes.bin"), cts.Token);
        await observer.Entered.Task;
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        Assert.Equal(cts.Token, observer.ObservedToken);
    }

    private static Context Mount(string root, long maxBytes, long maxFileBytes)
    {
        var ctx = new Context();
        var fs = new LocalFileSystem(ctx, new LocalFileSystemConfig(root, 10 * 1024 * 1024));
        var source = new LocalFsByteSource(fs, maxBytes, maxFileBytes);
        ctx.Provide(RemoteByteSourceAdapter.RemoteServiceName, new RemoteByteSourceAdapter(source));
        return ctx;
    }

    private static RemotePreparedInvocation Prepare(string root, string path, string? rangeJson = null)
    {
        var options = rangeJson is null ? "{}" : $"{{\"range\":{rangeJson}}}";
        using var document = JsonDocument.Parse(options);
        var args = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["workspaceFileScopeId"] = new RemoteByteScope(root),
            ["path"] = JsonSerializer.SerializeToElement(path),
            ["options"] = document.RootElement.Clone(),
        };
        return new RemotePreparedInvocation(
            Assert.Single(RemoteByteSourceAdapter.RemoteMethods.Descriptors), args);
    }

    private static async Task<Dictionary<string, object?>> ReadAsync(
        Context ctx, RemotePreparedInvocation prepared, string rpcId)
    {
        var frame = RemoteMultipartCodec.Frame(
            await RemoteInvocationExecutor.InvokeEncodedAsync(ctx, prepared), rpcId);
        var decoded = Assert.IsType<Dictionary<string, object?>>(
            RemoteMultipartCodec.Parse(frame, rpcId));
        return Assert.IsType<Dictionary<string, object?>>(decoded["value"]);
    }

    private sealed class CancellationObservingSource(IRemoteByteSource inner) : IRemoteByteSource
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public CancellationToken ObservedToken { get; private set; }

        public async Task<RemoteByteWindow> ReadBytesAsync(
            string path, RemoteByteReadOptions options, CancellationToken signal)
        {
            ObservedToken = signal;
            Entered.TrySetResult();
            // 有界等待：正常取消会立刻中断；若调用方没把 signal 传下来也能在 1 秒内收尾，
            // 让判据报「取消没生效」而不是把整个测试类挂住。
            await Task.Delay(TimeSpan.FromSeconds(1), signal);
            signal.ThrowIfCancellationRequested();
            return await inner.ReadBytesAsync(path, options, signal);
        }
    }

    private sealed class TempDir : IDisposable
    {
        public string Root { get; } = Path.Combine(
            Path.GetTempPath(), "dsh-n029-" + Guid.NewGuid().ToString("N"));

        public static TempDir Create()
        {
            var dir = new TempDir();
            Directory.CreateDirectory(dir.Root);
            return dir;
        }

        public void Dispose() => Directory.Delete(Root, recursive: true);
    }
}
