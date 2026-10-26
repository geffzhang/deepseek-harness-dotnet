namespace Dsh.Config;

using System.Text.Json;
using System.Text.Json.Nodes;

/// <summary>
/// 配置文件的 JSON 读写（上游 <c>JSON.parse</c> / <c>JSON.stringify(config, null, 2)</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>用 <see cref="JsonNode"/>，不用 <c>JsonSerializer</c>。</b> 后者的反序列化要靠运行时类型信息，
/// 剪裁后会静默得到"字段全是默认值"的对象；<see cref="JsonNode"/> 是纯数据树，
/// 遍历它不碰反射，<c>IsAotCompatible</c> 照旧成立。
/// </para>
/// <para>
/// <b>数字统一读成 <see cref="long"/> 或 <see cref="double"/>。</b> 这两者覆盖配置里
/// 会出现的全部数值（id 是字符串，阈值是浮点，计数是整数）。大整数超出 <see cref="long"/>
/// 时退回 <see cref="double"/>——JSON 本身没有精度保证，而配置文件里不会放
/// 需要精确大整数的东西；真放了，源文件里那份原文才是权威。
/// </para>
/// <para>
/// <b>写回用两个空格缩进</b>（上游 <c>JSON.stringify(config, null, 2)</c>）。
/// 缩进宽度是"配置文件在版本控制里的 diff 长什么样"的一部分，不能随手改。
/// </para>
/// </remarks>
public static class JsonConfig
{
    private static readonly JsonSerializerOptions Indented = new()
    {
        WriteIndented = true,

        // **换行必须是 `\n`，不能跟着平台走。** 上游写的是 `JSON.stringify(x, null, 2)`，
        // 它**只**产出 `\n`；而 `System.Text.Json` 的 `NewLine` 默认是 `Environment.NewLine`，
        // 在 Windows 上就是 `\r\n`。不写这一行，同一份 profile 清单在 Windows 上写出来
        // 与在 macOS/Linux 上写出来**字节不同**，版本控制里每次换个机器提交都是一整片改动。
        // 这是 §141 抓到的既有缺陷（`C180`）：`EntryFileTree` 的 JSON 写回一直带着 CRLF，
        // 只是没有任何判据读那个换行符。
        NewLine = "\n",
    };

    private static readonly JsonDocumentOptions ReaderOptions = new()
    {
        // 注释与尾逗号：JSON5/JSONC 的常见写法。上游的 JSON.parse 都不接受，
        // 本仓也**不接受**——两种格式的宽松程度必须一致，否则一份只在 JSON 下能读、
        // 在 YAML 下报错的配置会让人以为是解析器的 bug。
        CommentHandling = JsonCommentHandling.Disallow,
        AllowTrailingCommas = false,
        MaxDepth = 64,
    };

    /// <summary>把一段 JSON 读成配置数据。</summary>
    /// <param name="text">JSON 文本。</param>
    /// <returns>配置数据；空文档为 <see langword="null"/>。</returns>
    /// <exception cref="FormatException">文本不是合法的 JSON。</exception>
    public static object? Load(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        try
        {
            return Convert(JsonNode.Parse(text, documentOptions: ReaderOptions));
        }
        catch (JsonException error)
        {
            throw new FormatException(error.Message, error);
        }
    }

    /// <summary>把配置数据写成 JSON。</summary>
    /// <param name="value">配置数据。</param>
    /// <returns>JSON 文本。</returns>
    /// <remarks>
    /// <b>顶层 <see langword="null"/> 要单独处理。</b> <see cref="JsonNode"/> 用"节点为
    /// <see langword="null"/> 引用"表示"没有这个节点"，而不是"这里是一个 JSON null"，
    /// 于是 <c>Format(null).ToJsonString()</c> 是**空引用**而不是 <c>"null"</c>。
    /// 嵌套位置的 null 不受影响（给它赋 <c>null</c> 就是 JSON null），所以这个坑只在顶层
    /// ——§143 之前没有任何判据把 <c>null</c> 交给 <see cref="Dump"/>（`C184`）。
    /// </remarks>
    public static string Dump(object? value) => value is null ? "null" : Format(value).ToJsonString(Indented);

    private static object? Convert(JsonNode? node)
    {
        switch (node)
        {
            case null:
                return null;

            case JsonObject map:
            {
                var result = new Dictionary<string, object?>(map.Count, StringComparer.Ordinal);
                foreach (var (key, item) in map)
                {
                    result[key] = Convert(item);
                }

                return result;
            }

            case JsonArray list:
            {
                var result = new List<object?>(list.Count);
                foreach (var item in list)
                {
                    result.Add(Convert(item));
                }

                return result;
            }

            case JsonValue scalar:
            {
                if (scalar.TryGetValue<bool>(out var flag))
                {
                    return flag;
                }

                if (scalar.TryGetValue<long>(out var integer))
                {
                    return integer;
                }

                if (scalar.TryGetValue<double>(out var number))
                {
                    return number;
                }

                return scalar.TryGetValue<string>(out var text) ? text : scalar.ToJsonString();
            }

            default:
                return node.ToJsonString();
        }
    }

    private static JsonNode Format(object? value)
    {
        switch (value)
        {
            case null:
                return JsonValue.Create((string?)null)!;

            case bool flag:
                return JsonValue.Create(flag)!;

            case int number:
                return JsonValue.Create(number)!;

            case long number:
                return JsonValue.Create(number)!;

            case double number:
                return JsonValue.Create(number)!;

            case string text:
                return JsonValue.Create(text)!;

            case Dsh.Loader.JsExpression expression:
                // JSON 里没有 tag 机制，表达式只能是一个约定形状的对象。
                // **不写成裸字符串**：那样写回一次就把它变成了字面量，
                // 下次读回来是个普通配置值，用户完全看不出曾经是表达式。
                return new JsonObject { ["__jsExpr"] = expression.Source };

            case IEnumerable<KeyValuePair<string, object?>> map:
            {
                var node = new JsonObject();
                foreach (var (key, item) in map)
                {
                    node[key] = Format(item);
                }

                return node;
            }

            case System.Collections.IEnumerable list:
            {
                var node = new JsonArray();
                foreach (var item in list)
                {
                    node.Add(Format(item));
                }

                return node;
            }

            default:
                return JsonValue.Create(value.ToString())!;
        }
    }
}
