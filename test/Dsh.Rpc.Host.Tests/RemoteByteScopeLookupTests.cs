namespace Dsh.Rpc.Host.Tests;

using System.Text.Json;
using Dsh.Cordis;
using Dsh.Fs;
using Dsh.Fs.Local;
using Dsh.RemoteAccess;
using Dsh.Rpc;
using Dsh.Rpc.Host;

/// <summary>
/// N029 最后一格：上游 <c>workspaceFileScopeId</c> 经 Gateway Session lookup 解析出
/// 工作区作用域，再决定读哪个文件（<c>packages/api/workspace-files/tests/binary-rpc.spec.ts</c>）。
/// </summary>
/// <remarks>
/// <b>判的是 lookup 真的参与，不是参数形状。</b> §1117 把 <c>workspaceFileScopeId</c>
/// 当普通 JSON 参数忽略了；本片把它标成 <see cref="RemoteParameterSource.Lookup"/>，
/// 经 <see cref="RemoteInvocationGate.PrepareAsync"/> 第 ⑥⑨ 步解析成
/// <see cref="RemoteByteScope"/>，由 <see cref="RemoteByteSourceAdapter"/> 填进读取选项，
/// 真 <see cref="LocalFsByteSource"/> 按作用域根解析路径。两个作用域同路径读不同字节，
/// 以及缺失 id 报 <c>gateway/lookup-not-found</c>，合起来证明它不是装饰参数。
/// </remarks>
public sealed class RemoteByteScopeLookupTests
{
    [Fact]
    public async Task T2532AScopeLookupSuppliesTheWorkspaceRootAndItsBytesTravelThroughTheAttachmentChannel()
    {
        await using var fixture = ByteScopeFixture.Create();
        var prepared = await fixture.PrepareAsync("s-a", "bytes.bin");

        var frame = RemoteMultipartCodec.Frame(
            await RemoteInvocationExecutor.InvokeEncodedAsync(fixture.Ctx, prepared), "rpc-a");

        using var metadata = JsonDocument.Parse(frame.MetadataJson);
        var entry = Assert.Single(metadata.RootElement.GetProperty("attachments").EnumerateArray());
        Assert.Equal(new[] { "value", "data" },
            entry.GetProperty("path").EnumerateArray().Select(step => step.GetString()).ToArray());
        var decoded = Assert.IsType<Dictionary<string, object?>>(
            RemoteMultipartCodec.Parse(frame, "rpc-a"));
        var value = Assert.IsType<Dictionary<string, object?>>(decoded["value"]);
        Assert.Equal(ByteScopeFixture.BytesA, Assert.IsType<byte[]>(value["data"]));
        Assert.Equal(1, fixture.Lookups.ResolveCount);
    }

    [Fact]
    public async Task T2533DifferentScopeLookupsReadDifferentFilesAtTheSameRelativePath()
    {
        await using var fixture = ByteScopeFixture.Create();
        var fromA = await ReadAsync(fixture, await fixture.PrepareAsync("s-a", "bytes.bin"), "rpc-a");
        var fromB = await ReadAsync(fixture, await fixture.PrepareAsync("s-b", "bytes.bin"), "rpc-b");

        Assert.Equal(ByteScopeFixture.BytesA, Assert.IsType<byte[]>(fromA["data"]));
        Assert.Equal(ByteScopeFixture.BytesB, Assert.IsType<byte[]>(fromB["data"]));
        Assert.Equal(2, fixture.Lookups.ResolveCount);
    }

    [Fact]
    public async Task T2534AMissingScopeLookupSurfacesGatewayLookupNotFound()
    {
        await using var fixture = ByteScopeFixture.Create();

        var failure = await Assert.ThrowsAsync<RemoteLookupException>(
            () => fixture.PrepareAsync("missing", "bytes.bin"));

        Assert.Equal(RemoteLookupFailure.NotFound, failure.Failure);
        Assert.Equal("gateway/lookup-not-found", RemoteErrorEnvelope.Of(failure).Code);
        Assert.Equal(1, fixture.Lookups.ResolveCount);
    }

    [Fact]
    public async Task T2535AccessControlPrecedesScopeLookup()
    {
        await using var fixture = ByteScopeFixture.Create();

        var failure = await Assert.ThrowsAsync<RemoteInvocationException>(
            () => fixture.PrepareAsync("s-a", "bytes.bin", _ => RemoteAccessDecision.Deny("no scope")));

        Assert.Equal("remote-access/denied", failure.Code);
        Assert.Equal(0, fixture.Lookups.ResolveCount);
    }

    private static async Task<Dictionary<string, object?>> ReadAsync(
        ByteScopeFixture fixture, RemotePreparedInvocation prepared, string rpcId)
    {
        var frame = RemoteMultipartCodec.Frame(
            await RemoteInvocationExecutor.InvokeEncodedAsync(fixture.Ctx, prepared), rpcId);
        var decoded = Assert.IsType<Dictionary<string, object?>>(
            RemoteMultipartCodec.Parse(frame, rpcId));
        return Assert.IsType<Dictionary<string, object?>>(decoded["value"]);
    }

    private sealed class ByteScopeFixture : IAsyncDisposable
    {
        public static readonly byte[] BytesA = [0, 128, 255, 1];
        public static readonly byte[] BytesB = [9, 8, 7];

        private readonly string _rootA;
        private readonly string _rootB;
        private readonly string _rootDefault;

        private ByteScopeFixture(string rootA, string rootB, string rootDefault)
        {
            _rootA = rootA;
            _rootB = rootB;
            _rootDefault = rootDefault;
            Ctx = new Context();
            // 后端默认 cwd 是一个空目录：任何"没把作用域根传进读取选项"的变异都会当场读不到文件。
            var fs = new LocalFileSystem(Ctx, new LocalFileSystemConfig(rootDefault, 10 * 1024 * 1024));
            var source = new LocalFsByteSource(fs, maxBytes: 8, maxFileBytes: 4);
            Ctx.Provide(
                RemoteByteSourceAdapter.RemoteServiceName,
                new RemoteByteSourceAdapter(source));

            Lookups = new ScopeRegistry();
            Lookups.Add("s-a", rootA);
            Lookups.Add("s-b", rootB);
            Peer = Peer.Create(Ctx, new PeerId("p"), PrincipalKind.Owner);
        }

        public Context Ctx { get; }

        public Peer Peer { get; }

        public ScopeRegistry Lookups { get; }

        public static ByteScopeFixture Create()
        {
            var rootA = Path.Combine(Path.GetTempPath(), "dsh-n029-a-" + Guid.NewGuid().ToString("N"));
            var rootB = Path.Combine(Path.GetTempPath(), "dsh-n029-b-" + Guid.NewGuid().ToString("N"));
            var rootDefault = Path.Combine(Path.GetTempPath(), "dsh-n029-d-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(rootA);
            Directory.CreateDirectory(rootB);
            Directory.CreateDirectory(rootDefault);
            try
            {
                File.WriteAllBytesAsync(Path.Combine(rootA, "bytes.bin"), BytesA).GetAwaiter().GetResult();
                File.WriteAllBytesAsync(Path.Combine(rootB, "bytes.bin"), BytesB).GetAwaiter().GetResult();
                return new ByteScopeFixture(rootA, rootB, rootDefault);
            }
            catch
            {
                Directory.Delete(rootA, recursive: true);
                Directory.Delete(rootB, recursive: true);
                Directory.Delete(rootDefault, recursive: true);
                throw;
            }
        }

        public Task<RemotePreparedInvocation> PrepareAsync(
            string scopeId,
            string path,
            Func<RemoteAccessRequest, RemoteAccessDecision>? decide = null)
        {
            var options = JsonDocument.Parse("{}");
            using (options)
            {
                var args = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
                {
                    ["workspaceFileScopeId"] = JsonSerializer.SerializeToElement(scopeId),
                    ["path"] = JsonSerializer.SerializeToElement(path),
                    ["options"] = options.RootElement.Clone(),
                };
                return RemoteInvocationGate.PrepareAsync(
                    RemoteByteSourceAdapter.RemoteMethods,
                    Peer,
                    "workspaceFiles/readBytes",
                    args,
                    Lookups,
                    decide ?? (_ => RemoteAccessDecision.Allow));
            }
        }

        public async ValueTask DisposeAsync()
        {
            await Peer.DisposeAsync();
            Directory.Delete(_rootA, recursive: true);
            Directory.Delete(_rootB, recursive: true);
            Directory.Delete(_rootDefault, recursive: true);
        }
    }

    private sealed class ScopeRegistry : ILookupRegistry, ILookupProvider
    {
        private readonly Dictionary<string, string> _roots = new(StringComparer.Ordinal);

        public string Wire => "workspaceFileScopeId";

        public int ResolveCount { get; private set; }

        public void Add(string id, string root) => _roots.Add(id, root);

        public ILookupProvider? Get(string key) =>
            string.Equals(key, "workspaceFiles.scope", StringComparison.Ordinal) ? this : null;

        public Task<object?> ResolveAsync(object? wireIdentity, CancellationToken signal = default)
        {
            ResolveCount++;
            return Task.FromResult<object?>(
                wireIdentity is string id && _roots.TryGetValue(id, out var root)
                    ? new RemoteByteScope(root)
                    : null);
        }
    }
}
