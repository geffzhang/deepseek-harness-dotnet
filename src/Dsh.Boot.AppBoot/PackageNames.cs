namespace Dsh.Boot.AppBoot;

/// <summary>
/// 把一个模块名读成"包名"（上游 <c>profile-resolution/resolver.ts</c> 的 <c>barePackageName</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>它只回答"这个名字的开头是不是一个包名"，不解析任何东西。</b> 用处是
/// "先看看这是不是一个能去 <c>node_modules</c> 里找的裸包名"——
/// <c>@scope/pkg/sub/path</c> 的包名是 <c>@scope/pkg</c>，<c>lodash/fp</c> 的是 <c>lodash</c>，
/// 而 <c>./x.mjs</c>、<c>/abs/x.mjs</c>、<c>#alias</c>、<c>node:fs</c> 都不是包名。
/// </para>
/// <para>
/// <b>上游还有一条 <c>isBuiltin(request)</c>，本仓没有照抄（<c>C199</c>）。</b>
/// 那条挡的是 Node 的内建模块（<c>fs</c>、<c>path</c>、<c>url</c>……）：
/// 它们不是"装出来的包"，所以不去 <c>node_modules</c> 里找。本仓没有内建模块表——
/// C# 里一个叫 <c>fs</c> 的插件是**真的插件**，把它当内建跳过等于让那个插件永远拿不到兼容性判定。
/// 代价是：若有人在配置里写一个字面量 <c>fs</c> 而不装任何东西，本仓会去
/// <c>node_modules/fs/package.json</c> 找一圈；找不到就是"没有清单可判"，与上游同样放行。
/// </para>
/// </remarks>
public static class PackageNames
{
    /// <summary>取一个模块名里的包名部分。</summary>
    /// <param name="request">模块名（可以是子路径）。</param>
    /// <returns>包名；这个请求不是裸包名时为 <see langword="null"/>。</returns>
    public static string? BarePackageName(string? request)
    {
        if (string.IsNullOrEmpty(request))
        {
            return null;
        }

        // 相对 / 绝对 / 包内别名 / 带协议的说明符都不是包名。
        // `request.includes(':')` 一条同时挡住了 `node:fs`、`file:///…` 与 Windows 的 `C:\…`。
        if (request[0] is '.' or '/' or '\\' or '#' || request.Contains(':', StringComparison.Ordinal))
        {
            return null;
        }

        var first = request.IndexOf('/', StringComparison.Ordinal);
        if (request[0] != '@')
        {
            return first < 0 ? request : request[..first];
        }

        // scoped：`@scope` 后面没有斜杠就不成包名。
        if (first < 0)
        {
            return null;
        }

        var second = request.IndexOf('/', first + 1);
        return second < 0 ? request : request[..second];
    }
}
