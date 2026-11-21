using System.Text.RegularExpressions;

namespace Dsh.Tools;

/// <summary>
/// 前缀剥离代理部署的对外公布根 URL 解析（上游 <c>bundle/web-app/src/public-url.ts</c> 的
/// <c>parsePublicUrl</c>）。
/// </summary>
/// <remarks>
/// <b>⚠️ 六道判定顺序固定。</b> 控制字符 → 绝对 http(s) → 无 query/fragment → 有 host →
/// 无 userinfo → 可解析。顺序影响报哪条错误（判据钉每一条的消息片段）。
/// <para>
/// <b>⚠️ 为什么要自己切 authority 而不是交给 URL 解析器。</b> WHATWG 的 <c>URL</c> 会接受
/// <c>https://user@example.com/</c>（带凭据）和 <c>https:///ui</c>（空 authority 被当成
/// host-less）。这些是**公布根 URL 的陷阱**——一个带凭据的对外地址会把密码印在页面上。
/// 所以前五道判定直接读原始串，不依赖解析器的宽容。
/// </para>
/// <para>
/// <b>形状差：<c>URL.parse</c> 的 null → <see cref="Uri"/> 的异常。</b> TS 的
/// <c>URL.parse('https://[broken/')</c> 返回 <see langword="null"/>，C# 的
/// <c>new Uri(...)</c> 抛 <see cref="UriFormatException"/> ⇒ 这里用
/// <see cref="Uri.TryCreate(string, UriKind, out Uri)"/> 的 bool 返回表达"不可解析"。
/// 另：判据钉的是 <c>href</c>，C# 等价物是 <see cref="Uri.AbsoluteUri"/>——对 host 小写、
/// 端口保留、路径大小写保留这些行为两者一致（判据 5 组接受值已覆盖）。
/// </para>
/// </remarks>
public static class PublicUrl
{
    /// <summary>ASCII 空白或控制字符。</summary>
    private static readonly Regex AsciiSpaceOrControl = new(@"[\u0000-\u0020\u007f]", RegexOptions.CultureInvariant);

    /// <summary>以 http:// 或 https:// 开头（大小写无关）。</summary>
    private static readonly Regex AbsoluteHttpScheme = new(@"^https?://", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>解析对外公布的公共 HTTP(S) 根；拒绝 WHATWG URL 会自己接受的陷阱。</summary>
    /// <param name="value">对外公布的公共 HTTP(S) 根。</param>
    /// <param name="label">拒绝消息里带的字段名或 CLI 标志名。</param>
    /// <returns>pathname 以 <c>/</c> 结尾的已解析 URL。</returns>
    /// <exception cref="ArgumentException">不是可用的对外根；消息会说明原因。</exception>
    public static Uri Parse(string value, string label = "publicUrl")
    {
        if (AsciiSpaceOrControl.IsMatch(value))
        {
            throw new ArgumentException(
                $"{label} must not contain ASCII whitespace or control characters", nameof(value));
        }

        if (!AbsoluteHttpScheme.IsMatch(value))
        {
            throw new ArgumentException(
                $"{label} must be an absolute http or https URL of the form http(s)://host[/prefix]",
                nameof(value));
        }

        if (value.Contains('?', StringComparison.Ordinal) || value.Contains('#', StringComparison.Ordinal))
        {
            throw new ArgumentException(
                $"{label} must not include a query or fragment (? or #)", nameof(value));
        }

        // userinfo 在原始 authority 里（第一个路径斜杠之前）；空 authority 形式
        // （https://、https:///ui、http:///ui）也在这里落败。
        var afterScheme = value[(value.IndexOf("://", StringComparison.Ordinal) + 3)..];
        var authority = afterScheme.Split(['/', '\\'], 2)[0];
        if (authority.Length == 0)
        {
            throw new ArgumentException(
                $"{label} must name a host after http:// or https://", nameof(value));
        }

        if (authority.Contains('@', StringComparison.Ordinal))
        {
            throw new ArgumentException(
                $"{label} must not include credentials (a username or password before @, including an empty user)",
                nameof(value));
        }

        if (!Uri.TryCreate(value, UriKind.Absolute, out var url))
        {
            throw new ArgumentException($"{label} must be an absolute http or https URL", nameof(value));
        }

        return url.AbsolutePath.EndsWith('/') ? url : new Uri(url.AbsoluteUri + "/");
    }
}
