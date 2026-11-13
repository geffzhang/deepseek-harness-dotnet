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
/// §400：会话目录改成必填之后，既有判据用的「会话恒在场」替身。
/// ⚠️ 为什么是 `Present = true`：那些判据本来判的就是「闸门放行后 handler 自己
/// fail-loud」，让目录恒在场才不会让新准入抢在断言之前；它不是「跳过校验」，
/// 而是把判据固定在「已知会话」这一档。两档对比与宿主真实现由
/// `SdkWaitSessionTests`／`SdkResumeSessionTests` 另落，不在这里虚增报数。
/// </summary>
/// <remarks>
/// <para>
/// ⚠️ 【§401 时效标注】`resume` 现在也要查同一张表，但方向**相反**：在场就抛
/// `SDK session is already open or opening`。既有判据判的是「闸门放行后 handler
/// 自己 fail-loud」，因此它们全都在构造时显式声明「`resume` 用的 wire id 是缺席的」：
/// <c>new SdkSessionDirectoryStub("r")</c>，并把该判据的 `session/resume` 参数
/// 从 `s` 换成 `r`。**断言逐字未改**，只把世界固定在「resume 缺席」档；
/// `wait` 仍用 `s` 走「在场」档 ⇒ 同一台 server 上两个方法方向相反，
/// 比把它们塞进一个恒真的全局开关更有牙齿。
/// </para>
/// <para>
/// ⚠️ 显式按 id 分档，不用「调用序号」「方法名」这类隐式约定：夹具不该知道
/// 谁在查它，也不该接管分发。`Present` 仍然是**缺省值**，`absentIds` 只是
/// 逐 id 的覆盖层；两者都记进 <see cref="Calls"/>，判据逐位对撞。
/// </para>
/// </remarks>
/// <param name="absentIds">无论 <see cref="Present"/> 为何都明确缺席的会话 id。</param>
internal sealed class SdkSessionDirectoryStub(params string[] absentIds) : ISdkSessionDirectory
{
    private readonly HashSet<string> _absentIds = new(absentIds, StringComparer.Ordinal);

    /// <summary>这条会话在不在表里；缺省在场。</summary>
    public bool Present { get; set; } = true;

    /// <summary>每次查过的 sessionId，按调用顺序。</summary>
    public List<string> Calls { get; } = [];

    public bool Has(string sessionId)
    {
        Calls.Add(sessionId);
        return !_absentIds.Contains(sessionId) && Present;
    }
}

/// <summary>
/// §407：工作目录读取器改成必填之后，既有判据用的「服务没挂载」档。
/// ⚠️ <see langword="null"/> 不是「跳过校验」，而是上游真实存在的部署形态
/// （<c>ctx.workingDirectory</c> 没挂载）；handler 见到它仍 fail-loud，
/// 所以既有三类判据（闸门／shutdown／未实现 handler）断言逐字未改。
/// 服务在场档由 <c>SdkGetWorkingDirectoryTests</c> 另落，不虚增报数。
/// </summary>
internal sealed class NoopWorkingDirectoryReader : ISdkWorkingDirectoryReader
{
    public string? Read(string sessionId) => null;
}

/// <summary>§407：可设返回目录并记录调用的读取器替身。</summary>
/// <param name="directory">这一档要给出的目录；<see langword="null"/> 表示服务没挂载。</param>
internal sealed class RecordingWorkingDirectoryReader(string? directory = null) : ISdkWorkingDirectoryReader
{
    /// <summary>当前档的目录。</summary>
    public string? Directory { get; set; } = directory;

    /// <summary>每次读过的 sessionId，按调用顺序。</summary>
    public List<string> Calls { get; } = [];

    public string? Read(string sessionId)
    {
        Calls.Add(sessionId);
        return Directory;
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
