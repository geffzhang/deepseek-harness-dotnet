namespace Dsh.Ptc.Runtime.Tests;

using System.Text.Json.Nodes;

using Dsh.Cordis;

/// <summary>
/// 最小的 provider：记录请求、"执行"就是把每个绑定按声明顺序各调一次，结论可由用例脚本化。
/// </summary>
/// <remarks>
/// <para>
/// <b>它不是被测物，是夹具。</b> 上游注释把这句写在类头："The Service Definition package ships
/// no provider, so the contract is exercised through the smallest subclass that honors it."
/// 本仓同理——这一片一个 provider 都没有（执行侧 B6+），所以抽象类的契约只能由这个子类走通。
/// </para>
/// <para>
/// <b>它刻意不做的事：不解析程序、不封顶预算、不建任何隔离。</b> 一旦它开始"稍微像真的"，
/// 判据就会开始在夹具的行为上绿，而夹具的行为改了没人知道。
/// </para>
/// </remarks>
internal sealed class StubRuntime : PtcRuntime
{
    /// <summary>插件声明：注册一个 <see cref="StubRuntime"/>。</summary>
    /// <remarks>
    /// <b>判据 8／9 要的是"能像真插件那样被加载与卸载"，所以这里必须有 <see cref="Plugin"/>。</b>
    /// 直接 <c>new StubRuntime(ctx)</c> 也能让服务出现，但那样卸载与重复注册两条判据就没有可操作
    /// 的对象——它们判的正是 fiber 的生命周期。
    /// </remarks>
    internal static readonly Plugin Plugin = new(
        static (ctx, config) =>
        {
            _ = config;
            _ = new StubRuntime(ctx);
            return Effect.None.Instance;
        },
        "stub-ptc-runtime");

    internal StubRuntime(Context ctx)
        : base(ctx)
    {
    }

    public override string Language => "typescript";

    public override string Isolation => "in-process-stub";

    /// <summary>收到的每个请求（上游夹具同名的记录字段）。</summary>
    internal List<PtcRunRequest> Requests { get; } = [];

    /// <summary>下一次 <see cref="RunAsync"/> 的结论。</summary>
    internal PtcRunResult NextResult { get; set; } = new([]);

    /// <summary>程序"跑"的时候绑定收到的参数，按调用顺序。</summary>
    internal List<JsonNode?> Calls { get; } = [];

    public override PtcRunSpec Resolve(PtcRunRequest request) => new(
        request,
        request.Cwd ?? Environment.CurrentDirectory,
        request.TimeoutMs.Or(120_000));

    public override async Task<PtcRunResult> RunAsync(PtcRunSpec spec)
    {
        Requests.Add(spec.Request);

        if (spec.Request.Signal is { IsAborted: true } signal)
        {
            return new PtcRunResult(
                [],
                Error: new PtcRunFailure(
                    PtcFailureKind.Abort,
                    signal.Reason as string ?? string.Empty));
        }

        foreach (var space in spec.Request.Bindings)
        {
            foreach (var function in space.Functions.Values)
            {
                Calls.Add(await function(JsonNode.Parse("""{"from":"stub"}""")).ConfigureAwait(false));
            }
        }

        return NextResult;
    }
}
