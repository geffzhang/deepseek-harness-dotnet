namespace Dsh.Ai;

using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json;

/// <summary>容器 JSON 渲染失败的两个互斥原因。</summary>
public enum ContainerJsonFailureKind
{
    /// <summary>值里出现了本层不认识、且无法在不使用反射的前提下渲染成 JSON 的 CLR 类型。</summary>
    OpaqueType,

    /// <summary>嵌套超过深度上限（或者直接就是循环引用）。</summary>
    TooDeep,
}

/// <summary>一次容器 JSON 渲染失败的结构化描述；调用方各自映射成自己的错误码。</summary>
/// <param name="Kind">失败类别。</param>
/// <param name="TypeName">遇到的那个 CLR 类型的全名（<see cref="ContainerJsonFailureKind.TooDeep"/> 时为空串）。</param>
/// <param name="Depth">失败发生时的嵌套深度。</param>
/// <remarks>
/// <b>为什么是"结构化描述"而不是异常。</b> 两个消费者要把这两类失败映射成**不同**的错误码，
/// 而且它们的错误码字面量不属于这一层：聊天客户端侧是 <c>DSH_CHAT_CLIENT_UNSUPPORTED_*</c>，
/// provider 侧是 <c>UNSUPPORTED_CONTENT</c> / <c>INVALID_REQUEST</c>。
/// 让 <see cref="Dsh.Ai"/> 定义一条异常，两个消费者就得在自己的错误码和它之间做一次翻译，
/// 而翻译的地方最容易出现的错误是"两类失败合并成一类"。
/// </remarks>
public sealed record ContainerJsonFailure(
    ContainerJsonFailureKind Kind,
    string TypeName,
    int Depth)
{
    /// <summary>渲染成一句可直接接在名词后面的英文说明。</summary>
    /// <returns>形如 <c>contains a 'System.Object' value, which …</c> 的句子。</returns>
    public string Describe() => Kind switch
    {
        ContainerJsonFailureKind.OpaqueType =>
            $"contains a '{TypeName}' value, which cannot be rendered to JSON without reflection",
        ContainerJsonFailureKind.TooDeep =>
            $"nests deeper than {ContainerJson.MaxDepth} levels (or contains a cycle)",
        _ => "could not be rendered to JSON",
    };
}

/// <summary>把"外来对象树"写成 JSON，不依赖反射也不依赖源生成上下文。</summary>
/// <remarks>
/// <para>
/// <b>为什么不直接用 <c>System.Text.Json</c> 的 <c>Serialize(object, Type, …)</c>：</b>
/// 那条路要么带 <c>RequiresUnreferencedCode</c>（本仓警告即错误，且 <c>IsAotCompatible</c>
/// 会直接报警），要么需要一个把每个可能类型都登记进去的 <c>JsonSerializerContext</c>——
/// 而这里的输入来自第三方调用方与模型产出的历史参数，类型集合是开集，登记不完。
/// 剪裁之后静默失败的那一类 bug，症状是"发布版里工具参数变成 {}"，只在发布版复现。
/// </para>
/// <para>
/// <b>所以本类只认一组封闭的 CLR 形状</b>（JSON 原语 + <see cref="JsonElement"/> +
/// <see cref="IDictionary{TKey,TValue}"/> + <see cref="IEnumerable{T}"/>），
/// 其余一律报告 <see cref="ContainerJsonFailureKind.OpaqueType"/> 并点名类型。
/// 这不是能力不足，是刻意的：一个 <c>record</c> 类型的工具结果被写成 <c>{}</c>
/// 与被写成一次明确的拒绝，前者会让模型拿到一个空参数去执行工具。
/// </para>
/// <para>
/// <b>写入用 <see cref="Utf8JsonWriter"/> 而不是自己拼字符串。</b> 转义规则（控制字符、
/// 引号、代理对）是这类代码最容易写错的地方，而写错之后产出的是一段**语法有效但含义不同**的
/// JSON——模型会照着错的参数去调工具。
/// </para>
/// <para>
/// <b>为什么"先编码到临时缓冲、成功后再整体写入"。</b> 失败必须原子：如果直接往调用方
/// 的 writer 上写，一个中途发现的 <see cref="ContainerJsonFailureKind.OpaqueType"/>
/// 会在它的输出里留下半截对象，而调用方此时唯一能做的正确动作是放弃整个请求——
/// 它当然会放弃，但"writer 已经脏了"这件事没有任何类型能表达，于是某一天会有人
/// 在失败之后继续写下去，产出一段**语法非法**的 JSON 发到网上。临时缓冲让
/// "失败 ⇒ writer 未动"成为结构事实。
/// </para>
/// </remarks>
public static class ContainerJson
{
    /// <summary>嵌套深度上限。</summary>
    /// <remarks>
    /// 循环引用的输入没有深度上限就是 <see cref="StackOverflowException"/>——.NET 里
    /// 那个异常**不可捕获**，进程直接死。所以上限不是洁癖，是把"进程崩溃"换成"一次明确的拒绝"。
    /// 64 层远超任何真实工具 schema 或参数。
    /// </remarks>
    public const int MaxDepth = 64;

    /// <summary>把值编码成 JSON 文本。</summary>
    /// <param name="value">要编码的值。</param>
    /// <param name="json">成功时的 JSON 文本；失败时为 <see cref="string.Empty"/>。</param>
    /// <param name="failure">失败描述；成功时为 <see langword="null"/>。</param>
    /// <returns>成功为 <see langword="true"/>。</returns>
    public static bool TryEncode(object? value, out string json, out ContainerJsonFailure? failure)
    {
        if (!TryEncodeUtf8(value, out var bytes, out failure))
        {
            json = string.Empty;
            return false;
        }

        json = Encoding.UTF8.GetString(bytes);
        return true;
    }

    /// <summary>把值写进一个已经打开的 writer（作为一个完整的 JSON 值）。</summary>
    /// <param name="writer">目标 writer。</param>
    /// <param name="value">要写的值。</param>
    /// <param name="failure">失败描述；成功时为 <see langword="null"/>。</param>
    /// <returns>成功为 <see langword="true"/>；失败时 writer 未被改动。</returns>
    /// <remarks>
    /// <b>失败时 writer 未被改动</b>是这个方法的一部分契约，不是副作用：
    /// 见类型注释里"为什么先编码到临时缓冲"。实现上先调 <see cref="TryEncodeUtf8"/>，
    /// 只有它成功才 <see cref="Utf8JsonWriter.WriteRawValue(ReadOnlySpan{byte},bool)"/>。
    /// </remarks>
    public static bool TryWrite(Utf8JsonWriter writer, object? value, out ContainerJsonFailure? failure)
    {
        ArgumentNullException.ThrowIfNull(writer);
        if (!TryEncodeUtf8(value, out var bytes, out failure))
        {
            return false;
        }

        writer.WriteRawValue(bytes, skipInputValidation: true);
        return true;
    }

    private static bool TryEncodeUtf8(object? value, out byte[] bytes, out ContainerJsonFailure? failure)
    {
        var buffer = new ArrayBufferWriter<byte>(256);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            if (!WriteValue(writer, value, depth: 0, out failure))
            {
                bytes = [];
                return false;
            }
        }

        bytes = buffer.WrittenSpan.ToArray();
        failure = null;
        return true;
    }

    private static bool WriteValue(
        Utf8JsonWriter writer,
        object? value,
        int depth,
        out ContainerJsonFailure? failure)
    {
        if (depth > MaxDepth)
        {
            failure = new ContainerJsonFailure(ContainerJsonFailureKind.TooDeep, string.Empty, depth);
            return false;
        }

        failure = null;
        switch (value)
        {
            case null:
                writer.WriteNullValue();
                return true;

            // JsonElement 原样搬运它的**文本**。这包括数字：
            // 上游是 JS，`JSON.parse` 之后 `JSON.stringify` 会把 `1e-5` 重新规范化成 `0.00001`，
            // 而本类保留原文 `1e-5`。两者是同一个 JSON 数值，差别只在字节。
            // 刻意不复现 JS 的 `Number::toString`：那需要一份按 ECMA-262 重写的数字格式化器，
            // 而本仓已经有第三份在手（`Dsh.Schema.JsValue.FormatNumber`），
            // 在这一层再抄一份只会让"将来到底是哪一份对"更难回答。登记见 `C091`。
            case JsonElement element:
                element.WriteTo(writer);
                return true;

            case string text:
                writer.WriteStringValue(text);
                return true;

            case bool flag:
                writer.WriteBooleanValue(flag);
                return true;

            case sbyte or byte or short or ushort or int:
                writer.WriteNumberValue(Convert.ToInt32(value, CultureInfo.InvariantCulture));
                return true;

            case uint unsigned:
                writer.WriteNumberValue(unsigned);
                return true;

            case long wide:
                writer.WriteNumberValue(wide);
                return true;

            case ulong wider:
                writer.WriteNumberValue(wider);
                return true;

            // 非有限浮点写成 null，不是抛。这是 JS 的行为：`JSON.stringify(NaN)` === `"null"`。
            // 抛错在这里看起来"更安全"，但它会让一条本来能发出去的请求失败，
            // 而上游从来不会因为工具参数里有个 NaN 就整条请求失败。
            case float single when !float.IsFinite(single):
            case double number when !double.IsFinite(number):
                writer.WriteNullValue();
                return true;

            case float single:
                writer.WriteNumberValue(single);
                return true;

            case double number:
                writer.WriteNumberValue(number);
                return true;

            case decimal precise:
                writer.WriteNumberValue(precise);
                return true;

            case IDictionary<string, object?> map:
                writer.WriteStartObject();
                foreach (var pair in map)
                {
                    writer.WritePropertyName(pair.Key);
                    if (!WriteValue(writer, pair.Value, depth + 1, out failure))
                    {
                        return false;
                    }
                }

                writer.WriteEndObject();
                return true;

            case System.Collections.IEnumerable sequence:
                writer.WriteStartArray();
                foreach (var item in sequence)
                {
                    if (!WriteValue(writer, item, depth + 1, out failure))
                    {
                        return false;
                    }
                }

                writer.WriteEndArray();
                return true;

            default:
                failure = new ContainerJsonFailure(
                    ContainerJsonFailureKind.OpaqueType,
                    value.GetType().FullName ?? value.GetType().Name,
                    depth);
                return false;
        }
    }
}
