namespace Dsh.Cordis;

/// <summary>
/// 把拦截作用域链上的配置合并成一个对象（上游 <c>Service[symbols.resolveConfig]</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>这是"服务的配置从哪里来"的第二条路。</b> 第一条是插件自己声明 <c>inject: { svc: {...} }</c>
/// ——那份配置在 fiber 建好时就落在它的拦截映射上了；这一条是<b>服务反过来读</b>：
/// "现在这一圈依赖我的组件，对我的要求合起来是什么"。
/// </para>
/// <para>
/// <b>合并顺序是从根到叶，靠叶的赢。</b> 上游用 <c>unshift</c> 把靠叶的放在前面再合并，
/// 也就是越靠近使用者的那条越优先——否则内层组件永远改不动外层给的默认值。
/// </para>
/// <para>
/// <b>只做浅合并。</b> 上游在没有 <c>Config.merge</c> 时就是 <c>Object.assign({}, ...configs)</c>，
/// 深合并会让"我只想覆盖一个字段"变成"我把整棵子树清空"。
/// </para>
/// </remarks>
internal static class ServiceConfig
{
    /// <summary>合并某个服务名在各层拦截作用域上的配置。</summary>
    /// <param name="scope">起始作用域（通常是服务所在上下文的拦截映射）。</param>
    /// <param name="name">服务名。</param>
    /// <returns>合并后的配置；没有任何一层声明过时为空字典。</returns>
    public static IReadOnlyDictionary<string, object?> Resolve(InterceptScope scope, string name)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentException.ThrowIfNullOrEmpty(name);

        var merged = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var config in scope.ChainFor(name))
        {
            // null 条目在 JS 里是 `Object.assign({}, null)`——什么都不贡献，但**占位置**。
            // 位置已经由 ChainFor 决定，这里只需跳过它的内容。
            if (config is not IEnumerable<KeyValuePair<string, object?>> entries)
            {
                continue;
            }

            foreach (var (key, value) in entries)
            {
                merged[key] = value;
            }
        }

        return merged;
    }
}
