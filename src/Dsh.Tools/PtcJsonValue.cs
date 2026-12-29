using System.Globalization;
using System.Text;

namespace Dsh.Tools;

/// <summary>无损 JSON 值（上游 <c>PtcJsonValue</c> 的封闭形态）。</summary>
public abstract record PtcJsonValue;

/// <summary>JSON <c>null</c>。</summary>
public sealed record PtcJsonNull : PtcJsonValue;

/// <summary>JSON 布尔。</summary>
/// <param name="Value">真值。</param>
public sealed record PtcJsonBool(bool Value) : PtcJsonValue;

/// <summary>JSON 数字（有限且非 <c>-0</c> 的无损值）。</summary>
/// <param name="Value">数值。</param>
public sealed record PtcJsonNumber(double Value) : PtcJsonValue;

/// <summary>JSON 字符串。</summary>
/// <param name="Value">内容。</param>
public sealed record PtcJsonString(string Value) : PtcJsonValue;

/// <summary>JSON 数组。</summary>
/// <param name="Items">元素。</param>
public sealed record PtcJsonArray(IReadOnlyList<PtcJsonValue> Items) : PtcJsonValue;

/// <summary>JSON 对象。</summary>
/// <param name="Entries">键值映射。</param>
public sealed record PtcJsonObject(IReadOnlyDictionary<string, PtcJsonValue> Entries) : PtcJsonValue;

/// <summary>
/// JS <c>undefined</c> 的等价 sentinel —— 不是合法 lossless JSON，但上游有一条判据
/// 专门钉"遇到它会失败而不是当 null 序列化"。仅用于表达那一条边界。
/// </summary>
public sealed record PtcJsonUndefined : PtcJsonValue;

/// <summary>
/// 无损 JSON 的数字不变量（上游 <c>snapshotJsonValue</c>／<c>snapshotPtcJsonValue</c>／
/// <c>decodePtcJsonWire</c> 三处一致：拒绝非有限数与 <c>-0</c>）。
/// </summary>
/// <remarks>
/// <b>为什么 <c>-0</c> 不无损：</b> <c>JSON.stringify(-0)</c> 会丢掉负号写成 <c>0</c>，
/// 而 <c>Object.is(-0, 0)</c> 为假，往返会改变可观察身份。
/// </remarks>
internal static class LosslessJsonNumber
{
    public static bool IsValid(double value) =>
        double.IsFinite(value) && !(value == 0 && double.IsNegative(value));

    /// <summary>JS <c>String(number)</c>／<c>JSON.stringify(number)</c> 的数字文本口径。</summary>
    /// <remarks>
    /// <c>"R"</c> 给出最短往返 digits，但定点/指数阈值与指数写法不同于 ECMAScript：
    /// <c>1E+20</c> vs <c>100000000000000000000</c>、<c>1E-06</c> vs <c>0.000001</c>、
    /// <c>1E-07</c> vs <c>1e-7</c>。把 digits 归一成 <c>digits × 10^(n-k)</c> 后，
    /// <c>-6 &lt; n ≤ 21</c> 写定点，否则写小写 <c>e±</c> 且指数无前导零。
    /// </remarks>
    public static string Text(double value)
    {
        if (value == 0) return "0";
        var raw = value.ToString("R", CultureInfo.InvariantCulture);
        var negative = raw[0] == '-';
        if (negative) raw = raw[1..];

        var exponentIndex = raw.IndexOfAny(['E', 'e']);
        var mantissa = exponentIndex < 0 ? raw : raw[..exponentIndex];
        var exponent = exponentIndex < 0
            ? 0
            : int.Parse(raw[(exponentIndex + 1)..], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);

        var dot = mantissa.IndexOf('.');
        var digits = dot < 0 ? mantissa : mantissa[..dot] + mantissa[(dot + 1)..];
        var position = (dot < 0 ? digits.Length : dot) + exponent;

        var leadingZeros = 0;
        while (leadingZeros < digits.Length && digits[leadingZeros] == '0') leadingZeros += 1;
        digits = digits[leadingZeros..];
        position -= leadingZeros;

        var count = digits.Length;
        string text;
        if (count <= position && position <= 21)
        {
            text = digits + new string('0', position - count);
        }
        else if (0 < position && position <= 21)
        {
            text = digits[..position] + "." + digits[position..];
        }
        else if (-6 < position && position <= 0)
        {
            text = "0." + new string('0', -position) + digits;
        }
        else
        {
            var shortMantissa = count == 1 ? digits : digits[..1] + "." + digits[1..];
            var e = position - 1;
            text = shortMantissa + "e" + (e >= 0 ? "+" : "-")
                + Math.Abs(e).ToString(CultureInfo.InvariantCulture);
        }

        return negative ? "-" + text : text;
    }
}

/// <summary>
/// 不物化完整转义文本、逐码点计算 JSON 序列化字节（上游
/// <c>ptc-runtime-node/src/output-json.ts</c> 的三个函数）。
/// </summary>
/// <remarks>
/// <b>⚠️ 为什么不直接 <c>JSON.stringify</c> 再量长度。</b> 这是外层输出账本的计量：
/// 输入可能是模型给的 hostile 超长串（判据里 1 万个引号），物化完整转义串会先把内存撑爆，
/// 而且一旦超预算就该立刻停——这里逐码点累加、越界即返回 undefined。
/// <para>
/// <b>⚠️ 转义字节按 JS <c>JSON.stringify</c> 计：</b> 引号/反斜杠/常见控制字符 2 字节，
/// 其他控制字符与孤立代理 <c>\uXXXX</c> 6 字节，代理对（emoji）原样 4 字节，
/// 其余按 UTF-8 字节数。切前缀只在完整码点边界切，不切出半个代理对。
/// </para>
/// <para>
/// <b>⚠️ 值是迭代遍历、不是递归。</b> 判据有 5000 层深嵌套数组；递归会爆栈，
/// 这里用显式栈（push/pop）逐层推进，到预算即止。
/// </para>
/// <para>
/// <b>形状差（不落）：</b> 上游用 <c>Reflect.apply</c> 捕获 intrinsics 防止模型篡改
/// <c>Array.isArray</c>/<c>String.prototype</c> 等全局；C# 没有可变的原型链，该判据
/// 在 C# 侧无可观察对应，不落。
/// </para>
/// </remarks>
public static class JsonByteMeter
{
    /// <summary>一段字符串的 JSON 序列化字节；超预算返回 <see langword="null"/>。</summary>
    public static int? StringBytesUpTo(string text, int maxBytes)
    {
        if (maxBytes < 2) return null;
        var bytes = 2; // 两侧引号
        for (var index = 0; index < text.Length;)
        {
            var character = CharacterAt(text, index);
            bytes += SerializedCharacterBytes(character);
            if (bytes > maxBytes) return null;
            index += character.Length;
        }

        return bytes;
    }

    /// <summary>一个值的 JSON 序列化字节；超预算返回 <see langword="null"/>。</summary>
    public static int? ValueBytesUpTo(PtcJsonValue value, int maxBytes)
    {
        var bytes = 0;
        bool Add(int cost)
        {
            bytes += cost;
            return bytes <= maxBytes;
        }

        var tasks = new Stack<Work>();
        tasks.Push(Work.ForValue(value));
        while (tasks.Count > 0)
        {
            var task = tasks.Pop();
            if (task.Kind == WorkKind.Value)
            {
                switch (task.Value)
                {
                    case PtcJsonNull:
                        if (!Add(4)) return null;
                        break;
                    case PtcJsonString text:
                    {
                        var stringBytes = StringBytesUpTo(text.Value, maxBytes - bytes);
                        if (stringBytes is null) return null;
                        bytes += stringBytes.Value;
                        break;
                    }
                    case PtcJsonNumber number:
                        if (!LosslessJsonNumber.IsValid(number.Value)) return null;
                        if (!Add(Encoding.UTF8.GetByteCount(LosslessJsonNumber.Text(number.Value)))) return null;
                        break;
                    case PtcJsonBool boolean:
                        if (!Add(boolean.Value ? 4 : 5)) return null;
                        break;
                    case PtcJsonArray array:
                    {
                        if (!Add(2)) return null;
                        if (array.Items.Count > 0) tasks.Push(Work.ForArray(array.Items, 0));
                        break;
                    }
                    case PtcJsonObject obj:
                    {
                        if (!Add(2)) return null;
                        if (obj.Entries.Count > 0) tasks.Push(Work.ForObject(obj.Entries.Keys.ToArray(), obj, 0));
                        break;
                    }
                    case PtcJsonUndefined:
                        return null; // undefined 不是合法 lossless JSON
                    default:
                        return null;
                }

                continue;
            }

            // 后续元素/键要先补逗号。
            if (task.Index > 0 && !Add(1)) return null;
            if (task.Kind == WorkKind.Array)
            {
                var item = task.Array![task.Index];
                if (task.Index + 1 < task.Array.Count)
                {
                    tasks.Push(Work.ForArray(task.Array, task.Index + 1));
                }
                tasks.Push(Work.ForValue(item));
            }
            else
            {
                var key = task.Keys![task.Index];
                var keyBytes = StringBytesUpTo(key, maxBytes - bytes);
                if (keyBytes is null) return null;
                if (!Add(keyBytes.Value + 1)) return null; // 冒号
                var item = task.Object!.Entries[key];
                if (task.Index + 1 < task.Keys.Length)
                {
                    tasks.Push(Work.ForObject(task.Keys, task.Object, task.Index + 1));
                }
                tasks.Push(Work.ForValue(item));
            }
        }

        return bytes;
    }

    /// <summary>返回 JSON 序列化后能塞进预算的最长码点对齐前缀。</summary>
    public static string TruncateStringBytes(string text, int maxBytes)
    {
        if (maxBytes < 2) return string.Empty;
        var bytes = 2;
        var end = 0;
        for (var index = 0; index < text.Length;)
        {
            var character = CharacterAt(text, index);
            var cost = SerializedCharacterBytes(character);
            if (bytes + cost > maxBytes) break;
            bytes += cost;
            end += character.Length;
            index += character.Length;
        }

        return end == text.Length ? text : text[..end];
    }

    /// <summary>从 <paramref name="index"/> 起取一个完整码点（代理对算一个字符）。</summary>
    private static string CharacterAt(string text, int index)
    {
        if (char.IsHighSurrogate(text[index])
            && index + 1 < text.Length
            && char.IsLowSurrogate(text[index + 1]))
        {
            return text.Substring(index, 2);
        }

        return text[index].ToString();
    }

    /// <summary>JSON 引号内一个完整码点贡献的字节数。</summary>
    private static int SerializedCharacterBytes(string character)
    {
        if (character.Length == 2) return 4; // 代理对：JSON 不转义，原样 UTF-8
        if (character is "\"" or "\\") return 2;
        var code = character[0];
        if (code is >= '\ud800' and <= '\udfff') return 6; // 孤立代理 → \udXXX
        if (code < 0x20)
        {
            return code is '\b' or '\t' or '\n' or '\f' or '\r' ? 2 : 6;
        }

        return Encoding.UTF8.GetByteCount(character);
    }

    /// <summary>数字的 JS <c>String(number)</c> 等价；负零按 <c>"0"</c> 计，与序列化器同一张表。</summary>
    private static string NumberText(double value) => LosslessJsonNumber.Text(value);

    private enum WorkKind
    {
        Value,
        Array,
        Object,
    }

    private sealed record Work(
        WorkKind Kind,
        PtcJsonValue? Value = null,
        IReadOnlyList<PtcJsonValue>? Array = null,
        string[]? Keys = null,
        PtcJsonObject? Object = null,
        int Index = 0)
    {
        public static Work ForValue(PtcJsonValue value) => new(WorkKind.Value, value);
        public static Work ForArray(IReadOnlyList<PtcJsonValue> array, int index) =>
            new(WorkKind.Array, Array: array, Index: index);
        public static Work ForObject(string[] keys, PtcJsonObject obj, int index) =>
            new(WorkKind.Object, Keys: keys, Object: obj, Index: index);
    }
}
