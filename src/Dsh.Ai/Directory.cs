namespace Dsh.Ai;

/// <summary>一条路由在**不依赖配置里的凭据引用**时自己做的认证。</summary>
/// <param name="Env">该路由的认证会读的环境变量，按查找顺序；什么都不读时为空列表。</param>
/// <param name="Oauth">已保存的 OAuth 登录能否为这条路由认证。</param>
public sealed record LlmNativeAuth(IReadOnlyList<string> Env, bool Oauth);

/// <summary>一个适配器插件可以**通过配置激活**的 provider 路由。</summary>
/// <remarks>
/// <para>
/// 配置界面把这份目录与 <see cref="Llm.LlmRuntime.ListProviders"/> 合并，
/// 于是"可配置但当前没启用"的路由也能出现在选择器里。
/// </para>
/// <para>
/// <b>"是记录"不等于"不可变值"：</b> <see cref="SettingsPath"/>、
/// <see cref="BaseUrlEnv"/> 与 <see cref="NativeAuth"/> 都是只读接口，
/// 调用方完全可以塞一个 <see cref="List{T}"/> 进来再改它。
/// 目录进出两端都走 <see cref="DirectoryEntries.Detach"/> 复制一遍，
/// 因为"目录项被外部改了一半"没有任何症状。
/// </para>
/// </remarks>
public sealed record LlmConfigurableProvider
{
    /// <summary>配置之后激活的路由键。</summary>
    public required string Provider { get; init; }

    /// <summary>配置界面显示的名字。</summary>
    public required string DisplayName { get; init; }

    /// <summary>配置这条 provider 的用户设置命名空间。</summary>
    public required string SettingsNs { get; init; }

    /// <summary>从该命名空间的 section 根到本 provider profile 对象的路径；空表示整节就是 profile。</summary>
    public required IReadOnlyList<string> SettingsPath { get; init; }

    /// <summary>
    /// 适配器是否**只因为配置声明了它**才认识这条路由（一个它自己不发布的网关或自建服务）。
    /// 缺省表示适配器不做这个区分；<see langword="false"/> 表示它做区分，且这条路由是它自带的。
    /// </summary>
    /// <remarks>
    /// 只有适配器能回答这个问题：从外面看，"用户新增的路由"和"用户改错的出厂路由"
    /// 长得一模一样——都是一条存储下来的 profile。
    /// </remarks>
    public bool? Declared { get; init; }

    /// <summary>profile 没写 <c>baseURL</c> 时适配器使用的端点；没有固定端点时缺省。</summary>
    public string? DefaultBaseUrl { get; init; }

    /// <summary>用来构造 provider 端点的环境变量；不报告时缺省。</summary>
    public IReadOnlyList<string>? BaseUrlEnv { get; init; }

    /// <summary>profile 没写凭据引用时适配器自己做的认证；不报告时缺省。</summary>
    public LlmNativeAuth? NativeAuth { get; init; }

    /// <summary>供修复使用的配置诊断；不受影响的模型可能仍然可用。</summary>
    public string? Error { get; init; }
}

/// <summary>目录项的复制与校验。</summary>
public static class DirectoryEntries
{
    /// <summary>连数组一起复制一个目录项，使两侧都无法改动对方的副本。</summary>
    /// <param name="entry">源目录项。</param>
    /// <returns>独立副本。</returns>
    /// <remarks>
    /// <b>为什么必须复制 <see cref="LlmConfigurableProvider.SettingsPath"/>：</b>
    /// 调用方通常直接把自己配置里的数组传进来。不复制的话，配置重载后适配器手里的
    /// 目录项会跟着变——而目录项的用途正是"重载之前的那一份声明"。
    /// </remarks>
    public static LlmConfigurableProvider Detach(LlmConfigurableProvider entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var nativeAuth = entry.NativeAuth;
        return entry with
        {
            SettingsPath = [.. entry.SettingsPath],
            BaseUrlEnv = entry.BaseUrlEnv is null ? null : [.. entry.BaseUrlEnv],
            NativeAuth = nativeAuth is null ? null : nativeAuth with { Env = [.. nativeAuth.Env] },
        };
    }
}

/// <summary>对一个配置还没存下来的 provider 端点做的一次探查。</summary>
/// <remarks>
/// 请求直接携带端点与凭据，而不是点名一条路由：**正在被新增的 provider 还没有路由名**。
/// </remarks>
public sealed record LlmModelDiscoveryRequest
{
    /// <summary>
    /// 这次编辑针对的路由（编辑已有路由时给出）。适配器已经知道它有哪些模型时，
    /// 直接从自己的注册表回答，不发网络请求——那是更准的答案，而且免费。
    /// </summary>
    public string? Provider { get; init; }

    /// <summary>要探查的端点。适配器已经描述得了的路由不需要它；描述不了的路由必须给。</summary>
    public string? BaseUrl { get; init; }

    /// <summary>端点讲的 wire 协议（草稿里写了才有）。</summary>
    public string? Api { get; init; }

    /// <summary>只为这一次探查使用的凭据；harness 永不存储它。</summary>
    public string? ApiKey { get; init; }
}

/// <summary>端点对自己的一条模型的报告。</summary>
/// <remarks>
/// 除了 id，别的字段都可缺省：多数 provider 的模型列表只说一个 id。
/// 采用其中一条的界面仍然欠着适配器需要的那几项容量。
/// </remarks>
public sealed record LlmDiscoveredModel
{
    /// <summary>端点接受的模型 id。</summary>
    public required string Id { get; init; }

    /// <summary>端点给了名字时的人类可读名。</summary>
    public string? Name { get; init; }

    /// <summary>披露时的请求 + 回复合计上下文上限。</summary>
    public int? ContextWindow { get; init; }

    /// <summary>披露时的最大输出 token 数。</summary>
    public int? MaxTokens { get; init; }

    /// <summary>目录或端点披露的可接受输入类型；缺省表示未知。</summary>
    public IReadOnlyList<ModelModality>? InputModalities { get; init; }
}
