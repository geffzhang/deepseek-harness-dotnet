namespace Dsh.Rpc.Host;

using Dsh.Cordis;
using Dsh.Rpc;

/// <summary>
/// 解析一次远端调用的**接收方**并校验它的绑定（上游准入流水第 7–8 步：
/// <c>resolveReceiverContext</c> ＋ <c>receiverContext.get(service)</c> ＋ <c>validateBinding</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 本仓与上游的一处结构性差异，必须先说清。</b>
/// 上游的 <c>resolveReceiverContext</c> 分两种 <c>invocation.kind</c>：
/// <c>direct</c>（用收到请求的那个上下文）与 <c>context</c>（按一个身份去
/// <c>ctx.typert.contexts</c> 里查 provider，再 <c>await provider.resolve(identity)</c>）。
/// **本仓没有 <c>invocation.kind</c> 这个概念**——手写 descriptor 没有生成器，也就没有人声明
/// "这个方法要从哪个上下文取接收方"。所以这里只落了 <c>direct</c> 那一半：
/// **接收方就是调用方的上下文所解析出来的服务**。
/// </para>
/// <para>
/// <b>⚠️ 这不是"少做一步"，是"本仓没有那个入口"。</b> 差异已登记：等到真的有方法需要
/// 跨上下文取接收方（例如"按会话 id 找到那条会话自己的服务实例"）时，那一步才有内容。
/// 现在造一个 provider 注册表，会得到一个**没有任何注册者**的空壳。
/// </para>
/// <para>
/// <b>⚠️ 第 8 步不能省。</b> 上游 <c>validateBinding</c> 挡的是"服务挂错了位置"：
/// descriptor 说自己是 <c>llm/discoverModels</c>，而拿到的服务对象却声明自己是
/// <c>session/create</c>。**这种错配不会有任何别的症状**——调用照样成功、结果照样返回，
/// 只是调用了错的服务。所以它必须是准入的一步，不是可选的诊断。
/// </para>
/// </remarks>
public static class RemoteReceiverResolver
{
    /// <summary>
    /// 从上下文里解析出一个服务实例，并校验它的绑定与 descriptor 一致。
    /// </summary>
    /// <typeparam name="TReceiver">服务类型。</typeparam>
    /// <param name="context">调用方的上下文（上游 <c>this.ctx</c>）。</param>
    /// <param name="descriptor">调用契约。</param>
    /// <param name="endpoint">端点名，用于诊断。</param>
    /// <returns>已校验的接收方。</returns>
    /// <exception cref="RemoteServiceUnavailableException">服务不在上下文里。</exception>
    /// <exception cref="RemoteBindingException">服务的绑定与 descriptor 不一致。</exception>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 服务不在 ⇒ 抛，不返回 <see langword="null"/>。</b> 上游：
    /// <c>if (!isObject(receiver)) throw ... 'gateway/service-unavailable'</c>。
    /// 让调用方拿到 <see langword="null"/> 会把"服务没装"变成一次空引用，而那
    /// 在诊断上毫无价值——这里要的是"哪个服务不在"。
    /// </para>
    /// <para>
    /// <b>⚠️ 校验顺序：先"在不在"、再"对不对"。</b> 反过来的话，"服务不在"会被报成
    /// "绑定不一致"，那是两个完全不同的问题，混在一起会让人去查 descriptor 而不是装配。
    /// </para>
    /// </remarks>
    public static TReceiver Resolve<TReceiver>(
        Context context,
        RemoteMethodDescriptor descriptor,
        string endpoint)
        where TReceiver : class
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(descriptor);
        ArgumentNullException.ThrowIfNull(endpoint);

        var receiver = context.Get<TReceiver>(descriptor.Service, strict: false);
        if (receiver is null)
        {
            throw new RemoteServiceUnavailableException(endpoint, descriptor.Service);
        }

        // ⚠️ 绑定从服务实例上取，而不是从 descriptor 反推——那样校验就没有意义了。
        AssertBinding(receiver, Bindings.Of(receiver), descriptor, endpoint);
        return receiver;
    }

    /// <summary>
    /// 校验一个接收方的绑定与 descriptor 一致（上游 <c>validateBinding</c> ＋ <c>readBinding</c>）。
    /// </summary>
    /// <param name="receiver">服务实例。</param>
    /// <param name="declared">服务自己声明的绑定；<see langword="null"/> 表示它**没有**声明。</param>
    /// <param name="descriptor">调用契约。</param>
    /// <param name="endpoint">端点名，用于诊断。</param>
    /// <exception cref="RemoteBindingException">绑定缺失或不一致。</exception>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 三件事必须同时对上</b>（上游 <c>readBinding</c> 的四个条件里的三个 applicable 到本仓）：
    /// </para>
    /// <list type="number">
    /// <item><c>binding.service</c> 指向**这个服务实例本身**——绑定是从别处抄来的，这里就能发现；</item>
    /// <item><c>binding.serviceKey</c> 等于 descriptor 的 <c>Service</c>；</item>
    /// <item><c>binding.namespace</c> 等于 descriptor 的 <c>Namespace</c>（省略时等于 <c>Service</c>）。</item>
    /// </list>
    /// <para>
    /// <b>⚠️ 第四件在本仓做不到，如实说明：</b> 上游用 <c>Reflect.get(value, 'service')</c> 比对
    /// **引用相等**，而 C# 的 record 值相等会让"两个实例互相抄绑定"这件事看起来合法。
    /// 本仓用 <see cref="ReferenceEquals"/> 判——那才是"这个绑定属于这个实例"的意思。
    /// </para>
    /// </remarks>
    public static void AssertBinding(
        object receiver,
        RemoteServiceBinding? declared,
        RemoteMethodDescriptor descriptor,
        string endpoint)
    {
        ArgumentNullException.ThrowIfNull(receiver);
        ArgumentNullException.ThrowIfNull(descriptor);
        ArgumentNullException.ThrowIfNull(endpoint);

        if (declared is null)
        {
            throw new RemoteBindingException(
                endpoint,
                $"Service \"{descriptor.Service}\" has no visible Remote binding");
        }

        // ① 绑定必须属于这个实例。引用相等，不是值相等。
        if (!ReferenceEquals(declared.Service, receiver))
        {
            throw new RemoteBindingException(
                endpoint,
                $"Service \"{descriptor.Service}\" has a binding that points at another instance");
        }

        // ② serviceKey 必须与 descriptor 声明的一致。
        if (!string.Equals(declared.ServiceKey, descriptor.Service, StringComparison.Ordinal))
        {
            throw new RemoteBindingException(
                endpoint,
                $"Service \"{descriptor.Service}\" declares its key as \"{declared.ServiceKey}\"");
        }

        // ③ namespace 必须一致；descriptor 没写时约定等于 Service。
        var expectedNamespace = descriptor.Namespace ?? descriptor.Service;
        if (!string.Equals(declared.Namespace, expectedNamespace, StringComparison.Ordinal))
        {
            throw new RemoteBindingException(
                endpoint,
                $"Service \"{descriptor.Service}\" declares namespace \"{declared.Namespace}\" "
                + $"but the endpoint requires \"{expectedNamespace}\"");
        }
    }
}

/// <summary>
/// 一个服务对外的远端绑定元数据（上游 <c>TypertGatewayBinding</c>）。
/// </summary>
/// <remarks>
/// <b>⚠️ <see cref="Service"/> 是**服务实例本身**，不是它的名字。</b> 上游存的是对象引用、
/// 用 <c>!==</c> 比；本仓同样存引用、用 <see cref="ReferenceEquals(object, object)"/> 比。
/// 若这里改成存 service key 的字符串，上面那条"绑定是从别处抄来的"就查不出来了。
/// </remarks>
public sealed record RemoteServiceBinding
{
    /// <summary>这个绑定所属的服务实例。</summary>
    public required object Service { get; init; }

    /// <summary>服务键（上游 <c>serviceKey</c>）。</summary>
    public required string ServiceKey { get; init; }

    /// <summary>线上命名空间（上游 <c>namespace</c>）。</summary>
    public required string Namespace { get; init; }
}

/// <summary>远端服务不在上下文里（上游 <c>gateway/service-unavailable</c>）。</summary>
public sealed class RemoteServiceUnavailableException(string endpoint, string service)
    : Exception($"Remote endpoint \"{endpoint}\" cannot reach Service \"{service}\": it is not provided by the caller's context")
{
    /// <summary>端点名。</summary>
    public string Endpoint { get; } = endpoint;

    /// <summary>拿不到的服务键。</summary>
    public string Service { get; } = service;
}

/// <summary>服务的远端绑定缺失或不一致（上游 <c>gateway/binding-invalid</c>）。</summary>
public sealed class RemoteBindingException(string endpoint, string problem)
    : Exception($"Remote endpoint \"{endpoint}\" has an unusable Service binding: {problem}")
{
    /// <summary>端点名。</summary>
    public string Endpoint { get; } = endpoint;

    /// <summary>具体问题。</summary>
    public string Problem { get; } = problem;
}

/// <summary>一个服务实例怎么暴露自己的远端绑定（上游 <c>Reflect.get(receiver, 'typertRemote')</c>）。</summary>
/// <remarks>
/// <para>
/// <b>⚠️ C# 没有 <c>Reflect.get</c>，所以要用一个接口把它显式化。</b> 上游是动态查属性，
/// 于是"实现类根本不知道自己是远端服务"也能工作——生成器在装配时把绑定挂上去。
/// 本仓没有生成器（<c>N030</c>），所以由服务自己声明：
/// 实现 <see cref="IRemoteBoundService"/> 的实例才可能被远端调用。
/// </para>
/// <para>
/// <b>⚠️ 这不是"多一层仪式"，而是一处**变得更好**的差异。</b> 上游的绑定是运行期挂上去的，
/// 忘了挂就是运行期错误（<c>has no visible typertRemote binding</c>）；
/// 本仓要求实现接口，于是"忘了声明"变成编译期错误。**顺手收紧了，代价是实现类多一行。**
/// </para>
/// </remarks>
public interface IRemoteBoundService
{
    /// <summary>这个服务的远端绑定。**必须指向 <see langword="this"/>**。</summary>
    RemoteServiceBinding RemoteBinding { get; }
}

/// <summary>从服务实例上读远端绑定。</summary>
public static class Bindings
{
    /// <summary>读一个服务的远端绑定；它没声明时给 <see langword="null"/>。</summary>
    /// <param name="service">服务实例。</param>
    /// <returns>绑定；未声明时 <see langword="null"/>。</returns>
    /// <remarks>
    /// <b>⚠️ 返回 <see langword="null"/> 而不是抛</b>：判定"有没有绑定"是
    /// <see cref="RemoteReceiverResolver.AssertBinding"/> 的事，
    /// 这里只是取值——两件事分开，诊断才能说清是"没声明"还是"声明的对不上"。
    /// </remarks>
    public static RemoteServiceBinding? Of(object service) =>
        (service as IRemoteBoundService)?.RemoteBinding;
}
