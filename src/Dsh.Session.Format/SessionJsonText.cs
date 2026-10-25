namespace Dsh.Session.Format;

using System.Globalization;
using System.Text;
using Dsh.Cosmokit;

/// <summary>JSON 文本与 <see cref="SessionJsonValue"/> 之间的双向转换（上游直接用的 <c>JSON.parse</c> / <c>JSON.stringify</c>）。</summary>
/// <remarks>
/// <para>
/// <b>它不再是"调试串"。</b> 落盘那份字节的**形状**由持久化包决定（行分隔、编码、压缩、
/// 世代文件名），但**每一行内部**的字节就是 <see cref="Render"/> 的输出：
/// 上游 JSONL 后端写的是 <c>JSON.stringify(encodeCurrentEvent(event))</c>，读的是
/// <c>JSON.parse(line)</c>。所以这个类是两个方向各自的**唯一**实现，判据是"逐字节"（判据 ⑧）。
/// </para>
/// <para>
/// <b>转义规则照 <c>JSON.stringify</c> 抄：</b> 只转 <c>"</c>、<c>\</c>、五个具名控制字符、
/// 其余 U+0000–U+001F 走 <c>\u00xx</c>（**小写**十六进制），非 ASCII **原样保留**，
/// 以及**孤立代理项**走 <c>\udxxx</c>（ES2019 的 well-formed stringify）。
/// .NET 的 <see cref="System.Text.Json.JsonEncodedText"/> 默认把非 ASCII 与 <c>&lt;</c>
/// 一起转义，产出的字节与 JS 不同——在"字节即契约"的地方那是行为差异。
/// </para>
/// <para>
/// <b>空白集合只有四个字符。</b> <c>JSON.parse</c> 用的是 JSON 文法里的
/// <c>JsonWhiteSpace</c>（U+0009 / U+000A / U+000D / U+0020），**不是** ES 的
/// <c>WhiteSpace</c>：<c>\u00a0</c>、<c>\ufeff</c>、<c>\u2028</c>、<c>\u3000</c>、
/// <c>\u000b</c>、<c>\u000c</c> 开头的文本一律 <c>SyntaxError</c>（实测 Node 22）。
/// 这与 <c>Dsh.Ai</c> 里的 <c>JsText</c>（JS 空白：含 U+FEFF、不含 U+000B）是
/// **两份不同的集合**，不能互相替换——照抄那一份会让"<c>\ufeff</c> 开头的日志"从
/// "读不了"变成"读得下去"。
/// </para>
/// <para>
/// <b>两个方向都是迭代的。</b> 上游 <c>JSON.parse</c> 在 V8 里同样是迭代的（可以解析
/// 上万层的嵌套），而 <c>JSON.stringify</c> 是递归的（超深会抛可捕获的 <c>RangeError</c>）。
/// 本仓两边都用显式栈：递归写法遇到一份恶意/损坏的深嵌套日志不是抛异常，而是
/// **栈溢出直接杀进程**——在"读一份坏日志"这条路径上，能抛的失败才是可恢复的失败。
/// </para>
/// </remarks>
public static class SessionJsonText
{
    /// <summary>把一份 UTF-8 文本解析成值模型（<c>JSON.parse</c>）。</summary>
    /// <param name="utf8">原始字节。</param>
    /// <returns>值。</returns>
    /// <remarks>
    /// <b>非法 UTF-8 按 U+FFFD 替换，不抛。</b> 上游那一步是
    /// <c>buffer.toString('utf8')</c>，它对坏字节的处理就是替换；真正的判据在后面
    /// （解析失败 / 结构不合）。这里跟着替换，才能让"坏字节"与"坏 JSON"落到同一条诊断上。
    /// </remarks>
    public static SessionJsonValue Parse(ReadOnlySpan<byte> utf8) => Parse(Encoding.UTF8.GetString(utf8));

    /// <summary>把一份文本解析成值模型（<c>JSON.parse</c>）。</summary>
    /// <param name="text">文本。</param>
    /// <returns>值。</returns>
    /// <exception cref="SessionFormatException">
    /// 文本不是单个合法 JSON 值，或其中的数字过不了值模型的无损判据（非有限、<c>-0</c>）。
    /// </exception>
    public static SessionJsonValue Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var reader = new Reader(text);
        reader.SkipWhitespace();
        if (reader.AtEnd)
        {
            throw reader.Fail("unexpected end of JSON text");
        }

        var value = reader.ReadDocument();
        reader.SkipWhitespace();
        if (!reader.AtEnd)
        {
            throw reader.Fail("unexpected trailing characters");
        }

        return value;
    }

    /// <summary>把值模型渲染成紧凑 JSON 文本（<c>JSON.stringify</c>）。</summary>
    /// <param name="value">值。</param>
    /// <returns>紧凑 JSON。</returns>
    public static string Render(SessionJsonValue value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var builder = new StringBuilder(64);
        Render(builder, value);
        return builder.ToString();
    }

    /// <summary>一次渲染步骤：要么是一个待展开的值（可带前缀），要么是一段字面文本。</summary>
    /// <param name="Value">待展开的值。</param>
    /// <param name="Prefix">展开之前要先写的文本（<c>,</c> 与 <c>"key":</c>）。</param>
    /// <param name="Literal">不需要展开、直接写的文本。</param>
    /// <remarks>
    /// 显式栈的代价是"标点得当成步骤推回去"。好处是深度不再受调用栈限制，
    /// 而深度在这里是**输入**（日志里的一行可能是任意深的嵌套）。
    /// </remarks>
    private readonly record struct Step(SessionJsonValue? Value, string Prefix, string? Literal);

    private static void Render(StringBuilder builder, SessionJsonValue root)
    {
        var pending = new Stack<Step>();
        pending.Push(new Step(root, string.Empty, null));

        while (pending.Count > 0)
        {
            var step = pending.Pop();
            if (step.Literal is { } literal)
            {
                builder.Append(literal);
                continue;
            }

            builder.Append(step.Prefix);
            var value = step.Value!;
            switch (value)
            {
                case SessionJsonNull:
                    builder.Append("null");
                    break;
                case SessionJsonBoolean boolean:
                    builder.Append(boolean.Value ? "true" : "false");
                    break;
                case SessionJsonNumber number:
                    builder.Append(JsNumbers.Format(number.Value));
                    break;
                case SessionJsonString text:
                    AppendQuoted(builder, text.Value);
                    break;
                case SessionJsonArray array:
                {
                    builder.Append('[');
                    pending.Push(new Step(null, string.Empty, "]"));
                    for (var index = array.Items.Count - 1; index >= 0; index--)
                    {
                        pending.Push(new Step(array.Items[index], index > 0 ? "," : string.Empty, null));
                    }

                    break;
                }

                case SessionJsonObject @object:
                {
                    builder.Append('{');
                    pending.Push(new Step(null, string.Empty, "}"));
                    for (var index = @object.Entries.Count - 1; index >= 0; index--)
                    {
                        var (key, item) = @object.Entries[index];
                        var prefix = new StringBuilder(key.Length + 4);
                        if (index > 0)
                        {
                            prefix.Append(',');
                        }

                        AppendQuoted(prefix, key);
                        prefix.Append(':');
                        pending.Push(new Step(item, prefix.ToString(), null));
                    }

                    break;
                }

                default:
                    throw new SessionFormatException($"unknown Session JSON value {value.GetType().Name}");
            }
        }
    }

    private static void AppendQuoted(StringBuilder builder, string value)
    {
        builder.Append('"');
        for (var index = 0; index < value.Length; index++)
        {
            var character = value[index];
            switch (character)
            {
                case '"':
                    builder.Append("\\\"");
                    continue;
                case '\\':
                    builder.Append("\\\\");
                    continue;
                case '\b':
                    builder.Append("\\b");
                    continue;
                case '\f':
                    builder.Append("\\f");
                    continue;
                case '\n':
                    builder.Append("\\n");
                    continue;
                case '\r':
                    builder.Append("\\r");
                    continue;
                case '\t':
                    builder.Append("\\t");
                    continue;
                default:
                    break;
            }

            if (character < ' ')
            {
                AppendUnicodeEscape(builder, character);
                continue;
            }

            if (char.IsHighSurrogate(character)
                && index + 1 < value.Length
                && char.IsLowSurrogate(value[index + 1]))
            {
                builder.Append(character).Append(value[index + 1]);
                index++;
                continue;
            }

            if (char.IsSurrogate(character))
            {
                AppendUnicodeEscape(builder, character);
                continue;
            }

            builder.Append(character);
        }

        builder.Append('"');
    }

    private static void AppendUnicodeEscape(StringBuilder builder, char character) =>
        builder.Append("\\u").Append(((int)character).ToString("x4", CultureInfo.InvariantCulture));

    /// <summary>一层的解析状态（对象收成员、数组收元素）。</summary>
    /// <param name="isObject">是对象。</param>
    private sealed class Frame(bool isObject)
    {
        internal bool IsObject { get; } = isObject;

        internal List<KeyValuePair<string, SessionJsonValue>> Entries { get; } = [];

        internal List<SessionJsonValue> Items { get; } = [];

        internal string Key { get; set; } = string.Empty;

        internal SessionJsonValue Finish() => IsObject
            ? new SessionJsonObject(Entries)
            : new SessionJsonArray(Items);
    }

    /// <summary>JSON 文本的读游标。</summary>
    /// <param name="text">被解析的文本。</param>
    private sealed class Reader(string text)
    {
        private readonly string _text = text;
        private int _position;

        internal bool AtEnd => _position >= _text.Length;

        private char Current => _text[_position];

        internal SessionFormatException Fail(string detail) =>
            new($"Session JSON text is not parsable: {detail} at offset {_position}");

        internal void SkipWhitespace()
        {
            while (!AtEnd && Current is ' ' or '\t' or '\n' or '\r')
            {
                _position++;
            }
        }

        /// <summary>解析一个完整的 JSON 值（顶层入口）。</summary>
        /// <returns>值。</returns>
        internal SessionJsonValue ReadDocument()
        {
            var frames = new Stack<Frame>();
            SessionJsonValue? completed = null;

            while (true)
            {
                if (completed is not null)
                {
                    if (frames.Count == 0)
                    {
                        return completed;
                    }

                    var parent = frames.Peek();
                    if (parent.IsObject)
                    {
                        parent.Entries.Add(new KeyValuePair<string, SessionJsonValue>(parent.Key, completed));
                    }
                    else
                    {
                        parent.Items.Add(completed);
                    }

                    completed = null;
                    SkipWhitespace();
                    if (AtEnd)
                    {
                        throw Fail("unexpected end of JSON text");
                    }

                    if (Current == ',')
                    {
                        _position++;
                        if (parent.IsObject)
                        {
                            ReadMemberName(parent);
                        }

                        continue;
                    }

                    if (Current == (parent.IsObject ? '}' : ']'))
                    {
                        _position++;
                        frames.Pop();
                        completed = parent.Finish();
                        continue;
                    }

                    throw Fail(parent.IsObject ? "expected ',' or '}'" : "expected ',' or ']'");
                }

                SkipWhitespace();
                if (AtEnd)
                {
                    throw Fail("unexpected end of JSON text");
                }

                switch (Current)
                {
                    case '{':
                    {
                        _position++;
                        var frame = new Frame(isObject: true);
                        frames.Push(frame);
                        SkipWhitespace();
                        if (!AtEnd && Current == '}')
                        {
                            _position++;
                            frames.Pop();
                            completed = frame.Finish();
                            break;
                        }

                        ReadMemberName(frame);
                        break;
                    }

                    case '[':
                    {
                        _position++;
                        var frame = new Frame(isObject: false);
                        frames.Push(frame);
                        SkipWhitespace();
                        if (!AtEnd && Current == ']')
                        {
                            _position++;
                            frames.Pop();
                            completed = frame.Finish();
                        }

                        break;
                    }

                    case '"':
                        completed = new SessionJsonString(ReadString());
                        break;
                    case 't':
                        Expect("true");
                        completed = SessionJsonBoolean.True;
                        break;
                    case 'f':
                        Expect("false");
                        completed = SessionJsonBoolean.False;
                        break;
                    case 'n':
                        Expect("null");
                        completed = SessionJsonNull.Instance;
                        break;
                    default:
                        completed = ReadNumber();
                        break;
                }
            }
        }

        private void ReadMemberName(Frame frame)
        {
            SkipWhitespace();
            if (AtEnd || Current != '"')
            {
                throw Fail("expected an object member name");
            }

            frame.Key = ReadString();
            SkipWhitespace();
            if (AtEnd || Current != ':')
            {
                throw Fail("expected ':' after an object member name");
            }

            _position++;
        }

        private void Expect(string literal)
        {
            if (_text.AsSpan(_position).StartsWith(literal, StringComparison.Ordinal))
            {
                _position += literal.Length;
                return;
            }

            throw Fail($"expected '{literal}'");
        }

        private string ReadString()
        {
            _position++;
            var builder = new StringBuilder();
            while (true)
            {
                if (AtEnd)
                {
                    throw Fail("unterminated string");
                }

                var character = Current;
                if (character == '"')
                {
                    _position++;
                    return builder.ToString();
                }

                if (character == '\\')
                {
                    _position++;
                    if (AtEnd)
                    {
                        throw Fail("unterminated string escape");
                    }

                    var escape = Current;
                    _position++;
                    switch (escape)
                    {
                        case '"':
                            builder.Append('"');
                            continue;
                        case '\\':
                            builder.Append('\\');
                            continue;
                        case '/':
                            builder.Append('/');
                            continue;
                        case 'b':
                            builder.Append('\b');
                            continue;
                        case 'f':
                            builder.Append('\f');
                            continue;
                        case 'n':
                            builder.Append('\n');
                            continue;
                        case 'r':
                            builder.Append('\r');
                            continue;
                        case 't':
                            builder.Append('\t');
                            continue;
                        case 'u':
                            builder.Append(ReadHexCodeUnit());
                            continue;
                        default:
                            throw Fail("unrecognized string escape");
                    }
                }

                // 未转义的控制字符是 JSON 文法的硬错；U+0020 以上（含孤立代理项）原样收。
                if (character < ' ')
                {
                    throw Fail("unescaped control character in a string");
                }

                builder.Append(character);
                _position++;
            }
        }

        private char ReadHexCodeUnit()
        {
            if (_position + 4 > _text.Length)
            {
                throw Fail("truncated \\u escape");
            }

            var code = 0;
            for (var index = 0; index < 4; index++)
            {
                var digit = _text[_position + index];
                var value = digit switch
                {
                    >= '0' and <= '9' => digit - '0',
                    >= 'a' and <= 'f' => digit - 'a' + 10,
                    >= 'A' and <= 'F' => digit - 'A' + 10,
                    _ => -1,
                };
                if (value < 0)
                {
                    throw Fail("malformed \\u escape");
                }

                code = (code << 4) | value;
            }

            _position += 4;
            return (char)code;
        }

        /// <summary>解析一个数字记号。</summary>
        /// <returns>数字值。</returns>
        /// <remarks>
        /// <b>文法比 <see cref="double.TryParse(string, out double)"/> 严得多。</b>
        /// <c>+1</c>、<c>.5</c>、<c>1.</c>、<c>01</c>、<c>0x10</c>、<c>Infinity</c>、<c>NaN</c>
        /// 在 C# 的数字解析里有一半是合法的，而 <c>JSON.parse</c> 全部拒绝（实测）。
        /// 所以先按 JSON 文法走一遍指针，再把**已经合法的那段**交给 <see cref="double.Parse(string)"/>。
        /// </remarks>
        private SessionJsonValue ReadNumber()
        {
            var start = _position;
            if (!AtEnd && Current == '-')
            {
                _position++;
            }

            if (AtEnd)
            {
                throw Fail("incomplete number");
            }

            if (Current == '0')
            {
                _position++;
            }
            else if (Current is >= '1' and <= '9')
            {
                while (!AtEnd && char.IsAsciiDigit(Current))
                {
                    _position++;
                }
            }
            else
            {
                throw Fail("malformed number");
            }

            if (!AtEnd && Current == '.')
            {
                _position++;
                if (AtEnd || !char.IsAsciiDigit(Current))
                {
                    throw Fail("malformed number fraction");
                }

                while (!AtEnd && char.IsAsciiDigit(Current))
                {
                    _position++;
                }
            }

            if (!AtEnd && Current is 'e' or 'E')
            {
                _position++;
                if (!AtEnd && Current is '+' or '-')
                {
                    _position++;
                }

                if (AtEnd || !char.IsAsciiDigit(Current))
                {
                    throw Fail("malformed number exponent");
                }

                while (!AtEnd && char.IsAsciiDigit(Current))
                {
                    _position++;
                }
            }

            var token = _text.AsSpan(start, _position - start);

            // 溢出不是错误：JS 的 `JSON.parse('1e999')` 就是 Infinity，接着由值模型拒
            // （非有限不是 JSON）。下溢同理落成 0。两种都靠 TryParse 的原生行为。
            if (!double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
            {
                throw Fail("number is not representable");
            }

            return SessionJsonNumber.Of(value);
        }
    }
}
