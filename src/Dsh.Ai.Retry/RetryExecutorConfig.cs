namespace Dsh.Ai.Retry;

/// <summary>重试执行器自己的配置校验（上游 <c>llm-retry/src/index.ts</c> 的 <c>validateConfig</c>）。</summary>
/// <remarks>
/// <para>
/// <b>这个执行器没有配置，而"没有配置"这件事必须被守卫。</b> 上游三条判据：
/// 没有键就返回；第一个键是 <c>retryPolicy</c> 就报"它属于每个 provider 的配置"；
/// 其余第一个键报"未知键"。两条错误消息都带 <c>llm-retry: </c> 前缀，
/// 而那正是用户在配置文件里看到的全部信息——所以**措辞是契约**。
/// </para>
/// <para>
/// <b>只看第一个键是刻意的。</b> 配置写错通常是"把本该在 provider 下的
/// <c>retryPolicy</c> 写到了执行器这一层"，于是用户看到的应该是"它属于 provider"
/// 而不是"未知键 retryPolicy"。一次报一个也符合配置校验的一般做法：
/// 修好一个再看下一个。
/// </para>
/// <para>
/// <b>顺序依赖枚举顺序。</b> 本仓的配置容器是 <see cref="Dictionary{TKey,TValue}"/>，
/// 无删除时枚举顺序等于插入顺序，与 JS 对象对非整数键的行为一致
/// （整数形状的键会被 JS 提前，但本执行器的合法键集是空集，这条差异不可达）。
/// </para>
/// </remarks>
public static class RetryExecutorConfig
{
    /// <summary>校验执行器配置的键集合。</summary>
    /// <param name="keys">配置里出现的键，按它们在文件里的顺序。</param>
    /// <exception cref="ArgumentNullException"><paramref name="keys"/> 为 <see langword="null"/>。</exception>
    /// <exception cref="InvalidOperationException">出现任何键。</exception>
    public static void Validate(IEnumerable<string> keys)
    {
        ArgumentNullException.ThrowIfNull(keys);

        foreach (var key in keys)
        {
            if (key == "retryPolicy")
            {
                throw new InvalidOperationException(
                    "llm-retry: retryPolicy belongs under each provider configuration");
            }

            throw new InvalidOperationException("llm-retry: unknown key \"" + key + "\"");
        }
    }
}
