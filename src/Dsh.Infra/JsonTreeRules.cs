namespace Dsh.Infra;

using System.Collections;
using System.Globalization;
using System.Text.RegularExpressions;

/// <summary>复制菜单的四种模式（上游 CopyMode）。</summary>
public enum JsonCopyMode
{
    /// <summary>值文本：字符串不额外加引号。</summary>
    Value,

    /// <summary>紧凑 JSON。</summary>
    Json,

    /// <summary>两空格缩进的 JSON。</summary>
    PrettyJson,

    /// <summary>属性路径。</summary>
    Path,
}

/// <summary>JSON.stringify 之外的 JS 值种类；用显式文本避免把宿主类型当协议。</summary>
public enum JsonSpecialKind
{
    /// <summary>undefined。</summary>
    Undefined,

    /// <summary>BigInt，文本是十进制字面量。</summary>
    BigInteger,

    /// <summary>Symbol，文本是 description（可能缺席）。</summary>
    Symbol,

    /// <summary>Function，文本是 name（可能为空）。</summary>
    Function,

    /// <summary>Date，文本是 ISO 时间戳。</summary>
    Date,
}

/// <summary>JS 专有值的显式表示。</summary>
public sealed record JsonSpecialValue(JsonSpecialKind Kind, string? Text = null)
{
    /// <summary>undefined。</summary>
    public static JsonSpecialValue Undefined => new(JsonSpecialKind.Undefined);

    /// <summary>BigInt 字面量。</summary>
    public static JsonSpecialValue BigInteger(string digits) => new(JsonSpecialKind.BigInteger, digits);

    /// <summary>Symbol 描述。</summary>
    public static JsonSpecialValue Symbol(string? description) => new(JsonSpecialKind.Symbol, description);

    /// <summary>函数名。</summary>
    public static JsonSpecialValue Function(string? name) => new(JsonSpecialKind.Function, name);

    /// <summary>ISO 时间戳。</summary>
    public static JsonSpecialValue Date(string iso) => new(JsonSpecialKind.Date, iso);
}

/// <summary>属性路径的一段：字段名或数组下标。</summary>
public readonly record struct JsonPathPart(string? Field, int Index)
{
    /// <summary>字段名段。</summary>
    public static JsonPathPart Name(string field) => new(field, default);

    /// <summary>数组下标段。</summary>
    public static JsonPathPart Item(int index) => new(null, index);

    /// <summary>该段是否为数组下标。</summary>
    public bool IsIndex => Field is null;
}

/// <summary>
/// JsonTree 的纯规则：字段文本、路径 id、属性路径、复制文本与折叠预览。
/// 不含 React 渲染、焦点导航与剪贴板。
/// </summary>
public static class JsonTreeRules
{
    /// <summary>对象预览保留的键数。</summary>
    public const int ObjectPreviewLimit = 4;

    /// <summary>数组预览保留的元素数。</summary>
    public const int ArrayPreviewLimit = 5;

    /// <summary>超过这个深度只显示省略号。</summary>
    public const int PreviewDepthLimit = 2;

    private static readonly Regex Identifier = new(
        "^[A-Za-z_$][\\w$]*$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>空字段名显示为两个引号，其余原样。</summary>
    public static string FieldText(string field) => field.Length == 0 ? "\"\"" : field;

    /// <summary>稳定 DOM id：字段段带长度前缀，数组段用 n 前缀。</summary>
    public static string PathId(IEnumerable<JsonPathPart> path) => string.Join(
        '/',
        path.Select(part => part.IsIndex
            ? "n" + part.Index.ToString(CultureInfo.InvariantCulture)
            : "s" + part.Field!.Length.ToString(CultureInfo.InvariantCulture) + ":" + part.Field));

    /// <summary>可读属性路径：合法标识符用点，其余用 JSON 字符串下标。</summary>
    public static string FormattedPath(IEnumerable<JsonPathPart> path)
    {
        var result = "$";
        foreach (var part in path)
        {
            if (part.IsIndex)
            {
                result += "[" + part.Index.ToString(CultureInfo.InvariantCulture) + "]";
                continue;
            }

            result += Identifier.IsMatch(part.Field!)
                ? "." + part.Field
                : "[" + JsonString(part.Field!) + "]";
        }

        return result;
    }

    /// <summary>按菜单模式生成剪贴板文本；value 模式只在字符串上不加引号。</summary>
    public static string CopyText(IEnumerable<JsonPathPart> path, object? value, JsonCopyMode mode)
    {
        if (mode == JsonCopyMode.Path) return FormattedPath(path);

        if (value is JsonSpecialValue special)
        {
            return special.Kind switch
            {
                JsonSpecialKind.Undefined => "undefined",
                JsonSpecialKind.BigInteger => special.Text ?? string.Empty,
                JsonSpecialKind.Symbol => special.Text ?? "Symbol",
                JsonSpecialKind.Function => string.IsNullOrEmpty(special.Text) ? "Function" : special.Text,
                JsonSpecialKind.Date => JsonString(special.Text ?? string.Empty),
                _ => JsonText(value, pretty: false),
            };
        }

        if (value is string text)
        {
            return mode == JsonCopyMode.Value ? text : JsonString(text);
        }

        return mode == JsonCopyMode.PrettyJson ? JsonText(value, pretty: true) : JsonText(value, pretty: false);
    }

    /// <summary>折叠节点上的有界纯文本预览。</summary>
    public static string PreviewText(object? value, int depth = 0)
    {
        if (!IsExpandable(value)) return PreviewPrimitive(value);

        var array = value is not IDictionary;
        var entries = EntriesOf(value!);
        var open = array ? "[" : "{";
        var close = array ? "]" : "}";
        if (depth >= PreviewDepthLimit) return open + "…" + close;

        var limit = array ? ArrayPreviewLimit : ObjectPreviewLimit;
        var visible = entries
            .Take(limit)
            .Select((entry, index) =>
            {
                var item = PreviewText(entry.Value, depth + 1);
                return array ? item : FieldText(entry.Key) + ": " + item;
            });
        var body = string.Join(", ", visible);
        var ellipsis = entries.Length > limit ? ", …" : string.Empty;
        return open + body + ellipsis + close;
    }

    private static bool IsExpandable(object? value) =>
        value is not null
        && value is not string
        && value is not JsonSpecialValue
        && (value is IDictionary || value is IEnumerable);

    private static (string Key, object? Value)[] EntriesOf(object value)
    {
        if (value is IDictionary dictionary)
        {
            return dictionary.Keys
                .Cast<object>()
                .Select(key => (
                    Convert.ToString(key, CultureInfo.InvariantCulture) ?? string.Empty,
                    dictionary[key]))
                .ToArray();
        }

        return ((IEnumerable)value)
            .Cast<object?>()
            .Select((item, index) => (index.ToString(CultureInfo.InvariantCulture), item))
            .ToArray();
    }

    private static string PreviewPrimitive(object? value)
    {
        if (value is null) return "null";
        if (value is bool boolean) return boolean ? "true" : "false";
        if (value is string text) return JsonString(text);
        if (value is JsonSpecialValue special)
        {
            return special.Kind switch
            {
                JsonSpecialKind.Undefined => "undefined",
                JsonSpecialKind.BigInteger => special.Text ?? string.Empty,
                JsonSpecialKind.Symbol => special.Text ?? "Symbol",
                JsonSpecialKind.Function => string.IsNullOrEmpty(special.Text) ? "Function" : special.Text,
                JsonSpecialKind.Date => string.Empty,
                _ => string.Empty,
            };
        }

        if (value is IFormattable formattable)
        {
            return formattable.ToString(null, CultureInfo.InvariantCulture);
        }

        return value.ToString() ?? string.Empty;
    }

    private static string JsonString(string value)
    {
        var builder = new System.Text.StringBuilder(value.Length + 2).Append('"');
        foreach (var character in value)
        {
            switch (character)
            {
                case '"': builder.Append("\\\""); break;
                case '\\': builder.Append("\\\\"); break;
                case '\b': builder.Append("\\b"); break;
                case '\f': builder.Append("\\f"); break;
                case '\n': builder.Append("\\n"); break;
                case '\r': builder.Append("\\r"); break;
                case '\t': builder.Append("\\t"); break;
                default:
                    if (character < 0x20)
                    {
                        builder.Append("\\u").Append(((int)character).ToString("x4", CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        builder.Append(character);
                    }
                    break;
            }
        }

        return builder.Append('"').ToString();
    }

    private static string JsonText(object? value, bool pretty, int depth = 0)
    {
        if (value is null) return "null";
        if (value is bool boolean) return boolean ? "true" : "false";
        if (value is string text) return JsonString(text);
        if (value is JsonSpecialValue special)
        {
            return special.Kind switch
            {
                JsonSpecialKind.BigInteger => special.Text ?? string.Empty,
                JsonSpecialKind.Date => JsonString(special.Text ?? string.Empty),
                _ => "null",
            };
        }

        if (IsNumber(value)) return JsonNumber(value);

        var indent = new string(' ', depth * 2);
        var childIndent = new string(' ', (depth + 1) * 2);
        if (value is IDictionary dictionary)
        {
            var parts = EntriesOf(dictionary)
                .Where(entry => !IsOmitted(entry.Value))
                .Select(entry => JsonString(entry.Key)
                    + (pretty ? ": " : ":")
                    + JsonText(entry.Value, pretty, depth + 1))
                .ToArray();
            if (parts.Length == 0) return "{}";
            return pretty
                ? "{\n" + string.Join(",\n", parts.Select(part => childIndent + part)) + "\n" + indent + "}"
                : "{" + string.Join(",", parts) + "}";
        }

        if (value is IEnumerable enumerable)
        {
            var items = enumerable.Cast<object?>()
                .Select(item => IsOmitted(item) ? "null" : JsonText(item, pretty, depth + 1))
                .ToArray();
            if (items.Length == 0) return "[]";
            return pretty
                ? "[\n" + string.Join(",\n", items.Select(item => childIndent + item)) + "\n" + indent + "]"
                : "[" + string.Join(",", items) + "]";
        }

        return JsonString(value.ToString() ?? string.Empty);
    }

    private static bool IsNumber(object value) => value is byte or sbyte or short or ushort
        or int or uint or long or ulong or float or double or decimal or nint or nuint;

    private static string JsonNumber(object value)
    {
        if (value is double number && !double.IsFinite(number)) return "null";
        if (value is float single && !float.IsFinite(single)) return "null";
        return ((IFormattable)value).ToString(null, CultureInfo.InvariantCulture);
    }

    private static bool IsOmitted(object? value) => value is JsonSpecialValue
    {
        Kind: JsonSpecialKind.Undefined or JsonSpecialKind.Symbol or JsonSpecialKind.Function,
    };
}
