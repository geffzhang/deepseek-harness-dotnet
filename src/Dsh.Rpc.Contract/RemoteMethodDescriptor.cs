namespace Dsh.Rpc;

/// <summary>
/// 把一个公开实例方法标记为可经 RPC 表面调用的远端方法（上游 <c>typert/protocol</c> 的
/// <c>@Remote</c> 装饰器）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 这个标注只是一个标记，不携带调用信息。</b> 上游的 <c>@Remote</c> 往类原型上写一个
/// 版本化描述符（<c>RemoteMethodDescriptorV1</c>），而真正的调用契约（参数名、codec、
/// 是否流、上行 codec）由 <c>typert/generator</c> 从 TypeScript AST **编译期生成**。
/// </para>
/// <para>
/// <b>⚠️ 本仓没有生成器（见差异账 <c>C081</c>／<c>N030</c>）。</b> 所以标注只承担"这个方法要
/// 暴露"这一件事，其余信息必须由调用方在 <see cref="RemoteMethodDescriptor"/> 里**手写**。
/// 手写必然可能与实现脱节——这正是 <see cref="RemoteDescriptorGuard"/> 存在的理由。
/// </para>
/// </remarks>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = true)]
public sealed class RemoteMethodAttribute : Attribute
{
    /// <summary>创建一个远端方法标注。</summary>
    public RemoteMethodAttribute()
    {
    }

    /// <summary>创建一个带显式导出名的远端方法标注。</summary>
    /// <param name="exportName">线上的方法名；省略时用方法本身的名字。</param>
    /// <remarks>
    /// <b>⚠️ 导出名与方法名可以不同。</b> 上游 <c>RemoteMethodMarker.exportName</c> 就是这个意思——
    /// 实现改名而线上名保持不变，是 API 兼容的常规手段。
    /// </remarks>
    public RemoteMethodAttribute(string exportName) => ExportName = exportName;

    /// <summary>线上的方法名；<see langword="null"/> 表示与方法名相同。</summary>
    public string? ExportName { get; }
}

/// <summary>
/// 一个远端方法的**调用契约**（上游 <c>typert/protocol</c> 的 <c>InvocationDescriptor</c> 的本仓投影）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 与上游的结构性差异（<c>N030</c>）：这个对象是**手写**的，不是生成的。</b>
/// 上游 15 个字段里的三个在运行期被类型擦除（参数名、<c>acceptsUndefined</c>、
/// 上行 codec 的 <c>In</c> 类型参数），只能用编译期生成器拿；本仓拿不到，于是退化为手写。
/// </para>
/// <para>
/// <b>⚠️ 少了三个字段，如实记账：</b>
/// ① 无 <c>acceptsUndefined</c>（复用 <c>C004</c> 的 <c>Optional&lt;T&gt;</c> 语义）；
/// ② 无 <c>strict</c> codec 的 <c>encode/decode</c> 钩子（二进制附件通道见 <c>N029</c>）；
/// ③ 无 <c>sourceLocation</c>（手写没有源码位置可记）。
/// </para>
/// </remarks>
public sealed record RemoteMethodDescriptor
{
    /// <summary>承载这个方法的服务键（上游 <c>service</c>）。</summary>
    public required string Service { get; init; }

    /// <summary>线上命名空间；省略时等于 <see cref="Service"/>（上游 <c>namespace</c>）。</summary>
    public string? Namespace { get; init; }

    /// <summary>
    /// C# 侧的公开实例方法名（上游 <c>method</c> 的**实现**那一半）。
    /// </summary>
    /// <remarks>
    /// <b>⚠️ 这里是 PascalCase，不是线上的 camelCase。</b> 上游是 TypeScript，方法名本来
    /// 就是 camelCase，一个字段就够；C# 的公开方法按规范是 PascalCase，而线上端点名沿用
    /// 上游的 camelCase。<b>两者必须分开记，不能靠"转换成小写首字母"猜</b>——
    /// 猜不准（<c>DiscoverModelsAsync</c> 的线上名是 <c>discoverModels</c>，去掉了 Async 后缀）。
    /// </remarks>
    public required string Method { get; init; }

    /// <summary>
    /// 线上端点名（上游 <c>RemoteMethodMarker.exportName</c>）；省略时等于 <see cref="Method"/>。
    /// </summary>
    /// <remarks>
    /// <b>⚠️ 与上游的一处结构性差异（<c>N030</c> 的延伸）。</b> 上游的实现名与导出名默认同一套
    /// 命名规范（都是 camelCase），所以 <c>exportName</c> 只在少数别名场景出现；
    /// 本仓每个方法都要过一次 <c>PascalCase → camelCase</c> 的命名边界，所以这个字段**几乎总要显式给**。
    /// </remarks>
    public string? ExportName { get; init; }

    /// <summary>线上端点名（已应用 <c>ExportName ?? Method</c> 的默认规则）。</summary>
    public string WireMethod => ExportName ?? Method;

    /// <summary>实现成员名（上游 <c>implementation</c>）；省略时等于 <see cref="Method"/>。</summary>
    public string? Implementation { get; init; }

    /// <summary>
    /// 是否流方法（上游 <c>mode?: 'stream'</c>）。
    /// </summary>
    /// <remarks>
    /// <b>⚠️ 这是"一元还是流"的**唯一**判决依据</b>——上游用
    /// <c>descriptor.mode !== undefined</c> 在两处互斥诊断，不看端点名、不看调用哪个方法。
    /// </remarks>
    public bool IsStream { get; init; }

    /// <summary>有序的业务参数（上游 <c>parameters</c>）。</summary>
    public IReadOnlyList<RemoteParameterDescriptor> Parameters { get; init; } = [];

    /// <summary>
    /// 传输取消信号是否占用一个方法参数位（上游 <c>cancellation?: { parameter: 'signal' }</c>）。
    /// </summary>
    /// <remarks>
    /// <b>⚠️ 上游的原则：取消信号进参数列表，但不进线上 args。</b> 同一原则也适用于上行——
    /// 方法通过 <c>RemoteInvocation.uplink()</c> 读上行项，所以没有任何上行项进入参数列表。
    /// </remarks>
    public bool HasCancellationParameter { get; init; }
}

/// <summary>
/// 一个业务参数的契约（上游 <c>InvocationParameterDescriptor</c> 的本仓投影）。
/// </summary>
/// <remarks>
/// <b>⚠️ <see cref="Name"/> 是**方法参数的源码名**，<see cref="Wire"/> 是线上字段名。</b>
/// 两者默认相同，但可以不同——上游的默认规则是 <c>wire ?? name</c>。
/// </remarks>
public sealed record RemoteParameterDescriptor
{
    /// <summary>源码层参数名（上游 <c>name</c>）。</summary>
    public required string Name { get; init; }

    /// <summary>线上 <c>args</c> 对象里的键（上游 <c>wire</c>）；省略时等于 <see cref="Name"/>。</summary>
    public string? Wire { get; init; }

    /// <summary>
    /// 这个参数是纯 JSON，还是需要一次 Host 侧 lookup（上游 <c>source: 'json' | 'lookup'</c>）。
    /// </summary>
    /// <remarks>
    /// <b>⚠️ lookup 参数的门槛比 JSON 参数高两条</b>（上游 <c>assertExactArguments</c> 的
    /// <c>acceptsMissing</c> 只收 <c>source === 'json'</c>）：
    /// ① lookup id **永不可缺**——缺了就没有东西可查，不是"用默认值"；
    /// ② lookup 不走 codec 解码（它的值由查找器解析，不来自线上 JSON）。
    /// </remarks>
    public RemoteParameterSource Source { get; init; } = RemoteParameterSource.Json;

    /// <summary>
    /// lookup 参数对应的 provider 键（上游 <c>lookup</c>）；JSON 参数为 <see langword="null"/>。
    /// </summary>
    /// <remarks>
    /// <b>⚠️ lookup 参数没有这个键就无法解析</b>——上游把它当作 <c>gateway/lookup-unavailable</c>
    /// 的一种情形（`lookup parameter ... has no provider key`），而不是"回退成 JSON"。
    /// 回退会让一个本该查库的参数被当成裸字符串传进方法，那种错在运行期看不出来。
    /// </remarks>
    public string? LookupKey { get; init; }

    /// <summary>
    /// 这个 JSON 字段允许缺席（上游 <c>acceptsUndefined: true</c>）。
    /// </summary>
    /// <remarks>
    /// <b>⚠️ 与 <c>C004</c> 的关系：</b> 上游用这个字段区分 <c>T | undefined</c> 与
    /// <c>T</c>（运行期类型擦除，只有编译期生成器知道）。本仓没有生成器（<c>N030</c>），
    /// 所以这里<strong>手写</strong>，语义仍是"缺席合法，缺席即 undefined"——
    /// 落到实体值上由 <c>C004</c> 的 <c>Optional&lt;T&gt;</c> 承载。
    /// </remarks>
    public bool AcceptsUndefined { get; init; }

    /// <summary>线上字段名（已应用 <c>wire ?? name</c> 的默认规则）。</summary>
    public string WireName => Wire ?? Name;
}

/// <summary>一个参数的值从哪来（上游 <c>source</c>）。</summary>
public enum RemoteParameterSource
{
    /// <summary>线上 <c>args</c> 里的 JSON 值。</summary>
    Json,

    /// <summary>由 Host 侧查找器按 id 解析（上游 <c>lookup</c>）。</summary>
    Lookup,
}
