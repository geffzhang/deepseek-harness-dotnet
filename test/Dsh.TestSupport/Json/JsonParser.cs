namespace Dsh.TestSupport.Json;

using System.Text;

/// <summary>
/// 严格 <c>JSON.parse</c> 语义的解析器。
/// </summary>
/// <remarks>
/// <para>
/// 上游归一化把"非法 JSON 抛异常"当成一个**功能**在用：<c>normalizeStdout</c> 的注释原话是
/// 协议 stdout 的纯净性检查——凡是不认识的字节都直接炸。所以本解析器不做任何宽容：
/// 注释、尾随逗号、单引号、<c>NaN</c>/<c>Infinity</c>、<c>01</c> 之类的八进制遗风，一律拒绝。
/// </para>
/// <para>
/// 与 JS 的一处**刻意偏差**：数字保留源拼写（<see cref="JsonNumber.RawText"/>），不经 <c>double</c> 往返，
/// 差异登记见 <c>N012</c>。另一处：对象内重复键按"后者胜、位置取前者"处理，与 V8 一致
/// （<see cref="JsonObject.Set"/> 的就地更新语义，<c>C003</c>）。
/// </para>
/// <para>
/// 嵌套深度上限 512。V8 靠递归栈在几千层时抛 <c>RangeError</c>；我们给一个确定的上界，
/// 免得畸形输入把进程栈打穿——这属于"错误形状不同但同样拒绝"的差异，不改变合法输入的行为。
/// </para>
/// </remarks>
public static class JsonParser
{
    /// <summary>允许的最大嵌套深度。</summary>
    private const int MaxNestingDepth = 512;

    /// <summary>解析一段 JSON 文本。</summary>
    /// <param name="text">JSON 文本。</param>
    /// <returns>解析得到的值。</returns>
    /// <exception cref="JsonParseException">输入不是合法 JSON。</exception>
    public static JsonValue Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        var cursor = new Cursor(text);
        cursor.SkipWhitespace();
        var value = ParseValue(cursor, 0);
        cursor.SkipWhitespace();
        if (!cursor.AtEnd)
        {
            throw cursor.Error($"Unexpected token {Describe(cursor.Current)} after JSON value");
        }

        return value;
    }

    private static JsonValue ParseValue(Cursor cursor, int depth)
    {
        if (cursor.AtEnd)
        {
            throw cursor.Error("Unexpected end of JSON input");
        }

        var current = cursor.Current;
        return current switch
        {
            '{' => ParseObject(cursor, depth + 1),
            '[' => ParseArray(cursor, depth + 1),
            '"' => new JsonString(ParseString(cursor)),
            't' => ParseLiteral(cursor, "true", JsonBoolean.True),
            'f' => ParseLiteral(cursor, "false", JsonBoolean.False),
            'n' => ParseLiteral(cursor, "null", JsonNull.Instance),
            '-' => ParseNumber(cursor),
            _ when char.IsAsciiDigit(current) => ParseNumber(cursor),
            _ => throw cursor.Error($"Unexpected token {Describe(current)} in JSON"),
        };
    }

    private static JsonObject ParseObject(Cursor cursor, int depth)
    {
        if (depth > MaxNestingDepth)
        {
            throw cursor.Error($"JSON nesting depth exceeds {MaxNestingDepth}");
        }

        cursor.Advance();
        var result = JsonObject.Create();
        cursor.SkipWhitespace();
        if (!cursor.AtEnd && cursor.Current == '}')
        {
            cursor.Advance();
            return result;
        }

        while (true)
        {
            cursor.SkipWhitespace();
            if (cursor.AtEnd)
            {
                throw cursor.Error("Unexpected end of JSON input while parsing object");
            }

            if (cursor.Current != '"')
            {
                throw cursor.Error(
                    $"Expected property name in double quotes, got {Describe(cursor.Current)}");
            }

            var name = ParseString(cursor);
            cursor.SkipWhitespace();
            if (cursor.AtEnd || cursor.Current != ':')
            {
                throw cursor.Error("Expected ':' after property name");
            }

            cursor.Advance();
            cursor.SkipWhitespace();
            result.Set(name, ParseValue(cursor, depth));
            cursor.SkipWhitespace();
            if (cursor.AtEnd)
            {
                throw cursor.Error("Unexpected end of JSON input while parsing object");
            }

            if (cursor.Current == ',')
            {
                cursor.Advance();
                continue;
            }

            if (cursor.Current == '}')
            {
                cursor.Advance();
                return result;
            }

            throw cursor.Error(
                $"Expected ',' or '}}' after property value, got {Describe(cursor.Current)}");
        }
    }

    private static JsonArray ParseArray(Cursor cursor, int depth)
    {
        if (depth > MaxNestingDepth)
        {
            throw cursor.Error($"JSON nesting depth exceeds {MaxNestingDepth}");
        }

        cursor.Advance();
        var items = new List<JsonValue>();
        cursor.SkipWhitespace();
        if (!cursor.AtEnd && cursor.Current == ']')
        {
            cursor.Advance();
            return new JsonArray(items);
        }

        while (true)
        {
            cursor.SkipWhitespace();
            items.Add(ParseValue(cursor, depth));
            cursor.SkipWhitespace();
            if (cursor.AtEnd)
            {
                throw cursor.Error("Unexpected end of JSON input while parsing array");
            }

            if (cursor.Current == ',')
            {
                cursor.Advance();
                continue;
            }

            if (cursor.Current == ']')
            {
                cursor.Advance();
                return new JsonArray(items);
            }

            throw cursor.Error(
                $"Expected ',' or ']' after array element, got {Describe(cursor.Current)}");
        }
    }

    private static string ParseString(Cursor cursor)
    {
        cursor.Advance();
        var builder = new StringBuilder();
        while (true)
        {
            if (cursor.AtEnd)
            {
                throw cursor.Error("Unterminated string in JSON");
            }

            var current = cursor.Current;
            if (current == '"')
            {
                cursor.Advance();
                return builder.ToString();
            }

            if (current < 0x20)
            {
                throw cursor.Error("Unescaped control character in JSON string");
            }

            if (current != '\\')
            {
                builder.Append(current);
                cursor.Advance();
                continue;
            }

            cursor.Advance();
            if (cursor.AtEnd)
            {
                throw cursor.Error("Unterminated escape sequence in JSON string");
            }

            var escape = cursor.Current;
            cursor.Advance();
            switch (escape)
            {
                case '"':
                    builder.Append('"');
                    break;
                case '\\':
                    builder.Append('\\');
                    break;
                case '/':
                    builder.Append('/');
                    break;
                case 'b':
                    builder.Append('\b');
                    break;
                case 'f':
                    builder.Append('\f');
                    break;
                case 'n':
                    builder.Append('\n');
                    break;
                case 'r':
                    builder.Append('\r');
                    break;
                case 't':
                    builder.Append('\t');
                    break;
                case 'u':
                    builder.Append(ParseHex4(cursor));
                    break;
                default:
                    throw cursor.Error($"Invalid escape sequence '\\{escape}' in JSON string");
            }
        }
    }

    private static char ParseHex4(Cursor cursor)
    {
        if (cursor.Text.Length - cursor.Index < 4)
        {
            throw cursor.Error("Unexpected end of JSON input in '\\u' escape");
        }

        var value = 0;
        for (var i = 0; i < 4; i++)
        {
            var digit = HexValue(cursor.Text[cursor.Index + i]);
            if (digit < 0)
            {
                throw cursor.Error(
                    $"Invalid hexadecimal digit {Describe(cursor.Text[cursor.Index + i])} in '\\u' escape");
            }

            value = (value << 4) | digit;
        }

        cursor.Advance(4);
        return (char)value;
    }

    private static int HexValue(char c) => c switch
    {
        >= '0' and <= '9' => c - '0',
        >= 'a' and <= 'f' => c - 'a' + 10,
        >= 'A' and <= 'F' => c - 'A' + 10,
        _ => -1,
    };

    private static JsonNumber ParseNumber(Cursor cursor)
    {
        var start = cursor.Index;
        if (!cursor.AtEnd && cursor.Current == '-')
        {
            cursor.Advance();
        }

        if (cursor.AtEnd)
        {
            throw cursor.Error("Unexpected end of JSON input in number");
        }

        if (cursor.Current == '0')
        {
            cursor.Advance();
        }
        else if (char.IsAsciiDigit(cursor.Current))
        {
            while (!cursor.AtEnd && char.IsAsciiDigit(cursor.Current))
            {
                cursor.Advance();
            }
        }
        else
        {
            throw cursor.Error($"Expected digit in JSON number, got {Describe(cursor.Current)}");
        }

        if (!cursor.AtEnd && cursor.Current == '.')
        {
            cursor.Advance();
            if (cursor.AtEnd || !char.IsAsciiDigit(cursor.Current))
            {
                throw cursor.Error("Expected digit after decimal point in JSON number");
            }

            while (!cursor.AtEnd && char.IsAsciiDigit(cursor.Current))
            {
                cursor.Advance();
            }
        }

        if (!cursor.AtEnd && (cursor.Current == 'e' || cursor.Current == 'E'))
        {
            cursor.Advance();
            if (!cursor.AtEnd && (cursor.Current == '+' || cursor.Current == '-'))
            {
                cursor.Advance();
            }

            if (cursor.AtEnd || !char.IsAsciiDigit(cursor.Current))
            {
                throw cursor.Error("Expected digit in exponent of JSON number");
            }

            while (!cursor.AtEnd && char.IsAsciiDigit(cursor.Current))
            {
                cursor.Advance();
            }
        }

        return new JsonNumber(cursor.Text[start..cursor.Index]);
    }

    private static JsonValue ParseLiteral(Cursor cursor, string literal, JsonValue value)
    {
        if (cursor.Text.Length - cursor.Index < literal.Length
            || string.CompareOrdinal(cursor.Text, cursor.Index, literal, 0, literal.Length) != 0)
        {
            throw cursor.Error($"Unexpected token {Describe(cursor.Current)} in JSON");
        }

        cursor.Advance(literal.Length);
        return value;
    }

    private static string Describe(char c) =>
        c < 0x20 || c > 0x7e ? $"'\\u{(int)c:x4}'" : $"'{c}'";

    /// <summary>解析位置游标。</summary>
    private sealed class Cursor(string text)
    {
        /// <summary>被解析的完整文本。</summary>
        public string Text { get; } = text;

        /// <summary>当前偏移。</summary>
        public int Index { get; private set; }

        /// <summary>是否已到末尾。</summary>
        public bool AtEnd => Index >= Text.Length;

        /// <summary>当前字符（调用前需确认未到末尾）。</summary>
        public char Current => Text[Index];

        /// <summary>前进一个字符。</summary>
        public void Advance() => Index++;

        /// <summary>前进指定字符数。</summary>
        /// <param name="count">字符数。</param>
        public void Advance(int count) => Index += count;

        /// <summary>跳过空白（与 JSON 一致：只认空格、制表、换行、回车）。</summary>
        public void SkipWhitespace()
        {
            while (!AtEnd)
            {
                var c = Text[Index];
                if (c is not (' ' or '\t' or '\n' or '\r'))
                {
                    return;
                }

                Index++;
            }
        }

        /// <summary>在当前偏移处构造带行号的异常。</summary>
        /// <param name="message">消息。</param>
        /// <returns>异常实例。</returns>
        public JsonParseException Error(string message) => new(message, LineNumberAt(Index));

        private int LineNumberAt(int position)
        {
            var line = 1;
            var limit = Math.Min(position, Text.Length);
            for (var i = 0; i < limit; i++)
            {
                if (Text[i] == '\n')
                {
                    line++;
                }
            }

            return line;
        }
    }
}
