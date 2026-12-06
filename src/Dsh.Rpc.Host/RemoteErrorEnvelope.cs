namespace Dsh.Rpc.Host;

using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

/// <summary>
/// 可上线的远端错误信封（上游 <c>{ code, message, details? }</c> 的本仓投影）。
/// </summary>
/// <remarks>
/// <b>码来自异常自己已经分好的档，不重新猜。</b> 准入流水每一格抛的是不同异常；
/// 在这里统一投影成稳定的线协议码，对端才能按 <c>code</c> 分支，而不是解析人读文案。
/// <para>
/// <b>两处本仓兜底，如实记作形状差。</b> ① 本仓的服务缺席异常提到
/// <c>gateway/context-not-found</c>（上游没有独立的 service-unavailable 码）；
/// ② 未被识别的异常落 <c>gateway/failed</c>，不上游某个具体码上硬贴。
/// </para>
/// </remarks>
public sealed record RemoteErrorEnvelope(string Code, string Message)
{
    /// <summary>Optional error metadata intended for the remote caller.</summary>
    public JsonObject? Details { get; init; }

    /// <summary>把一次失败投影成信封。</summary>
    public static RemoteErrorEnvelope Of(Exception error)
    {
        ArgumentNullException.ThrowIfNull(error);

        var code = error switch
        {
            RemoteInvocationException invocation => invocation.Code,
            RemoteArgumentsException => "gateway/arguments-invalid",
            RemoteLookupException lookup => CodeOf(lookup.Failure),
            RemoteBindingException => "gateway/binding-invalid",
            RemoteServiceUnavailableException => "gateway/context-not-found",
            WireStreamException stream => stream.Failure switch
            {
                WireStreamFailure.PeerDisposed => "gateway/peer-disposed",
                WireStreamFailure.InteractionsForbidden => "gateway/interactions-forbidden",
                _ => "gateway/failed",
            },
            _ => "gateway/failed",
        };

        return new RemoteErrorEnvelope(code, error.Message)
        {
            Details = (error as RemoteInvocationException)?.Details,
        };
    }

    /// <summary>写成线上的 JSON 对象；键序固定为 <c>code</c> → <c>message</c>。</summary>
    public string Render()
    {
        var json = new JsonObject { ["code"] = Code, ["message"] = Message };
        if (Details is not null)
        {
            json["details"] = Details.DeepClone();
        }

        return json.ToJsonString(new JsonSerializerOptions
        {
            // 上游是 JSON.stringify：引号写成 \" 而不是 \u0022，非 ASCII 也不能转成转义。
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        });
    }

    private static string CodeOf(RemoteLookupFailure failure) => failure switch
    {
        RemoteLookupFailure.MissingKey => "gateway/lookup-unavailable",
        RemoteLookupFailure.MissingProvider => "gateway/lookup-unavailable",
        RemoteLookupFailure.WireMismatch => "gateway/provider-mismatch",
        RemoteLookupFailure.Failed => "gateway/lookup-failed",
        RemoteLookupFailure.NotFound => "gateway/lookup-not-found",
        _ => "gateway/failed",
    };
}
