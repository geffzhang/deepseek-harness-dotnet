namespace Dsh.Session.Format.V3ToV4;

using Dsh.Session.Format;

/// <summary>这一条边共用的几个判定：JS 的 <c>===</c>、JS 的相等论、以及对象/数组/序号读取。</summary>
/// <remarks>
/// <para>
/// <b><see cref="SameValue"/> 与 <see cref="DeepSame"/> 是两件事，不能合并。</b>
/// 上游在同一份 <c>relationships.ts</c> 里两种都用：<c>existing.data[key] !== data[key]</c>
/// 是 <c>===</c>（对象按引用），而 <c>isDeepStrictEqual(...)</c> 是按内容。
/// 把它们都写成"按内容"，会让"PTC 结算换了另一份参数对象但内容一样"从拒绝变成接受——
/// 而那条规则的上游意图正是"结算必须与开始那一份是同一份数据"。
/// </para>
/// <para>
/// <b>缺席与 <c>null</c> 是两回事。</b> <see cref="SessionJsonObject.Get(string)"/> 用
/// <see langword="null"/> 表示"键不存在"，用 <see cref="SessionJsonNull"/> 表示"值是 JSON null"。
/// 上游的 <c>undefined !== null</c> 为真，所以两者在 <c>===</c> 下**不相等**；
/// 这里照办。
/// </para>
/// </remarks>
internal static class V4Js
{
    /// <summary>JS 的 <c>a === b</c>（对象与数组按引用）。</summary>
    /// <param name="left">左值；<see langword="null"/> 表示缺席。</param>
    /// <param name="right">右值；<see langword="null"/> 表示缺席。</param>
    /// <returns>是不是同一样东西。</returns>
    public static bool SameValue(SessionJsonValue? left, SessionJsonValue? right) => (left, right) switch
    {
        (null, null) => true,
        (null, _) or (_, null) => false,
        (SessionJsonNull, SessionJsonNull) => true,
        (SessionJsonBoolean a, SessionJsonBoolean b) => a.Value == b.Value,
        (SessionJsonNumber a, SessionJsonNumber b) => a.Value == b.Value,
        (SessionJsonString a, SessionJsonString b) => string.Equals(a.Value, b.Value, StringComparison.Ordinal),
        _ => ReferenceEquals(left, right),
    };

    /// <summary>JS 的 <c>isDeepStrictEqual(a, b)</c>。</summary>
    /// <param name="left">左值；<see langword="null"/> 表示缺席。</param>
    /// <param name="right">右值；<see langword="null"/> 表示缺席。</param>
    /// <returns>内容是否相同。</returns>
    public static bool DeepSame(SessionJsonValue? left, SessionJsonValue? right) =>
        left is null ? right is null : right is not null && left.DeepEquals(right);

    /// <summary>值是不是一个 JSON 对象。</summary>
    /// <param name="value">候选值；<see langword="null"/> 表示缺席。</param>
    /// <returns>是不是对象。</returns>
    public static bool IsObject(SessionJsonValue? value) => value is SessionJsonObject;

    /// <summary>要求一个对象。</summary>
    /// <param name="value">候选值；<see langword="null"/> 表示缺席。</param>
    /// <param name="subject">诊断主语。</param>
    /// <returns>对象。</returns>
    /// <exception cref="SessionFormatException">不是对象。</exception>
    public static SessionJsonObject Record(SessionJsonValue? value, string subject) =>
        value as SessionJsonObject
        ?? throw new SessionFormatException($"{subject} requires an object");

    /// <summary>要求一个非空字符串。</summary>
    /// <param name="value">候选值。</param>
    /// <param name="subject">诊断主语。</param>
    /// <returns>字符串。</returns>
    /// <exception cref="SessionFormatException">不是非空字符串。</exception>
    public static string Text(SessionJsonValue? value, string subject) =>
        value is SessionJsonString text && text.Value.Length != 0
            ? text.Value
            : throw new SessionFormatException($"{subject} requires a nonempty string");

    /// <summary>要求一个数组。</summary>
    /// <param name="value">候选值。</param>
    /// <param name="subject">诊断主语。</param>
    /// <returns>数组。</returns>
    /// <exception cref="SessionFormatException">不是数组。</exception>
    public static SessionJsonArray Array(SessionJsonValue? value, string subject) =>
        value as SessionJsonArray
        ?? throw new SessionFormatException($"{subject} requires an array");

    /// <summary>要求一个不早于当前位置的引用序号。</summary>
    /// <param name="value">候选值。</param>
    /// <param name="seq">当前事件序号。</param>
    /// <param name="subject">诊断主语。</param>
    /// <returns>序号。</returns>
    /// <exception cref="SessionFormatException">不是序号，或不指向更早的事件。</exception>
    public static long Earlier(SessionJsonValue? value, long seq, string subject)
    {
        var coordinate = SessionFormatJson.Count(value, subject);
        if (coordinate >= seq)
        {
            throw new SessionFormatException($"{subject} must name an earlier event");
        }

        return coordinate;
    }

    /// <summary>键是不是这个对象自己的成员。</summary>
    /// <param name="source">对象。</param>
    /// <param name="key">键。</param>
    /// <returns>有没有。</returns>
    public static bool HasOwn(SessionJsonObject? source, string key) => source?.ContainsKey(key) == true;
}
