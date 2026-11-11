namespace Dsh.Ai.ChatClient;

/// <summary>把外来对象树写成 JSON 文本，失败时翻译成聊天客户端自己的错误码。</summary>
/// <remarks>
/// <para>
/// <b>真正的实现已经提升到 <see cref="ContainerJson"/>（<c>Dsh.Ai</c>）。</b>
/// 这一层只做一件事：把"渲染失败"的两个结构化原因映射成本层的错误码。
/// 之所以要映射而不是让 <c>Dsh.Ai</c> 直接抛本层的异常：错误码字面量属于消费方，
/// 而 <c>Dsh.Ai</c> 不认识 <see cref="DshChatClientErrorCodes"/>。
/// </para>
/// <para>
/// <b>两类失败映射成两个不同的码，这是有意的。</b>
/// <see cref="ContainerJsonFailureKind.OpaqueType"/> 是"调用方给了一个我没法渲染的类型"，
/// 归 <see cref="DshChatClientErrorCodes.UnsupportedContent"/>；
/// <see cref="ContainerJsonFailureKind.TooDeep"/> 是"这份输入本身的形状不可接受"，
/// 归 <see cref="DshChatClientErrorCodes.UnsupportedRequest"/>。
/// 合并成一个码会让调用方无法区分"换个类型再试"与"这份数据有问题"。
/// </para>
/// <para>
/// ⚠️ **§364 时效标注**：上一段把 <see cref="ContainerJsonFailureKind.TooDeep"/> 说成
/// 「这份输入本身的形状不可接受」，那是旧版同时承担「深度超限」与「环」时的措辞 ——
/// 旧版 <c>MaxDepth = 64</c>，65 层起就被拒。§364 取消上限之后 <c>TooDeep</c>
/// **只表示循环引用**（<c>Describe()</c> 相应改成 <c>contains a cycle</c>），
/// 5,000 层的合法深树现在逐字进请求。上面两段原文保留作历史，
/// 但异常摘要里的「嵌套过深」已按实测更正为「循环引用」。
/// 两个错误码字面量与句尾 <c>refusing rather than overflowing the stack</c> 逐字不变。
/// </para>
/// </remarks>
internal static class DshChatClientJson
{
    /// <summary>写出一个值。</summary>
    /// <param name="value">值。</param>
    /// <param name="what">用于错误消息的说明（比如 <c>tool-call arguments</c>）。</param>
    /// <returns>JSON 文本。</returns>
    /// <exception cref="DshChatClientException">遇到不认识的 CLR 类型或值里出现循环引用。</exception>
    public static string Write(object? value, string what)
    {
        if (ContainerJson.TryEncode(value, out var json, out var failure))
        {
            return json;
        }

        throw failure!.Kind == ContainerJsonFailureKind.TooDeep
            ? new DshChatClientException(
                $"{what} {failure.Describe()}; refusing rather than overflowing the stack",
                DshChatClientErrorCodes.UnsupportedRequest)
            : new DshChatClientException(
                $"{what} {failure.Describe()}; convert it to a string, JsonElement, "
                + "dictionary or list first — serializing it as '{}' would hand the model "
                + "an empty payload",
                DshChatClientErrorCodes.UnsupportedContent);
    }
}
