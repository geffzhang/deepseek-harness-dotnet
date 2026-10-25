namespace Dsh.Session.Format;

using Dsh.Cosmokit;

/// <summary>一份落盘会话的逻辑头（上游 <c>SessionFormatHeader</c>）。</summary>
/// <remarks>
/// <para>
/// <b>它是"JSON 对象 + 必填字段"，不是"一组字段"。</b> 上游写成
/// <c>interface SessionFormatHeader extends SessionFormatJsonObject</c>：除了
/// <c>version</c>/<c>id</c>/… 这些必填项，它**可以带任意别的键**，而且那些键必须原样穿过
/// 每一次迁移（<c>{ ...header, version: 1 }</c>）。把类型做成只有已知字段的 record，
/// 第一次跨版本迁移就会把"这个版本多出来的字段"悄悄丢掉——而丢掉的字段里可能有
/// <c>agentPreset</c> 这类会改变请求路由的东西。
/// </para>
/// <para>
/// <b>四个可选项是"宽松"的。</b> <see cref="Cwd"/> / <see cref="ParentSession"/> /
/// <see cref="Origin"/> / <see cref="AgentPreset"/> 只在值真的是字符串时才有值，否则是
/// <see cref="Optional{T}.Unset"/>——上游的类型声明在这四个上也是"断言"，运行时可以塞进
/// 任何东西，而所有读取点做的都是 <c>=== 'code'</c> / <c>=== undefined</c> 这类判断。
/// 要拿原值走 <see cref="SessionJsonObject.Get(string)"/>，那里没有断言。
/// </para>
/// <para>
/// <b>构造期就校验。</b> 上游的校验在 <c>snapshotSessionFormatHeader</c> 里，本仓放进了
/// 构造函数：于是"一个 <see cref="SessionFormatHeader"/> 实例"直接等于"一份通过校验的头"，
/// 不存在第二种状态。代价是 <see cref="With"/> 的失败消息用的是默认标签而不是调用点的标签
/// （`C125`）。
/// </para>
/// </remarks>
public sealed class SessionFormatHeader : SessionJsonObject
{
    /// <summary>默认的校验标签。</summary>
    public const string DefaultLabel = "Session header";

    /// <summary>从一组成员构造并校验。</summary>
    /// <param name="entries">成员。</param>
    /// <param name="label">诊断主语。</param>
    /// <exception cref="SessionFormatException">缺少或不满足必填项。</exception>
    public SessionFormatHeader(
        IEnumerable<KeyValuePair<string, SessionJsonValue>> entries,
        string label = DefaultLabel)
        : base(entries)
    {
        Version = SessionFormatJson.Version(Get("version"));
        Id = SessionFormatJson.RequireString(this, "id", label);
        CreatedAt = SessionFormatJson.Count(Get("createdAt"), $"{label} createdAt");
        IsSeeded = SessionFormatJson.RequireBoolean(this, "isSeeded", label);
        DelegationDepth = SessionFormatJson.Count(Get("delegationDepth"), $"{label} delegationDepth");

        Cwd = SessionFormatJson.LenientString(this, "cwd");
        ParentSession = SessionFormatJson.LenientString(this, "parentSession");
        Origin = SessionFormatJson.LenientString(this, "origin");
        AgentPreset = SessionFormatJson.LenientString(this, "agentPreset");
    }

    /// <summary>把任意 JSON 值当成头来校验并接管。</summary>
    /// <param name="value">候选值。</param>
    /// <param name="label">诊断主语。</param>
    /// <returns>校验通过的头。</returns>
    /// <exception cref="SessionFormatException">不是对象，或缺少必填项。</exception>
    /// <remarks>
    /// 这是上游 <c>snapshotSessionFormatHeader</c> 的对等物。它先判"是不是对象"再判字段，
    /// 因为两条消息不同（<c>{label} must be a JSON object</c> 与 <c>{label} id must be a string</c>），
    /// 而调用方——尤其 <c>readHeader</c> 的 <c>malformed</c> 分支——把消息原样端给用户。
    /// </remarks>
    public static SessionFormatHeader Snapshot(SessionJsonValue value, string label = DefaultLabel)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value is not SessionJsonObject @object)
        {
            throw new SessionFormatException($"{label} must be a JSON object");
        }

        return new SessionFormatHeader(@object.Entries, label);
    }

    /// <summary>格式版本。</summary>
    public long Version { get; }

    /// <summary>会话 id。</summary>
    public string Id { get; }

    /// <summary>创建时刻（Unix 纪元毫秒）。</summary>
    public long CreatedAt { get; }

    /// <summary>是否带种子。</summary>
    public bool IsSeeded { get; }

    /// <summary>委派深度。</summary>
    public long DelegationDepth { get; }

    /// <summary>工作目录；缺席或不是字符串时为空。</summary>
    public Optional<string> Cwd { get; }

    /// <summary>父会话 id；缺席或不是字符串时为空。</summary>
    public Optional<string> ParentSession { get; }

    /// <summary>来源（目前只有 <c>subagent</c>）；缺席或不是字符串时为空。</summary>
    public Optional<string> Origin { get; }

    /// <summary>agent 预设名；缺席或不是字符串时为空。</summary>
    public Optional<string> AgentPreset { get; }

    /// <summary>改格式版本，其余键与顺序不变（等价于 <c>{ ...header, version: N }</c>）。</summary>
    /// <param name="version">新版本号。</param>
    /// <returns>新头。</returns>
    /// <remarks>
    /// 每一条相邻迁移的头转换都只做这一件事。单独给一个方法，是为了让
    /// "迁移只改版本号"与"迁移改了别的东西"在代码里长得不一样。
    /// </remarks>
    public SessionFormatHeader WithVersion(long version) => With("version", SessionJsonNumber.Of(version));

    /// <inheritdoc />
    public override SessionFormatHeader With(string key, SessionJsonValue value) =>
        new(base.With(key, value).Entries);
}
