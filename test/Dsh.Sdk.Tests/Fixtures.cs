using System.Text;
using Dsh.Sdk.Protocol;

namespace Dsh.Sdk.Tests;

/// <summary>
/// §392 迁移的最小 wire 夹具。⚠️ 这是 `test/Dsh.Sdk.Protocol.Tests/Fixtures.cs` 里
/// `PassThroughInput` / `WireOutput` / `Pair` 三件的**逐字副本**（只换命名空间、去掉本片
/// 用不到的 `Frames`）：那一边的类型是 `internal`，跨程序集看不见；测试工程之间也不互相
/// 引用 —— 那会把另一份测试程序集拖进输出目录，让「哪个工程在跑哪条判据」重新变模糊。
///
/// 夹具只负责把一端写出的字节同步推进对端输入。被判的生产实现仍是
/// `Dsh.Sdk.Protocol.JsonRpcLineTransport` + `SdkRequestDispatcher` 与
/// `Dsh.Sdk.SdkInitializeHandler`：它不接管错误帧、不接管在途表、不接管任何参数校验。
/// </summary>
internal sealed class PassThroughInput : IJsonRpcInput
{
    public event Action<ReadOnlyMemory<byte>>? Data;
    public event Action<Exception>? Error;
    public event Action? End;

    public int Subscriptions => Data?.GetInvocationList().Length ?? 0;

    public void Feed(string text) => Feed(Encoding.UTF8.GetBytes(text));

    public void Feed(byte[] bytes) => Data?.Invoke(bytes);

    public void Fail(Exception error) => Error?.Invoke(error);

    public void Finish() => End?.Invoke();
}

/// <summary>把一端写出的字节立刻推进对端输入（同步推进，见帧层夹具的同款形状差）。</summary>
internal sealed class WireOutput(PassThroughInput peer) : IJsonRpcOutput
{
    public List<string> Chunks { get; } = [];

    /// <summary>本片四条判据用不到这个钩子；按逐字副本保留，避免两份夹具形状漂移。</summary>
    public Action<string, Action<Exception?>?>? OnWrite { get; set; }

    public void Write(string chunk, Action<Exception?>? callback = null)
    {
        Chunks.Add(chunk);
        if (OnWrite is not null)
        {
            OnWrite(chunk, callback);
            return;
        }
        if (chunk.Length > 0) peer.Feed(chunk);
        callback?.Invoke(null);
    }
}

/// <summary>
/// §396：路由校验器改成必填之后，线边界／闸门／准入三组判据用的空实现。
/// ⚠️ 它**只**给这三类判据当占位；真实路由校验由 `SdkLlmRouteTests` 走
/// `SdkServer.CreateHandlers(ctx)` → `SdkLlmRouteValidator` → `LlmRuntime` 的真入口钉住。
/// </summary>
internal sealed class NoopRouteValidator : ISdkRouteValidator
{
    public Task ValidateAsync(SdkInitializeRoute route) => Task.CompletedTask;
}

/// <summary>
/// §400：会话目录改成必填之后，既有 27 条判据用的「会话恒在场」替身。
/// ⚠️ 为什么是 `Present = true`：那些判据本来判的就是「闸门放行后 handler 自己
/// fail-loud」，让目录恒在场才不会让新准入抢在断言之前；它不是「跳过校验」，
/// 而是把判据固定在「已知会话」这一档。两档对比与宿主真实现由
/// `SdkWaitSessionTests` 另落，不在这里虚增报数。
/// </summary>
internal sealed class SdkSessionDirectoryStub : ISdkSessionDirectory
{
    /// <summary>这条会话在不在表里；缺省在场。</summary>
    public bool Present { get; set; } = true;

    /// <summary>每次查过的 sessionId，按调用顺序。</summary>
    public List<string> Calls { get; } = [];

    public bool Has(string sessionId)
    {
        Calls.Add(sessionId);
        return Present;
    }
}

/// <summary>上游 `transportPair()`：两个端点用两条相反的线接起来。</summary>
internal sealed record Pair(
    JsonRpcLineTransport A,
    JsonRpcLineTransport B,
    PassThroughInput AInput,
    PassThroughInput BInput,
    WireOutput AOutput,
    WireOutput BOutput)
{
    public static Pair Create()
    {
        var aInput = new PassThroughInput();
        var bInput = new PassThroughInput();
        var aOutput = new WireOutput(bInput);
        var bOutput = new WireOutput(aInput);
        return new Pair(
            new JsonRpcLineTransport(aInput, aOutput),
            new JsonRpcLineTransport(bInput, bOutput),
            aInput,
            bInput,
            aOutput,
            bOutput);
    }

    public void Start()
    {
        A.Start();
        B.Start();
    }

    public void Close()
    {
        A.Close();
        B.Close();
    }
}
