using System.Text;
using Dsh.AgentLoop;
using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Sdk.Protocol;
using Dsh.Session;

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
/// <summary>记录 wait 是否真的询问了子代理运行时，以及拿到的父代理对象身份。</summary>
internal sealed class RecordingSubagentWaiter : ISubagentWaiter
{
    public List<IAgent> Calls { get; } = [];

    /// <summary>每次调用的返回值；可改成 gate 来观察 wait 是否还在转。</summary>
    public Func<IAgent, Task<bool>> Handler { get; set; } = static _ => Task.FromResult(false);

    public Task<bool> WaitForChildrenAsync(IAgent parent)
    {
        Calls.Add(parent);
        return Handler(parent);
    }
}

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

    /// <remarks>
    /// <b>⚠️ 它只看 `Present`，不调 <see cref="Find"/>。</b> 两者回答不同的问题：
    /// <c>Has</c> 是"这条 id 归不归本服务"（在场判断），<c>Find</c> 是"它的代理在哪"。
    /// 我一度让 `Has` 委托 `Find` 以"保证两条路一致"——后果是**没装代理的判据全线崩**
    /// （30 条），因为它们的 `Present = true` 但从不装代理。
    ///
    /// 上游那两条是同一个 `Map` 的两个方法，所以"`has` 真则 `get` 非空"；
    /// 本替身把它们拆开，正是因为要能表达"在场但代理已被摘掉"这个真实形态。
    /// </remarks>
    public bool Has(string sessionId)
    {
        Calls.Add(sessionId);
        return IsPresent(sessionId);
    }

    private bool IsPresent(string sessionId) =>
        !_absentIds.Contains(sessionId) && Present;

    /// <summary>
    /// 在场档要返回的那个代理；<see langword="null"/> 表示"还没有人装过代理"。
    /// </summary>
    /// <remarks>
    /// <b>⚠️ 未装时给一个静默代理，而不是 null。</b> 上游 `sessions` 是一张
    /// `Map<id, record>`：`has(id)` 为真时 `get(id)` **必然**非 null。若本替身在
    /// `Present = true` 时返回 null，就把一个上游**不可能出现**的形态带进了判据——
    /// 于是每个不关心代理的判据都得先装一个。装一个静默的是同一个 Map 语义。
    /// </remarks>
    public IAgent? Agent { get; set; }

    /// <remarks>
    /// <b>⚠️ 不自动造代理。</b> 我最初让它 `Agent ??= new SilentAgent(...)`，理由是
    /// "`has` 为真则 `get` 必然非空"。但那让**任何 id 都变成在场**——`session/prompt`
    /// 拿一个从没注册过的 id 也能投消息，而"未知会话被拒"的判据全被打穿（8 条）。
    ///
    /// 正确的关系是：`Present` 决定"这条 id 归不归本服务"，<see cref="Agent"/> 决定
    /// "它背后有没有一个能收消息的代理"。**两者都要成立**才算可用；
    /// 不装代理的判据只会用到 `Has`（在场判断），不会走到投递那一步。
    /// </remarks>
    public IAgent? Find(string sessionId)
    {
        // ⚠️ **`Find` 也记调用**（§612 修正）：它同样是一次"查目录"。
        //    §609 里我让它不记，理由是"`Has` 已经记了"——但那时候没有任何调用方
        //    **直接**用 `Find`。`session/wait` 是第一个（它要代理、不只是判在场），
        //    于是"查了一次"在 `Calls` 里变成零次，判据全对不上。
        //    **两次调用就记两次：`Calls` 观察的是"查了几次"，不是"用哪种方法查"**。
        Calls.Add(sessionId);

        if (!IsPresent(sessionId)) return null;

        // ⚠️ **在场就必须有代理——这是上游的那个 `Map` 语义。**
        //    上游 `sessions` 是 `Map<id, record>`，record 里装着 handle；`has` 为真时
        //    `get` 必然非空。所以"在场但没有代理"是**本替身才有的形态**，不是上游的。
        //    显式装了就用那个（判据可以观察 `Followed`）；没装就造一个静默的。
        return Agent ??= new SilentAgent(sessionId);
    }

    /// <summary>
    /// §638：上游 <c>SessionRecord.failure</c> 的替身格。缺省是"没有失败"，
    /// 判据显式装一个来钉 <see cref="SdkInitializeHandler.SessionWaitAsync"/> 的读取。
    /// </summary>
    /// <remarks>
    /// <b>⚠️ 这里刻意不接 <see cref="SdkWaitFailureTable"/>。</b> 替身判的是
    /// "handler 拿到一条失败会不会原样抛出"这件事本身；而失败表自己的写入／清除两格
    /// 由 `SdkWaitFailureTests` 走真 <c>Context</c> ＋ 真事件源另判。
    /// 把两者塞进一个替身会让"表没写进去"和"wait 没读"这两类错混成一条红。
    /// </remarks>
    public Exception? Failure { get; set; }

    /// <inheritdoc />
    public Exception? PendingFailure(string sessionId)
    {
        // ⚠️ 与 `Has`／`Find` 不同，这一格**不记 `Calls`**：那两条观察的是
        //    "查了几次目录"，而失败读取是同一轮循环里"顺带问一句"的第二问，
        //    记进来会把 §612 那几条逐位比对 `Calls` 的判据算成多查了一次。
        return Failure;
    }

    /// <summary>
    /// §639：上游 <c>this.disposers</c> 排空的替身格。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 缺省返回空列表，而不是"没实现"。</b> 绝大多数既有判据不关心拆卸，
    /// 它们只需要 <c>shutdown</c> 照常返回 <c>{}</c>；给它们一个抛异常的缺省值
    /// 会让 30 多条判据一起红，而那些红与本案无关。
    /// </para>
    /// <para>
    /// <b>⚠️ 失败由判据显式装</b>（<see cref="ReleaseFailures"/>），因为要分辨
    /// "一个失败原样抛"与"多个失败聚合"必须能控制条数。这里不自己造失败。
    /// </para>
    /// <para>
    /// <b>⚠️ 它记 <see cref="ReleaseCalls"/></b>：`shutdown` 的 once 合并要求
    /// "第二次不再排空"，而那件事只能靠调用次数观察。
    /// </para>
    /// </remarks>
    public List<Exception> ReleaseFailures { get; } = [];

    /// <summary>`ReleaseAsync` 被调用了几次（once 合并的观察面）。</summary>
    public int ReleaseCalls { get; private set; }

    /// <inheritdoc />
    public Task<IReadOnlyList<Exception>> ReleaseAsync()
    {
        ReleaseCalls++;
        return Task.FromResult<IReadOnlyList<Exception>>([.. ReleaseFailures]);
    }
}

/// <summary>
/// 只做记录的代理替身：`followup` 把消息收进 <see cref="Followed"/>，其余一律拒绝。
/// </summary>
/// <remarks>
/// <b>⚠️ 它的价值是"能证明消息真的被投了"。</b> 所有别的成员都抛异常，于是
/// "handler 顺手碰了不该碰的东西"会变成一次响亮的失败，而不是静默通过。
/// </remarks>
internal sealed class SilentAgent(string sessionId) : IAgent
{
    /// <summary>被 `followup` 投进来的消息，按调用顺序。</summary>
    public List<UserMessage> Followed { get; } = [];

    public SessionId Id { get; } = new(sessionId);

    public AgentOptions Options => throw new NotSupportedException("prompt never reads options");

    public Dsh.Session.Session Session { get; } = Dsh.Session.Session.Create(new SessionId(sessionId));

    public IInbox Inbox => throw new NotSupportedException("prompt never reads the inbox");

    public AgentStatus Status => AgentStatus.Idle;

    public Context Ctx { get; } = new();

    public void Cancel(AgentCancelCause cause, CancelOptions? options = null) =>
        throw new NotSupportedException("prompt never cancels");

    public Task WhenIdleAsync() => Task.CompletedTask;

    public Task<T> RunMaintenanceAsync<T>(Func<CancellationToken, Task<T>> task) =>
        throw new NotSupportedException("prompt never runs maintenance");

    public void Send(UserMessage message, InboxTarget target, bool wakeup) =>
        throw new NotSupportedException("prompt never sends to a queue boundary");

    public void Followup(UserMessage message) => Followed.Add(message);

    public void Steer(UserMessage message) =>
        throw new NotSupportedException("prompt never steers");

    public void Inject(UserMessage message) =>
        throw new NotSupportedException("prompt never injects");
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
