using System.Globalization;
using System.Text;

namespace Dsh.Tools;

/// <summary>
/// 日志感知的工具结果裁剪预算（上游 <c>compaction-tool-result-pruner/src/config.ts</c>）。
/// </summary>
/// <remarks>
/// <b>⚠️ 单位是 Unicode 码点，不是 UTF-16 码元。</b> 上游 <c>codePointLength</c> 用
/// <c>Array.from(text).length</c>；一个 emoji（代理对）算 1。用 <see cref="string.Length"/>
/// 会让含 emoji 的长输出被判成超预算、或在保留边界上把代理对切成两半。
/// </remarks>
public sealed record ToolResultPruneBudgets(
    int ThresholdChars,
    int HeadChars,
    int TailChars);

/// <summary>裁剪配置解析与校验（上游 <c>config.ts</c> 的纯逻辑半边）。</summary>
/// <remarks>
/// <b>⚠️ 输入用字典而不是强类型 record。</b> 上游 <c>resolveConfig</c> 收的是插件的 untyped
/// 配置，自己判「未知键」（<c>{ threshold: 10 }</c> 要抛）。C# 的强类型参数在编译期就没有
/// 多余字段可判，所以这里用 <see cref="IReadOnlyDictionary{TKey,TValue}"/> 作输入面，
/// 保住那条判据。
/// <para>
/// <b>形状差：<c>Object.isFrozen</c> 没有对应物。</b> 上游返回 <c>deepFreeze(structuredClone(…))</c>，
/// 既 detached 又冻结。C# 的 <see cref="ToolResultPruneBudgets"/> 是不可变 record（值语义），
/// 「改 raw 不影响 resolved」天然成立；但「运行时冻结」在 CLR 上无对应概念，不伪造一个。
/// </para>
/// </remarks>
public static class ToolResultPruneConfig
{
    /// <summary>替换掉中间那段时插入的固定标记。</summary>
    public const string PruneMarker = "\n\n[... tool result middle pruned ...]\n\n";

    /// <summary>默认预算：低摩擦的编码 agent 输出。</summary>
    public static ToolResultPruneBudgets Defaults { get; } = new(8192, 4096, 1024);

    private static readonly HashSet<string> ConfigKeys =
        ["thresholdChars", "headChars", "tailChars"];

    /// <summary>按 Unicode 码点计数（代理对算一个，孤立代理也算一个）。</summary>
    /// <param name="text">待量的文本。</param>
    /// <returns>码点数。</returns>
    public static int CodePointLength(string text)
    {
        var count = 0;
        for (var i = 0; i < text.Length; i += 1)
        {
            count += 1;
            if (text[i] is >= (char)0xd800 and <= (char)0xdbff
                && i + 1 < text.Length
                && text[i + 1] is >= (char)0xdc00 and <= (char)0xdfff)
            {
                i += 1; // 高低代理合起来是一个码点。
            }
        }

        return count;
    }

    /// <summary>解析并校验裁剪预算。</summary>
    /// <param name="config">原始插件配置；<see langword="null"/> 表示全用默认。</param>
    /// <returns>已校验的不可变预算。</returns>
    /// <exception cref="ArgumentException">未知键、非法数值、或输出预算超过阈值。</exception>
    public static ToolResultPruneBudgets Resolve(IReadOnlyDictionary<string, object?>? config = null)
    {
        if (config is not null)
        {
            foreach (var key in config.Keys)
            {
                if (!ConfigKeys.Contains(key))
                {
                    throw new ArgumentException(
                        $"ToolResultPruneConfig: unknown key \"{key}\" "
                        + "(allowed: thresholdChars, headChars, tailChars)");
                }
            }
        }

        var threshold = ReadNumber(config, "thresholdChars", Defaults.ThresholdChars);
        var head = ReadNumber(config, "headChars", Defaults.HeadChars);
        var tail = ReadNumber(config, "tailChars", Defaults.TailChars);

        // ⚠️ 判整数必须在 **double 上**做：`(int)1.5` 会静默截断成 1，
        //    让上游 `Number.isInteger(1.5)` 为 false 的那条判据假绿。
        AssertPositiveInteger("thresholdChars", threshold);
        AssertNonNegativeInteger("headChars", head);
        AssertNonNegativeInteger("tailChars", tail);

        var thresholdInt = (int)threshold;
        var headInt = (int)head;
        var tailInt = (int)tail;
        var emitted = headInt + CodePointLength(PruneMarker) + tailInt;
        if (emitted > threshold)
        {
            throw new ArgumentException(
                $"ToolResultPruneConfig: headChars + marker + tailChars ({emitted}) "
                + $"must be at most thresholdChars ({thresholdInt})");
        }

        return new ToolResultPruneBudgets(thresholdInt, headInt, tailInt);
    }

    private static double ReadNumber(IReadOnlyDictionary<string, object?>? config, string key, int fallback)
    {
        if (config is null || !config.TryGetValue(key, out var value) || value is null)
        {
            return fallback;
        }

        // 上游 `config.thresholdChars ?? DEFAULTS...` 只接受 number；JS 的 number 就是 double。
        if (value is not double number)
        {
            throw new ArgumentException($"ToolResultPruneConfig: {key} must be a number");
        }

        // 非有限数原样返回，让断言给出上游那条逐字文案（而不是在这里另造一条）。
        return number;
    }

    private static void AssertPositiveInteger(string name, double value)
    {
        if (!double.IsFinite(value) || value != Math.Floor(value) || value <= 0)
        {
            throw new ArgumentException(
                $"ToolResultPruneConfig: {name} ({value}) must be a positive integer");
        }
    }

    private static void AssertNonNegativeInteger(string name, double value)
    {
        if (!double.IsFinite(value) || value != Math.Floor(value) || value < 0)
        {
            throw new ArgumentException(
                $"ToolResultPruneConfig: {name} ({value}) must be a non-negative integer");
        }
    }
}
