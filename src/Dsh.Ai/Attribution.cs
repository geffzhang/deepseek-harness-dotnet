namespace Dsh.Ai;

using System.Reflection;

/// <summary>provider 请求携带的静态公开应用身份（上游 <c>attribution.ts</c>）。</summary>
/// <param name="Product"><c>User-Agent</c> 产品标识（小写、连字符）。</param>
/// <param name="Version">产品版本；来自程序集元数据，绝不手抄。</param>
/// <param name="Url">仓库主页，作为 <c>User-Agent</c> 的注释部分。</param>
/// <remarks>
/// <para>
/// <b>这里每一个字段都是"公开的产品事实"，可以出现在每个请求上。</b>
/// 秘密、本地路径、会话 id、提示词文本、任何按用户区分的标识都不许进来，
/// 也不许有任何按请求变化的值——一旦某个字段随请求变，它就成了一个指纹。
/// </para>
/// <para>
/// <b>为什么不允许"完全关掉归属"：</b> 上游的默认值不可抑制（省略参数就回落到它），
/// 只有"换成自己的"这一条路。理由是 provider 侧需要能区分流量来源，
/// 而"关掉"会让一段流量变得无法归因。
/// </para>
/// </remarks>
public sealed record AppIdentity(string Product, string Version, string Url);

/// <summary>归属头的构造。</summary>
public static class AppIdentities
{
    /// <summary>harness 自己的身份：每个适配器默认发送的那个。</summary>
    /// <remarks>
    /// <b>版本号的来源在上游是 <c>package.json</c>，在本仓是程序集元数据。</b>
    /// 两者都满足"绝不手抄"这条要求，但**取值必然不同**——本仓不是那个 npm 包，
    /// 没有与它同步的版本号。这是一条已接受的偏差（<c>C070</c>）：
    /// 它影响的是出站身份而不是任何可观察行为，而伪造上游版本号更糟。
    /// 需要白标身份的部署传自己的 <see cref="AppIdentity"/> 即可。
    /// </remarks>
    public static AppIdentity Default { get; } = new(
        "deepseek-harness",
        ResolveVersion(),
        "https://github.com/deepseek-ai/deepseek-harness");

    /// <summary>标准的 <c>User-Agent</c> 值：<c>product/version (+url)</c>。</summary>
    /// <param name="identity">要渲染的身份；省略用 <see cref="Default"/>。</param>
    /// <returns>可直接发送的头值。</returns>
    /// <remarks>
    /// 括号里的 <c>+url</c> 注释是自我标识的惯例写法（RFC 9110 §10.1.5 的
    /// product + comment 语法）。<b>三段之间的字符一个都不能省</b>：
    /// 少了加号，这段注释就不再被解析成"补充信息"。
    /// </remarks>
    public static string UserAgent(AppIdentity? identity = null)
    {
        var value = identity ?? Default;
        return $"{value.Product}/{value.Version} (+{value.Url})";
    }

    /// <summary>构造适配器在**每个** provider 请求上都必须带的归属头。</summary>
    /// <param name="identity">要发送的身份；省略用 <see cref="Default"/>（省略无法抑制归属）。</param>
    /// <returns>要合并进 provider 请求的头（目前只有 <c>user-agent</c>）。</returns>
    /// <remarks>
    /// 头名用小写：HTTP 字段名在线上大小写不敏感，但约定统一用小写，
    /// 免得"两个地方一个写 <c>User-Agent</c> 一个写 <c>user-agent</c>"在字典比较里分叉。
    /// </remarks>
    public static IReadOnlyDictionary<string, string> AttributionHeaders(AppIdentity? identity = null) =>
        new Dictionary<string, string>(StringComparer.Ordinal) { ["user-agent"] = UserAgent(identity) };

    /// <summary>从程序集元数据解析版本号。</summary>
    /// <returns>不含构建元数据后缀的版本字符串。</returns>
    /// <remarks>
    /// <b>剥掉 <c>+</c> 之后的部分。</b> 可复现构建会把 git 提交号拼进
    /// <c>InformationalVersion</c>（形如 <c>1.2.3+abc1234</c>），而
    /// <c>User-Agent</c> 里塞一个提交号既无用又让缓存键变多。
    /// 上游对应的是 <c>package.json</c> 里的语义化版本，本来就没有这一段。
    /// </remarks>
    private static string ResolveVersion()
    {
        var assembly = Assembly.GetEntryAssembly() ?? typeof(AppIdentities).Assembly;
        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion;
        if (!string.IsNullOrEmpty(informational))
        {
            var plus = informational.IndexOf('+', StringComparison.Ordinal);
            return plus < 0 ? informational : informational[..plus];
        }

        return assembly.GetName().Version?.ToString() ?? "0.0.0";
    }
}
