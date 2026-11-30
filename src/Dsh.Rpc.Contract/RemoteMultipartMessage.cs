namespace Dsh.Rpc;

/// <summary>附件在 multipart metadata 表里的一项。</summary>
/// <remarks>
/// <b>path 里的字段名与数组下标是两种 JSON 类型。</b> 字符串键 <c>"0"</c> 与数字下标
/// <c>0</c> 不能混；客户端按类型走对象或数组分支。
/// </remarks>
public sealed record RemoteAttachmentWireMetadata(
    IReadOnlyList<RemoteAttachmentPathStep> Path,
    string Codec,
    string Part);

/// <summary>
/// 一次带二进制结果的响应（上游 metadata part + bytes-N part）。
/// </summary>
public sealed record RemoteMultipartMessage(
    string MetadataJson,
    IReadOnlyDictionary<string, byte[]> Parts,
    string RpcId = "");
