namespace Dsh.Session.Format.Catalog;

using Dsh.Cosmokit;
using Dsh.Session;

/// <summary>把格式层的逻辑头投影成活会话头，并交给已安装的会话校验（上游 <c>current.ts</c> 的头半边）。</summary>
/// <remarks>
/// <para>
/// <b>为什么需要投影，而不是像上游那样一个 <c>as</c> 断言。</b> 上游两个类型在运行时是
/// **同一个对象**：<c>SessionFormatHeader</c> 是 <c>SessionFormatJsonObject</c> 的结构子类型，
/// <c>SessionHeader</c> 也是，所以 <c>header as unknown as SessionHeader</c> 拿到的是同一堆键。
/// 本仓是两个真实类型（一个是 JSON 对象，一个是 <c>sealed record</c>），必须有显式投影。
/// 投影本身没有语义——它是"同一份元数据的两种视图"。
/// </para>
/// <para>
/// <b>投影会丢掉的东西是刻意的。</b> 格式层的头可以带任意额外键（`C125`：迁移必须原样穿过
/// 未知字段），而活会话头只有九个字段。所以投影是**有损**的，且只用在"校验"这一处：
/// 校验关心的是那九个字段，额外键由格式层自己的校验负责。
/// </para>
/// </remarks>
public static class CurrentSessionValidation
{
    /// <summary>把一份格式化头投影成活会话头。</summary>
    /// <param name="header">格式层的头。</param>
    /// <returns>活会话头。</returns>
    /// <exception cref="SessionFormatException"><c>origin</c> 是 <c>subagent</c> 之外的值。</exception>
    /// <remarks>
    /// <c>origin</c> 那条抛在正常路径上不可达：能走到这里的头已经过了
    /// <c>AssertReleasedV4Header</c>，它只允许缺席或 <c>subagent</c>。写在投影里是为了
    /// "越界值"有一个明确的落点，而不是被静默当成 <see langword="false"/>。
    /// </remarks>
    public static SessionHeader ToSessionHeader(SessionFormatHeader header)
    {
        ArgumentNullException.ThrowIfNull(header);

        var subagent = false;
        if (header.Origin.HasValue)
        {
            if (header.Origin.Value != "subagent")
            {
                throw new SessionFormatException(
                    $"format v{header.Version} header origin must be \"subagent\", got \"{header.Origin.Value}\"");
            }

            subagent = true;
        }

        return new SessionHeader
        {
            Id = new SessionId(header.Id),
            CreatedAt = header.CreatedAt,
            Cwd = header.Cwd.HasValue ? header.Cwd.Value : null,
            ParentSession = header.ParentSession.HasValue ? new SessionId(header.ParentSession.Value) : null,
            IsSeeded = header.IsSeeded,
            IsSubagentOrigin = subagent,
            DelegationDepth = header.DelegationDepth,
            AgentPreset = header.AgentPreset.HasValue ? header.AgentPreset.Value : null,
        };
    }

    /// <summary>用已安装的会话包校验一份当前格式头。</summary>
    /// <param name="headerValue">不可信的物理头，**裸值**（不是已校验的 <see cref="SessionFormatHeader"/>）。</param>
    /// <exception cref="InvalidOperationException">版本不是当前版本。</exception>
    /// <exception cref="SessionFormatException">头不是对象、版本号非法或字段越界。</exception>
    /// <remarks>
    /// <para>
    /// <b>参数故意收裸值。</b> 上游签名写的是 <c>SessionFormatHeader</c>，但那是 TS 的**结构
    /// 类型**，传一份 v0 头进去完全合法——函数体内第一件事就是比 <c>version</c>。本仓的
    /// <see cref="SessionFormatHeader"/> 是构造期校验过的类型，v0 头（<c>seedLength</c> 而非
    /// <c>isSeeded</c>）**根本造不出来**：先构造就会抛 <c>isSeeded must be a boolean</c>，
    /// 于是"版本不对，请升级"被换成了"你的数据坏了"。收裸值 + 先比版本，才是上游的语义。
    /// </para>
    /// <para>
    /// <b>版本检查在进入会话校验之前。</b> 一份 v0 的头交给 <see cref="Session.FromRestore"/>
    /// 会先撞上"字段形状"那一层（v0 的 <c>seedLength</c> 不是 <c>isSeeded</c>），报出来的
    /// 是"头缺字段"，而真正的原因是"这不是当前版本"。两条消息对用户完全不同：
    /// 一条让他升级，另一条说他数据坏了。
    /// </para>
    /// <para>
    /// 空种子 + <see cref="SessionSeedEventState.Detached"/> 是上游的 <c>'detached'</c>：
    /// 这次校验不消费任何事件，只让会话构造函数把头验一遍。
    /// </para>
    /// </remarks>
    public static void ValidateInstalledCurrentSessionHeader(SessionJsonValue headerValue)
    {
        ArgumentNullException.ThrowIfNull(headerValue);

        // 先只看 version（`InspectVersion` 不碰别的键，这正是它存在的理由），
        // 因此"版本太新/太旧"永远比"字段不符"先说出口。
        var version = SessionFormatJson.InspectVersion(headerValue);
        if (version != SessionFormats.Version)
        {
            throw new InvalidOperationException(
                $"installed Session format is v{SessionFormats.Version}, got v{version}");
        }

        var header = SessionFormatHeader.Snapshot(headerValue);
        Session.FromRestore(
            new SessionId(header.Id),
            [],
            ToSessionHeader(header),
            new SessionLogOffset(0),
            SessionSeedEventState.Detached);
    }
}
