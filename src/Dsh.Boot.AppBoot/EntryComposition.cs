namespace Dsh.Boot.AppBoot;

using Dsh.Config;
using Dsh.Loader;

/// <summary>
/// 把若干补丁层合成到一棵**空**树上（上游 <c>profile.ts</c> 的 <c>composeEntries</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>这是 flag 派生与 <c>--dump-config</c> 看世界的方式。</b> 上游注释写明：走的是与 boot
/// 的 include 完全同一个 <c>applyEntryPatches</c> 调用（一次拍平，不逐层叠加），于是
/// "补丁可见性"的那些边角行为（后一层打不到前一层用普通 <c>config</c> 覆盖换来的子行）
/// 在两边完全一致。
/// </para>
/// <para>
/// <b>默认告警汇是"什么都不做"。</b> 上游：`warn: (message: string) => void = () => {}`，
/// 因为真正启动时 boot 会把这些告警再报一遍——派生阶段重复打印会让同一条告警出现两次。
/// </para>
/// </remarks>
public static class EntryComposition
{
    /// <summary>把补丁层按应用顺序合成成一棵空树。</summary>
    /// <param name="layers">补丁列表，按应用顺序（后一层覆盖前一层）。</param>
    /// <param name="warn">被跳过的补丁的去处；为空时不报告。</param>
    /// <returns>合成出来的配置行。</returns>
    public static IReadOnlyList<EntryOptions> Compose(
        IReadOnlyList<IReadOnlyList<PatchOptions>> layers,
        Action<string>? warn = null)
    {
        ArgumentNullException.ThrowIfNull(layers);

        var flattened = new List<PatchOptions>();
        foreach (var layer in layers)
        {
            ArgumentNullException.ThrowIfNull(layer);
            flattened.AddRange(layer);
        }

        // `applyEntryPatches([], structuredClone(layers.flat()), handler)`：
        // `structuredClone` 在上游是为了防"补丁对象被就地改"——本仓 `EntryPatcher.Apply`
        // 从不写补丁、插入时还复制一份，那一步在这里没有对应物（不是省略，是不需要）。
        return EntryPatcher.Apply(
            [],
            flattened,
            warn is null ? null : warning => warn(warning.ToString()));
    }
}
