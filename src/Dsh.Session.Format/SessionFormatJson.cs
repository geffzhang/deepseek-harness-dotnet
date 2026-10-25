namespace Dsh.Session.Format;

using Dsh.Cosmokit;

/// <summary>落盘会话边界上的标量校验（上游 <c>json.ts</c>）。</summary>
/// <remarks>
/// <para>
/// <b>只有三条真正的判据：</b> 非负、不超过 2<sup>53</sup>-1、不是 <c>-0</c>。
/// 前两条来自 JS 的 <c>Number.isSafeInteger</c>：超过 2<sup>53</sup>-1 的整数在
/// <see cref="double"/> 里不再一一对应，写下去再读回来**是另一个数**，而 JSON 里看不出任何异常。
/// 第三条来自 <c>Object.is(value, -0)</c>：<c>-0</c> 过一趟序列化变 <c>0</c>，
/// 而 <c>-0 === 0</c> 为真，所以只有 <c>Object.is</c> 抓得住它。
/// </para>
/// <para>
/// <b>第三条在本仓不可达</b>（`C123`）：<see cref="SessionJsonNumber.Of(double)"/> 在构造期就拒了
/// <c>-0</c>，一个 <see cref="SessionJsonNumber"/> 不可能是负零。判断留着没有意义，
/// 所以这里**只判前两条**——但那条拒绝没有消失，它只是搬到了更早的地方。
/// </para>
/// <para>
/// <b>上限常量与 <c>Dsh.Session</c> 的那一份是重复的。</b> 这是刻意的：本层是叶工程，
/// 不允许为了一个常量把 <c>Dsh.Session</c>（连带 cordis）拖进来。两处都是
/// <c>9_007_199_254_740_991</c>，而它的含义由 ECMA-262 固定，不会各自漂移。
/// </para>
/// </remarks>
public static class SessionFormatJson
{
    /// <summary>JS 的 <c>Number.MAX_SAFE_INTEGER</c>。</summary>
    public const long MaxSafeInteger = 9_007_199_254_740_991;

    /// <summary>值是不是一个 JSON 对象。</summary>
    /// <param name="value">候选值。</param>
    /// <returns>是不是对象。</returns>
    public static bool IsObject(SessionJsonValue value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return value is SessionJsonObject;
    }

    /// <summary>要求一个非负安全整数。</summary>
    /// <param name="value">候选值。</param>
    /// <param name="label">诊断主语。</param>
    /// <returns>整数值。</returns>
    /// <exception cref="SessionFormatException">不是非负安全整数。</exception>
    public static long Count(SessionJsonValue? value, string label)
    {
        ArgumentNullException.ThrowIfNull(label);
        if (value is not SessionJsonNumber number
            || number.Value < 0
            || number.Value > MaxSafeInteger
            || Math.Floor(number.Value) != number.Value)
        {
            throw new SessionFormatException($"{label} must be a non-negative safe integer");
        }

        return (long)number.Value;
    }

    /// <summary>要求一个安全整数（允许负数）。</summary>
    /// <param name="value">候选值。</param>
    /// <param name="label">诊断主语。</param>
    /// <returns>整数值。</returns>
    /// <exception cref="SessionFormatException">不是安全整数。</exception>
    public static long SafeInteger(SessionJsonValue? value, string label)
    {
        ArgumentNullException.ThrowIfNull(label);
        if (value is not SessionJsonNumber number
            || Math.Abs(number.Value) > MaxSafeInteger
            || Math.Floor(number.Value) != number.Value)
        {
            throw new SessionFormatException($"{label} must be a safe integer");
        }

        return (long)number.Value;
    }

    /// <summary>要求一个非负整数格式版本。</summary>
    /// <param name="value">候选值。</param>
    /// <param name="label">诊断主语。</param>
    /// <returns>版本号。</returns>
    public static long Version(SessionJsonValue? value, string label = "Session format version") =>
        Count(value, label);

    /// <summary>只读定向分派需要的那个版本号。</summary>
    /// <param name="headerValue">不可信的物理头。</param>
    /// <returns>校验过的版本号。</returns>
    /// <exception cref="SessionFormatException">不是对象，或版本号非法。</exception>
    /// <remarks>
    /// 这是整条读取路径上**第一个**判定：先确认它是对象，再只看 <c>version</c>，
    /// 不碰任何别的东西。日志里可能有一份属于未来版本的、字段完全不同的头——
    /// 在读 <c>version</c> 之前就要求别的字段存在，会让"版本太新"这个本来能给出
    /// 明确提示的情况变成"头损坏"。
    /// </remarks>
    public static long InspectVersion(SessionJsonValue? headerValue)
    {
        if (headerValue is not SessionJsonObject @object)
        {
            throw new SessionFormatException("Session header must be a JSON object");
        }

        return Version(@object.Get("version"));
    }

    /// <summary>要求某个键存在。</summary>
    /// <param name="source">对象。</param>
    /// <param name="key">键。</param>
    /// <param name="label">诊断主语。</param>
    /// <returns>值。</returns>
    /// <exception cref="SessionFormatException">键不存在。</exception>
    public static SessionJsonValue Require(SessionJsonObject source, string key, string label)
    {
        ArgumentNullException.ThrowIfNull(source);
        return source.Require(key, label);
    }

    /// <summary>要求某个键是字符串。</summary>
    /// <param name="source">对象。</param>
    /// <param name="key">键。</param>
    /// <param name="label">诊断主语。</param>
    /// <returns>字符串。</returns>
    /// <exception cref="SessionFormatException">键不存在或不是字符串。</exception>
    public static string RequireString(SessionJsonObject source, string key, string label)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source.Get(key) is not SessionJsonString text)
        {
            throw new SessionFormatException($"{label} {key} must be a string");
        }

        return text.Value;
    }

    /// <summary>要求某个键是布尔。</summary>
    /// <param name="source">对象。</param>
    /// <param name="key">键。</param>
    /// <param name="label">诊断主语。</param>
    /// <returns>布尔。</returns>
    /// <exception cref="SessionFormatException">键不存在或不是布尔。</exception>
    public static bool RequireBoolean(SessionJsonObject source, string key, string label)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source.Get(key) is not SessionJsonBoolean boolean)
        {
            throw new SessionFormatException($"{label} {key} must be a boolean");
        }

        return boolean.Value;
    }

    /// <summary>读一个可能缺席的字符串；缺席或类型不对都算缺席。</summary>
    /// <param name="source">对象。</param>
    /// <param name="key">键。</param>
    /// <returns>三态字符串。</returns>
    /// <remarks>
    /// 上游这四个字段在类型上声明成 <c>string</c> 却没有校验，运行时可以是任何东西。
    /// 所有读取点做的都是 <c>=== undefined</c> / <c>=== 'code'</c> 这类判断，
    /// 而"不是字符串"在那些判断里与"缺席"给出同一个答案。要原值另走
    /// <see cref="SessionJsonObject.Get(string)"/>。
    /// </remarks>
    public static Optional<string> LenientString(SessionJsonObject source, string key)
    {
        ArgumentNullException.ThrowIfNull(source);
        return source.Get(key) is SessionJsonString text ? Optional<string>.Of(text.Value) : Optional<string>.Unset;
    }
}
