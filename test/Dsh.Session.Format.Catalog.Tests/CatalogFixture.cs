namespace Dsh.Session.Format.Catalog.Tests;

using System.Globalization;
using System.Text;
using Dsh.Session.Format;

/// <summary>测试夹具：极小 JSON 解析器 + 目录还原的几组入口 + <c>toEqual</c> 语义的等值。</summary>
/// <remarks>
/// <para>
/// <b>为什么带一个解析器。</b> 上游的用例把日志行写成**字面量 TS 对象**，逐字可读。
/// 用 <c>SessionJsonObject</c> 的构造器逐个拼出来，会得到一屏 <c>new KeyValuePair&lt;…&gt;</c>，
/// 而上游断言里的键序、缺省键、<c>ignorable</c> 位置全都看不见了。所以把上游的字面量
/// **原样抄成 JSON 文本**再解析——这样"我抄错了"与"实现错了"才能分开。
/// </para>
/// <para>
/// 解析器是本仓自带的极小实现（同 `Dsh.Session.Format.V3ToV4.Tests` 里的那份），
/// 只覆盖这些用例用得到的子集。它是**夹具的前置条件**：它读错了，后面每一条失败都不可信。
/// </para>
/// </remarks>
internal static class CatalogFixture
{
    /// <summary>把 <c>@名字@</c> 占位符换掉，得到一段 JSON 文本。</summary>
    /// <param name="template">模板，写成**纯字面量**的原始字符串。</param>
    /// <param name="slots">占位符取值。</param>
    /// <returns>替换后的 JSON 文本。</returns>
    /// <remarks>
    /// <para>
    /// <b>为什么不直接用内插原始字符串。</b> 有两条硬约束同时挡着：
    /// </para>
    /// <list type="number">
    /// <item><description>
    /// <c>$"""…"""</c> 里 JSON 的收尾 <c>}}</c> 会被当成插值定界符，报 CS9007
    /// （§27 记过一次，已在 `V3ToV4` 的测试里踩过）。
    /// </description></item>
    /// <item><description>
    /// 退一步改用 <c>string.Concat</c> 分片，则每一片都得是**单行**原始字符串，
    /// 而单行原始字符串的内容**不允许以引号开头或结尾**——JSON 分片恰恰两头都是引号
    /// （`""","id":…"seedLength":"""`），于是报 CS8997。这条是语言规则，不是风格问题。
    /// </description></item>
    /// </list>
    /// <para>
    /// 所以模板一律保持"无 <c>$</c>、无分片、首尾是 <c>{</c>/<c>}</c>"的完整字面量，
    /// 变量走占位符。多行原始字符串不看首尾引号规则，所以大块也用它。
    /// </para>
    /// <para>
    /// <b>占位符选 <c>@名字@</c> 而不是 <c>{名字}</c>。</b> 后者会与 JSON 的花括号混在
    /// 一起，模板里哪一对是占位符就得靠肉眼数；<c>@</c> 在 JSON 里不出现，一眼可分。
    /// </para>
    /// </remarks>
    internal static string Text(string template, params (string Key, string Value)[] slots)
    {
        var result = template;
        foreach (var (key, value) in slots)
        {
            result = result.Replace("@" + key + "@", value, StringComparison.Ordinal);
        }

        return result;
    }

    /// <summary>解析一个 JSON 值。</summary>
    /// <param name="json">JSON 文本。</param>
    /// <returns>值。</returns>
    internal static SessionJsonValue J(string json)
    {
        var parser = new Parser(json);
        var value = parser.ParseValue();
        parser.SkipWhitespace();
        if (!parser.AtEnd)
        {
            throw new FormatException($"trailing input at {parser.Position}");
        }

        return value;
    }

    /// <summary>解析一个 JSON 对象。</summary>
    /// <param name="json">JSON 文本。</param>
    /// <returns>对象。</returns>
    internal static SessionJsonObject O(string json) =>
        J(json) as SessionJsonObject ?? throw new FormatException("expected a JSON object");

    /// <summary>解析一条格式事件。</summary>
    /// <param name="json">JSON 文本。</param>
    /// <returns>事件。</returns>
    internal static SessionFormatEvent E(string json) => SessionFormatEvent.Snapshot(O(json));

    /// <summary>解析一份**物理**格式头（任何版本，裸值）。</summary>
    /// <param name="json">JSON 文本。</param>
    /// <returns>头。</returns>
    /// <remarks>
    /// <b>为什么不返回 <see cref="SessionFormatHeader"/>。</b> 那个类型是"当前格式的头"：
    /// 构造期要求 <c>isSeeded</c> 是布尔，而 v0/v1 的头只有 <c>seedLength</c>，v2 之后才有
    /// <c>isSeeded</c>。拿它当所有版本的头用，v0 输入会在夹具里就抛
    /// <c>isSeeded must be a boolean</c>——测试还没进被测代码就红了，而且红错理由。
    /// 目录的入口（<c>ReadHeader</c> / <c>CreateRestore</c>）本来就收裸值，上游也一样。
    /// </remarks>
    internal static SessionJsonObject H(string json) => O(json);

    /// <summary>解析一份**当前格式**的已校验头。</summary>
    /// <param name="json">JSON 文本。</param>
    /// <returns>头。</returns>
    /// <remarks>只有确实需要 <see cref="SessionFormatHeader"/> 的地方才用它（投影成活会话头、当前编码）。</remarks>
    internal static SessionFormatHeader CurrentH(string json) => SessionFormatHeader.Snapshot(O(json));

    /// <summary>把若干行喂给一次还原，返回产物。</summary>
    /// <param name="catalog">目录。</param>
    /// <param name="header">物理头，裸值。</param>
    /// <param name="rows">物理行，按文件顺序。</param>
    /// <param name="validation">迁移之后用哪一版校验。</param>
    /// <returns>产物。</returns>
    /// <remarks>
    /// <b>行参数收 <see cref="SessionJsonValue"/> 而不是 <see cref="SessionFormatEvent"/>。</b>
    /// 解码器本来就吃裸值（上游也是），而"往返"那几条用例要用
    /// <c>EncodeCurrentEvent</c> 的产出（<see cref="SessionJsonObject"/>）再喂回去——
    /// 收窄成事件就得在每个往返点上补一次 <c>Snapshot</c>，反而多一层与上游不对应的转换。
    /// </remarks>
    internal static SessionFormatArtifact Restore(
        ISessionFormatCatalog catalog,
        SessionJsonValue header,
        IReadOnlyList<SessionJsonValue> rows,
        SessionFormatValidation validation = SessionFormatValidation.Current)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(header);
        ArgumentNullException.ThrowIfNull(rows);

        var restore = catalog.CreateRestore(header, new SessionFormatRestoreOptions(SessionFormatRecovery.Strict, validation));
        foreach (var row in rows)
        {
            restore.DecodeRow(row);
        }

        return restore.Finish();
    }

    /// <summary><c>toEqual</c> 语义的等值：对象比键集合（不判键序），数组比长度与逐元素。</summary>
    /// <param name="actual">实际值。</param>
    /// <param name="expected">期望值。</param>
    /// <returns>是否相等。</returns>
    /// <remarks>
    /// 上游 <c>toEqual</c> **不判键序**（`C131` 的教训之一）。本仓的 <c>SessionJsonObject</c>
    /// 保序，所以拿渲染文本比会额外引入"键序"这个上游断言根本不关心的维度——
    /// 那会让实现正确、测试却红。这里显式按集合比。
    /// </remarks>
    internal static bool SameValue(SessionJsonValue? actual, SessionJsonValue? expected)
    {
        if (actual is null || expected is null)
        {
            return actual is null && expected is null;
        }

        return (actual, expected) switch
        {
            (SessionJsonObject left, SessionJsonObject right) => SameObject(left, right),
            (SessionJsonArray left, SessionJsonArray right) => SameArray(left, right),
            (SessionJsonString left, SessionJsonString right) =>
                string.Equals(left.Value, right.Value, StringComparison.Ordinal),
            (SessionJsonNumber left, SessionJsonNumber right) =>
                left.Value.Equals(right.Value)
                && double.IsNegative(left.Value) == double.IsNegative(right.Value),
            (SessionJsonBoolean left, SessionJsonBoolean right) => left.Value == right.Value,
            (SessionJsonNull, SessionJsonNull) => true,
            _ => false,
        };
    }

    /// <summary>把实际值与期望 JSON 文本按 <c>toEqual</c> 语义比。</summary>
    /// <param name="expectedJson">期望的 JSON 文本。</param>
    /// <param name="actual">实际值。</param>
    internal static void AssertSame(string expectedJson, SessionJsonValue? actual) =>
        Assert.True(
            SameValue(actual, J(expectedJson)),
            $"expected {SessionJsonText.Render(J(expectedJson))}\nactual   {(actual is null ? "<null>" : SessionJsonText.Render(actual))}");

    /// <summary>把一组事件与期望的 JSON 数组文本按 <c>toEqual</c> 语义比。</summary>
    /// <param name="expectedJson">期望的 JSON 数组文本。</param>
    /// <param name="actual">实际事件。</param>
    internal static void AssertSameEvents(string expectedJson, IReadOnlyList<SessionFormatEvent> actual)
    {
        var expected = ((SessionJsonArray)J(expectedJson)).Items;
        Assert.Equal(expected.Count, actual.Count);
        for (var index = 0; index < expected.Count; index++)
        {
            AssertSame(SessionJsonText.Render(expected[index]), actual[index]);
        }
    }

    private static bool SameObject(SessionJsonObject left, SessionJsonObject right)
    {
        if (left.Count != right.Count)
        {
            return false;
        }

        foreach (var entry in left.Entries)
        {
            if (!right.ContainsKey(entry.Key) || !SameValue(entry.Value, right.Get(entry.Key)))
            {
                return false;
            }
        }

        return true;
    }

    private static bool SameArray(SessionJsonArray left, SessionJsonArray right)
    {
        if (left.Items.Count != right.Items.Count)
        {
            return false;
        }

        for (var index = 0; index < left.Items.Count; index++)
        {
            if (!SameValue(left.Items[index], right.Items[index]))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>递归下降的极小 JSON 解析器（只覆盖用例用得到的子集）。</summary>
    private sealed class Parser(string text)
    {
        private int _index;

        internal int Position => _index;

        internal bool AtEnd => _index >= text.Length;

        internal void SkipWhitespace()
        {
            while (_index < text.Length && text[_index] is ' ' or '\t' or '\n' or '\r')
            {
                _index++;
            }
        }

        internal SessionJsonValue ParseValue()
        {
            SkipWhitespace();
            if (AtEnd)
            {
                throw new FormatException("unexpected end of input");
            }

            return text[_index] switch
            {
                '{' => ParseObject(),
                '[' => ParseArray(),
                '"' => new SessionJsonString(ParseString()),
                't' => ParseKeyword("true", SessionJsonBoolean.True),
                'f' => ParseKeyword("false", SessionJsonBoolean.False),
                'n' => ParseKeyword("null", SessionJsonNull.Instance),
                _ => ParseNumber(),
            };
        }

        private SessionJsonValue ParseKeyword(string keyword, SessionJsonValue value)
        {
            if (_index + keyword.Length > text.Length
                || string.CompareOrdinal(text, _index, keyword, 0, keyword.Length) != 0)
            {
                throw new FormatException($"expected {keyword} at {_index}");
            }

            _index += keyword.Length;
            return value;
        }

        private SessionJsonObject ParseObject()
        {
            _index++;
            var entries = new List<KeyValuePair<string, SessionJsonValue>>();
            SkipWhitespace();
            if (!AtEnd && text[_index] == '}')
            {
                _index++;
                return new SessionJsonObject(entries);
            }

            while (true)
            {
                SkipWhitespace();
                var key = ParseString();
                SkipWhitespace();
                if (AtEnd || text[_index] != ':')
                {
                    throw new FormatException($"expected ':' at {_index}");
                }

                _index++;
                entries.Add(new(key, ParseValue()));
                SkipWhitespace();
                if (AtEnd)
                {
                    throw new FormatException("unterminated object");
                }

                if (text[_index] == ',')
                {
                    _index++;
                    continue;
                }

                if (text[_index] == '}')
                {
                    _index++;
                    return new SessionJsonObject(entries);
                }

                throw new FormatException($"expected ',' or '}}' at {_index}");
            }
        }

        private SessionJsonArray ParseArray()
        {
            _index++;
            var items = new List<SessionJsonValue>();
            SkipWhitespace();
            if (!AtEnd && text[_index] == ']')
            {
                _index++;
                return new SessionJsonArray(items);
            }

            while (true)
            {
                items.Add(ParseValue());
                SkipWhitespace();
                if (AtEnd)
                {
                    throw new FormatException("unterminated array");
                }

                if (text[_index] == ',')
                {
                    _index++;
                    continue;
                }

                if (text[_index] == ']')
                {
                    _index++;
                    return new SessionJsonArray(items);
                }

                throw new FormatException($"expected ',' or ']' at {_index}");
            }
        }

        private string ParseString()
        {
            if (AtEnd || text[_index] != '"')
            {
                throw new FormatException($"expected '\"' at {_index}");
            }

            _index++;
            var buffer = new StringBuilder();
            while (true)
            {
                if (AtEnd)
                {
                    throw new FormatException("unterminated string");
                }

                var character = text[_index++];
                if (character == '"')
                {
                    return buffer.ToString();
                }

                if (character != '\\')
                {
                    buffer.Append(character);
                    continue;
                }

                var escape = text[_index++];
                switch (escape)
                {
                    case '"': buffer.Append('"'); break;
                    case '\\': buffer.Append('\\'); break;
                    case '/': buffer.Append('/'); break;
                    case 'b': buffer.Append('\b'); break;
                    case 'f': buffer.Append('\f'); break;
                    case 'n': buffer.Append('\n'); break;
                    case 'r': buffer.Append('\r'); break;
                    case 't': buffer.Append('\t'); break;
                    case 'u':
                        buffer.Append((char)ushort.Parse(
                            text.AsSpan(_index, 4),
                            NumberStyles.HexNumber,
                            CultureInfo.InvariantCulture));
                        _index += 4;
                        break;
                    default: throw new FormatException($"bad escape \\{escape}");
                }
            }
        }

        private SessionJsonNumber ParseNumber()
        {
            var start = _index;
            while (_index < text.Length && text[_index] is >= '0' and <= '9' or '-' or '+' or '.' or 'e' or 'E')
            {
                _index++;
            }

            if (start == _index)
            {
                throw new FormatException($"expected a value at {start}");
            }

            return SessionJsonNumber.Of(double.Parse(
                text.AsSpan(start, _index - start),
                NumberStyles.Float,
                CultureInfo.InvariantCulture));
        }
    }
}
