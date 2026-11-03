namespace Dsh.Ai;

/// <summary>dsh-llm 自己拥有的、跨边界传递的标识（上游 <c>brand.ts</c>，76 行）。</summary>
/// <remarks>
/// <para>
/// <b>为什么要有这一层：</b>上游给每个 id 打了名义类型（<c>Branded&lt;'ToolCallId'&gt;</c>），
/// 于是"把消息 id 当成工具调用 id 传进去"在编译期就过不去。这件事在本仓同样成立，
/// 而且更值得做——C# 的 <see langword="string"/> 到处都是，工具结果错挂到另一条消息上
/// 不会有任何症状，直到某次回放发现两轮的工具结果互换了。
/// </para>
/// <para>
/// <b>为什么手写而不是 <c>readonly record struct X(string Value)</c>：</b>位置记录会生成
/// 一个非空 <c>Value</c> 属性，而 <c>default(X)</c> 绕过构造函数把 <c>Value</c> 填成
/// <see langword="null"/>。一旦这个 <see langword="null"/> 流到
/// <c>Value.Length</c> 上就是空引用，且用 <c>?? string.Empty</c> 去打补丁会被
/// 可空性分析判成"永不发生"。手写一个返回 <see cref="string.Empty"/> 的属性、
/// 并用 <see cref="IsEmpty"/> 表达"这是默认值"，是唯一不撒谎的写法。
/// </para>
/// <para>
/// <b>相等性按值、序数比较。</b> 不能用 <c>record struct</c> 的默认实现：它会比私有字段，
/// 于是 <c>new ToolCallId("")</c> 与 <c>default</c> 不相等——而它们表达的是同一件事
/// （"没有 id"）。本类所有 id 的相等性都落到 <see cref="string"/> 的
/// <see cref="StringComparison.Ordinal"/> 上。
/// </para>
/// <para>
/// <b>刻意晚加的：</b><c>LlmAttemptId</c>（§231 之前没有消费者，到 <c>assistant-stream</c>
/// 才有帧上的 <c>attemptId</c>）与 <c>ReasoningEffortId</c>（消费者是 B1.2 的
/// <c>GenerateOptions</c>）。上游把它们放在同一个文件里是因为 JS 一个文件可以只导出类型；
/// 本仓不写没有消费者的代码，到那一批再加，成本是同一个文件里多一个结构体。
/// </para>
/// </remarks>
public readonly struct MessageId : IEquatable<MessageId>
{
    private readonly string? _value;

    /// <summary>构造一个消息标识。</summary>
    /// <param name="value">不透明的标识字符串。</param>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> 为 <see langword="null"/>。</exception>
    public MessageId(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        _value = value;
    }

    /// <summary>标识字符串；默认值为空串而非 <see langword="null"/>。</summary>
    public string Value => _value ?? string.Empty;

    /// <summary>是否为默认值（从未赋过值的 id）。</summary>
    public bool IsEmpty => string.IsNullOrEmpty(_value);

    /// <inheritdoc />
    public bool Equals(MessageId other) => string.Equals(Value, other.Value, StringComparison.Ordinal);

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is MessageId other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Value);

    /// <inheritdoc />
    public override string ToString() => Value;

    /// <summary>相等。</summary>
    /// <param name="left">左。</param>
    /// <param name="right">右。</param>
    /// <returns>是否相等。</returns>
    public static bool operator ==(MessageId left, MessageId right) => left.Equals(right);

    /// <summary>不等。</summary>
    /// <param name="left">左。</param>
    /// <param name="right">右。</param>
    /// <returns>是否不等。</returns>
    public static bool operator !=(MessageId left, MessageId right) => !left.Equals(right);
}

/// <summary>把模型发出的工具调用与它的结果关联起来的标识。</summary>
/// <remarks>
/// 真实适配器由 provider 签发，mock 与装配兜底由 <see cref="BlockAssembler"/> 合成
/// （<c>call-{index}</c>）。与 <see cref="MessageId"/> 是**两个不同的类型**，这正是要点：
/// 两者都是"消息里的 id"，混用不会有症状，只会让结果错挂。
/// </remarks>
public readonly struct ToolCallId : IEquatable<ToolCallId>
{
    private readonly string? _value;

    /// <summary>构造一个工具调用标识。</summary>
    /// <param name="value">provider 签发或合成的标识。</param>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> 为 <see langword="null"/>。</exception>
    public ToolCallId(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        _value = value;
    }

    /// <summary>标识字符串；默认值为空串而非 <see langword="null"/>。</summary>
    /// <remarks>
    /// 空串是**有意义的输入**而不只是默认值：上游的流式压缩把
    /// <c>tool-call-delta</c> 的空 id 当作"这条 delta 不能进压缩记录"的判据。
    /// </remarks>
    public string Value => _value ?? string.Empty;

    /// <summary>是否为空 id（含从未赋值）。</summary>
    public bool IsEmpty => string.IsNullOrEmpty(_value);

    /// <inheritdoc />
    public bool Equals(ToolCallId other) => string.Equals(Value, other.Value, StringComparison.Ordinal);

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is ToolCallId other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Value);

    /// <inheritdoc />
    public override string ToString() => Value;

    /// <summary>相等。</summary>
    /// <param name="left">左。</param>
    /// <param name="right">右。</param>
    /// <returns>是否相等。</returns>
    public static bool operator ==(ToolCallId left, ToolCallId right) => left.Equals(right);

    /// <summary>不等。</summary>
    /// <param name="left">左。</param>
    /// <param name="right">右。</param>
    /// <returns>是否不等。</returns>
    public static bool operator !=(ToolCallId left, ToolCallId right) => !left.Equals(right);
}

/// <summary>provider 签发的请求标识，只用于诊断，不参与任何路由。</summary>
public readonly struct ProviderRequestId : IEquatable<ProviderRequestId>
{
    private readonly string? _value;

    /// <summary>构造一个 provider 请求标识。</summary>
    /// <param name="value">provider 签发的不透明字符串。</param>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> 为 <see langword="null"/>。</exception>
    public ProviderRequestId(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        _value = value;
    }

    /// <summary>标识字符串；默认值为空串而非 <see langword="null"/>。</summary>
    public string Value => _value ?? string.Empty;

    /// <summary>是否为空 id（含从未赋值）。</summary>
    public bool IsEmpty => string.IsNullOrEmpty(_value);

    /// <inheritdoc />
    public bool Equals(ProviderRequestId other) =>
        string.Equals(Value, other.Value, StringComparison.Ordinal);

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is ProviderRequestId other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Value);

    /// <inheritdoc />
    public override string ToString() => Value;

    /// <summary>相等。</summary>
    /// <param name="left">左。</param>
    /// <param name="right">右。</param>
    /// <returns>是否相等。</returns>
    public static bool operator ==(ProviderRequestId left, ProviderRequestId right) => left.Equals(right);

    /// <summary>不等。</summary>
    /// <param name="left">左。</param>
    /// <param name="right">右。</param>
    /// <returns>是否不等。</returns>
    public static bool operator !=(ProviderRequestId left, ProviderRequestId right) => !left.Equals(right);
}

/// <summary>附件存储里一个不可变对象的标识（内容是 <c>sha256:…</c> 摘要）。</summary>
/// <remarks>
/// 上游定义在 <c>@deepseek-ai/dsh-attachment</c>；本仓此刻只需要"内容块引用的形状"，
/// 见 <see cref="ImageAttachmentRef"/> 的说明。
/// </remarks>
public readonly struct AttachmentId : IEquatable<AttachmentId>
{
    private readonly string? _value;

    /// <summary>构造一个附件标识。</summary>
    /// <param name="value">形如 <c>sha256:…</c> 的不透明标识。</param>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> 为 <see langword="null"/>。</exception>
    public AttachmentId(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        _value = value;
    }

    /// <summary>标识字符串；默认值为空串而非 <see langword="null"/>。</summary>
    public string Value => _value ?? string.Empty;

    /// <summary>是否为空 id（含从未赋值）。</summary>
    public bool IsEmpty => string.IsNullOrEmpty(_value);

    /// <inheritdoc />
    public bool Equals(AttachmentId other) => string.Equals(Value, other.Value, StringComparison.Ordinal);

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is AttachmentId other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Value);

    /// <inheritdoc />
    public override string ToString() => Value;

    /// <summary>相等。</summary>
    /// <param name="left">左。</param>
    /// <param name="right">右。</param>
    /// <returns>是否相等。</returns>
    public static bool operator ==(AttachmentId left, AttachmentId right) => left.Equals(right);

    /// <summary>不等。</summary>
    /// <param name="left">左。</param>
    /// <param name="right">右。</param>
    /// <returns>是否不等。</returns>
    public static bool operator !=(AttachmentId left, AttachmentId right) => !left.Equals(right);
}

/// <summary>适配器自有的推理强度选择值（不透明、稳定）。</summary>
/// <remarks>
/// <para>
/// 上游 <c>brand.ts</c> 里它与 <see cref="MessageId"/> 同族，而本批之前没有消费者，
/// 所以到 B1.2（<c>GenerateOptions</c> 与 <c>LlmCallConfig</c> 出现）才加进来。
/// </para>
/// <para>
/// <b>它不是枚举。</b> 取值由各适配器自己声明（DeepSeek 的 <c>high</c>/<c>max</c>、
/// 别的路由的 <c>low</c>/<c>medium</c>…），harness 只负责"原样搬运 + 与声明集合比对"。
/// 写成枚举就把"新增一档强度"变成一次全仓改动，而它本该是适配器私事。
/// </para>
/// </remarks>
public readonly struct ReasoningEffortId : IEquatable<ReasoningEffortId>
{
    private readonly string? _value;

    /// <summary>构造一个推理强度标识。</summary>
    /// <param name="value">适配器声明的不透明取值。</param>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> 为 <see langword="null"/>。</exception>
    public ReasoningEffortId(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        _value = value;
    }

    /// <summary>标识字符串；默认值为空串而非 <see langword="null"/>。</summary>
    public string Value => _value ?? string.Empty;

    /// <summary>是否为空 id（含从未赋值）。</summary>
    public bool IsEmpty => string.IsNullOrEmpty(_value);

    /// <inheritdoc />
    public bool Equals(ReasoningEffortId other) => string.Equals(Value, other.Value, StringComparison.Ordinal);

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is ReasoningEffortId other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Value);

    /// <inheritdoc />
    public override string ToString() => Value;

    /// <summary>相等。</summary>
    /// <param name="left">左。</param>
    /// <param name="right">右。</param>
    /// <returns>是否相等。</returns>
    public static bool operator ==(ReasoningEffortId left, ReasoningEffortId right) => left.Equals(right);

    /// <summary>不等。</summary>
    /// <param name="left">左。</param>
    /// <param name="right">右。</param>
    /// <returns>是否不等。</returns>
    public static bool operator !=(ReasoningEffortId left, ReasoningEffortId right) => !left.Equals(right);
}

/// <summary>一次模型流式尝试的身份，**在一个代理的生命周期内**唯一。</summary>
/// <remarks>
/// <para>
/// 上游是 <c>Branded&lt;'LlmAttemptId'&gt;</c>，拼法是 <c>`${sessionId}:${attempt}`</c>——
/// 冒号左边是会话、右边是那条会话里的第几次尝试。**唯一性的范围就是这句话里写的那两个**：
/// 换一个代理、重新附加一次会话，计数从头开始，于是同一个字符串会再出现一次。
/// 这不是缺陷，是"代理生命周期内的局部身份"这件事本身的含义。
/// </para>
/// <para>
/// <b>它是 <see cref="ToolCallId"/> 的同族，而不是 <c>record struct</c>。</b> 理由与
/// <c>Ids.cs</c> 头注写的一样：<c>default(X)</c> 绕过构造函数，位置记录会让 <c>Value</c>
/// 变成 <see langword="null"/>。它对消费者的意义只有一个——"这条帧属于哪一次尝试"，
/// 所以相等性必须是**按值、序数**的，不能按字段默认实现走。
/// </para>
/// <para>
/// <b>本批之前刻意没加</b>（见 <see cref="MessageId"/> 的注）：那时没有消费者。
/// §231 落 <c>assistant-stream</c> 才有第一个——帧上的 <c>attemptId</c>。
/// </para>
/// </remarks>
public readonly struct LlmAttemptId : IEquatable<LlmAttemptId>
{
    private readonly string? _value;

    /// <summary>构造一次尝试的身份。</summary>
    /// <param name="value">不透明的标识字符串。</param>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> 为 <see langword="null"/>。</exception>
    public LlmAttemptId(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        _value = value;
    }

    /// <summary>标识字符串；默认值为空串而非 <see langword="null"/>。</summary>
    public string Value => _value ?? string.Empty;

    /// <summary>是否为空 id（含从未赋值）。</summary>
    public bool IsEmpty => string.IsNullOrEmpty(_value);

    /// <inheritdoc />
    public bool Equals(LlmAttemptId other) => string.Equals(Value, other.Value, StringComparison.Ordinal);

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is LlmAttemptId other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Value);

    /// <inheritdoc />
    public override string ToString() => Value;

    /// <summary>相等。</summary>
    /// <param name="left">左。</param>
    /// <param name="right">右。</param>
    /// <returns>是否相等。</returns>
    public static bool operator ==(LlmAttemptId left, LlmAttemptId right) => left.Equals(right);

    /// <summary>不等。</summary>
    /// <param name="left">左。</param>
    /// <param name="right">右。</param>
    /// <returns>是否不等。</returns>
    public static bool operator !=(LlmAttemptId left, LlmAttemptId right) => !left.Equals(right);
}
