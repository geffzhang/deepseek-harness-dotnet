namespace Dsh.Tools;

/// <summary>
/// 把显式环境条目合到已经脱敏的父环境上（上游
/// <c>subprocess-local/src/spawn.ts</c> 的 <c>childEnv</c> 的合并半边）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 本片只落合并，不重做脱敏。</b> 上游 <c>childEnv()</c> 先调
/// <c>scrubbedParentEnv()</c> 再叠 <c>extra</c>。脱敏那半边本仓已由
/// <see cref="ScrubbedEnvironment"/> 落（§490），代理覆盖由
/// <c>Dsh.Http.Proxy/ChildEnvironment</c> 落。这里接收的是<strong>已经脱敏好的</strong>基准——
/// 同一件事不写第二遍，只补「显式条目怎么盖上去」这一层。
/// </para>
/// <para>
/// <b>两条平台的键语义不同。</b> POSIX 直接 spread：区分大小写，显式同名覆盖。
/// Windows 按大写归一：显式 <c>Path</c> 要盖掉继承的 <c>PATH</c>，且<strong>保留显式的拼写</strong>
/// （不是写回 <c>PATH</c>）——上游判据逐位检查结果是 <c>['Path']</c> 而不是 <c>['PATH']</c>。
/// Windows 环境名不区分大小写，若按区分大小写合并，一个显式 <c>Path</c> 会让继承的 <c>PATH</c>
/// 继续活着，子进程读到的到底是哪一个全看解析器心情。
/// </para>
/// <para>
/// <b><see langword="null"/> 是墓碑，不是空串。</b> 上游 <c>undefined</c> 表示一个显式删除：
/// 它<strong>替换</strong>继承的同名条目（Windows 上含大小写变体）的值为 <c>undefined</c>，
/// 由下游 spawn 消费 env 时跳过。本仓用 <see langword="null"/> 承载同一个三态
/// （缺席／字符串／墓碑）：空串是「设成空」，墓碑是「这一项的值不存在」。合并层<strong>保留</strong>
/// 墓碑键，不在这里偷偷删掉——删了会让下游无法区分「显式设成空串」与「墓碑」。
/// </para>
/// </remarks>
public static class ChildEnvironmentMerge
{
    /// <summary>Windows 的平台标记（上游 <c>process.platform === 'win32'</c>）。</summary>
    public const string WindowsPlatform = "win32";

    /// <summary>
    /// 把显式条目合到已脱敏的基准上。
    /// </summary>
    /// <param name="scrubbed">已经脱敏的父环境（只读，不修改）。</param>
    /// <param name="extra">显式条目；<see langword="null"/> 值表示墓碑（移除）。可为 <see langword="null"/>。</param>
    /// <param name="platform">平台标记；只有 <see cref="WindowsPlatform"/> 走大小写不敏感合并。</param>
    /// <returns>合并后的环境；调用方拥有它。</returns>
    public static Dictionary<string, string?> Merge(
        IReadOnlyDictionary<string, string?> scrubbed,
        IReadOnlyDictionary<string, string?>? extra,
        string platform)
    {
        ArgumentNullException.ThrowIfNull(scrubbed);
        ArgumentNullException.ThrowIfNull(platform);

        // POSIX：直接 spread，区分大小写，显式同名覆盖，墓碑置成 null。
        var result = new Dictionary<string, string?>(scrubbed, StringComparer.Ordinal);
        if (platform != WindowsPlatform)
        {
            if (extra is not null)
            {
                foreach (var (key, value) in extra)
                {
                    result[key] = value;
                }
            }

            return result;
        }

        // Windows：显式条目先按大写归一**移除**继承变体，再以显式键的拼写插入。
        // ⚠️ 不能用 OrdinalIgnoreCase 字典直接覆盖：.NET 字典覆盖值时保留**首次插入的键拼写**，
        //    而上游 `entries.filter(...).push([key, value])` + `Object.fromEntries` 是
        //    **新键拼写胜出**（判据逐位钉 `['Path']` 而不是 `['PATH']`）。
        //    这是真实语义差，不是实现细节。
        var ordered = new List<KeyValuePair<string, string?>>();
        foreach (var (key, value) in scrubbed)
        {
            ordered.Add(new(key, value));
        }

        if (extra is not null)
        {
            foreach (var (key, value) in extra)
            {
                var normalized = key.ToUpperInvariant();
                ordered.RemoveAll(pair => string.Equals(
                    pair.Key.ToUpperInvariant(), normalized, StringComparison.Ordinal));
                ordered.Add(new(key, value));
            }
        }

        // 墓碑保留成 null 值（上游 Object.fromEntries 里 [key, undefined] 仍然有这个 key）。
        // 真正的「不传给子进程」是下游 spawn 消费 env 时跳过 null/undefined 的职责，
        // 不是在合并层偷偷删掉——删了会让「显式设成空串」与「墓碑」在枚举时无法区分。
        var merged = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var (key, value) in ordered)
        {
            // 基准里若本身有两个大小写变体，Windows 语义下只留最后一个（与 Object.fromEntries 一致）。
            foreach (var existing in merged.Keys.Where(k =>
                         string.Equals(k.ToUpperInvariant(), key.ToUpperInvariant(), StringComparison.Ordinal)).ToList())
            {
                merged.Remove(existing);
            }

            merged[key] = value;
        }

        return merged;
    }
}
