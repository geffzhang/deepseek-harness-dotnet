namespace Dsh.Rpc.Host;

using Dsh.Cordis;
using Dsh.Rpc;

/// <summary>
/// 一个服务显式暴露自己的远端调用入口（上游"从 receiver 上取方法"的 AOT 安全等价物）。
/// </summary>
/// <remarks>
/// <b>不用反射。</b> 上游用生成器与 <c>Reflect.get</c> 按 descriptor 的方法名取函数；
/// 本仓 C022 不走反射，MethodInfo 在 trim 后也不保证存在。于是服务自己实现这个接口，
/// 按 descriptor 的 <see cref="RemoteMethodDescriptor.Method"/> 分派——漏一个方法就是编译期
/// 看不出来的运行期错误，但至少不是"反射返回 null 后静默成功"。
/// </remarks>
public interface IRemoteMethodInvoker
{
    /// <summary>按已准入的参数调用一个远端方法。</summary>
    Task<object?> InvokeAsync(
        RemoteMethodDescriptor descriptor,
        IReadOnlyDictionary<string, object?> arguments,
        CancellationToken signal = default);
}

/// <summary>
/// 需要读上行的流方法（上游通过 <c>invocation.uplink()</c> 拿到）。
/// </summary>
/// <remarks>
/// <b>单独开接口，不改已有 invoker 的签名。</b> 只有真正读上行的方法实现它；
/// 一元与不读上行的流仍走 <see cref="IRemoteMethodInvoker"/>，老实现零改动。
/// </remarks>
public interface IRemoteStreamMethodInvoker : IRemoteMethodInvoker
{
    /// <summary>带上行序列调用一个流方法。</summary>
    Task<object?> InvokeStreamAsync(
        RemoteMethodDescriptor descriptor,
        IReadOnlyDictionary<string, object?> arguments,
        IAsyncEnumerable<string> uplink,
        CancellationToken signal = default);
}

/// <summary>
/// 准入流水第 7–10 步：解析 receiver、校验绑定、取方法、调用。
/// </summary>
/// <remarks>
/// <b>先校验 receiver 与 binding，再调用。</b> 一个从别处抄来绑定的对象，
/// 即使方法体里啥也不做，也不能被调用——远端调用的可信边界就在这三道门上。
/// </remarks>
public static class RemoteInvocationExecutor
{
    /// <summary>
    /// 远端绑定的独立服务名后缀。显式适配的服务挂在 <c>&lt;service&gt;.remote</c> 下，
    /// 让进程内的 <c>&lt;service&gt;</c> 继续指向原对象（上游是同一个对象，本仓必须分开）。
    /// </summary>
    public const string RemoteServiceSuffix = ".remote";

    /// <summary>执行一次已经过 <see cref="RemoteInvocationGate"/> 的调用。</summary>
    /// <param name="ctx">提供服务的上下文。</param>
    /// <param name="prepared">已准入的调用视图。</param>
    /// <param name="signal">取消。</param>
    /// <param name="uplink">这条流的上行序列；不读上行的调用传 <see langword="null"/>。</param>
    /// <returns>方法返回值。</returns>
    public static async Task<object?> InvokeAsync(
        Context ctx,
        RemotePreparedInvocation prepared,
        CancellationToken signal = default,
        IAsyncEnumerable<string>? uplink = null)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(prepared);

        var descriptor = prepared.Descriptor;
        var endpoint = RemoteMethodCatalog.EndpointOf(descriptor);

        // ⑦ 解析 receiver：先找显式远端适配器，缺席再退回同名服务本身（自声明的服务）。
        //    两者都没有才响亮失败，不拿另一个同名对象顶替。
        var remoteName = descriptor.Service + RemoteServiceSuffix;
        var service = ctx.Get<object>(remoteName, strict: false) ?? ctx.Get<object>(descriptor.Service)
            ?? throw new RemoteServiceUnavailableException(endpoint, descriptor.Service);

        // ⑧ 绑定校验：引用相等 + serviceKey + namespace。
        RemoteReceiverResolver.AssertBinding(service, Bindings.Of(service), descriptor, endpoint);

        if (!descriptor.IsStream && service is IRemoteContextualMethodInvoker contextual)
        {
            var caller = prepared.Caller ?? throw new RemoteInvocationException(
                endpoint, "remote-access/denied", "remote invocation lacks an authenticated caller");
            return await contextual.InvokeAsync(descriptor, prepared.Arguments, caller, signal).ConfigureAwait(false);
        }

        // ⑩ 取方法：没有显式 invoker 时不能退回"按名字猜"。
        if (service is not IRemoteMethodInvoker invoker)
        {
            throw new RemoteInvocationException(
                endpoint,
                "gateway/method-unavailable",
                $"Service \"{descriptor.Service}\" does not expose a remote method invoker");
        }

        if (prepared.Descriptor.IsStream
            && uplink is not null
            && service is IRemoteStreamMethodInvoker streamInvoker)
        {
            return await streamInvoker
                .InvokeStreamAsync(descriptor, prepared.Arguments, uplink, signal)
                .ConfigureAwait(false);
        }

        return await invoker.InvokeAsync(descriptor, prepared.Arguments, signal).ConfigureAwait(false);
    }

    /// <summary>
    /// 调用一元方法并把返回值投影成 wire 结果（JSON + 平行附件表）。
    /// </summary>
    /// <remarks>
    /// <b>返回 <see cref="RemoteEncodedResult"/> 而不是裸 object。</b> 二进制结果不能
    /// 先被 JSON 序列化再想办法塞回来——那时 `byte[]` 已经变成数字数组了。
    /// </remarks>
    public static async Task<RemoteEncodedResult> InvokeEncodedAsync(
        Context ctx,
        RemotePreparedInvocation prepared,
        CancellationToken signal = default,
        IAsyncEnumerable<string>? uplink = null)
    {
        var value = await InvokeAsync(ctx, prepared, signal, uplink).ConfigureAwait(false);
        return RemoteAttachmentCodec.Encode(value);
    }
}
