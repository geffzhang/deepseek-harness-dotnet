namespace Dsh.Config;

using System.Globalization;
using Dsh.Loader;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;

/// <summary>
/// 配置文件的 YAML 读写（上游 <c>js-yaml</c> + <c>JSON_SCHEMA</c> + <c>!!js</c> tag）。
/// </summary>
/// <remarks>
/// <para>
/// <b>走事件层，不走表示模型（<c>YamlStream</c>）。</b> 这不是偏好问题，是正确性问题：
/// 表示模型会在装载时按默认 schema 把标量**规范化**——<c>0777</c> 变 <c>777</c>、
/// <c>on</c> 变 <c>true</c>、<c>2020-01-01</c> 变 <c>DateTime</c>，而且原文再也拿不回来。
/// 那个 schema 正是上游用 <c>JSON_SCHEMA</c> 关掉的东西。事件层的 <c>Scalar.Value</c>
/// 是文件里的原文，类型怎么解释由下面的代码决定，一处也不外包。
/// </para>
/// <para>
/// <b>也不用 <c>Serializer</c>/<c>Deserializer</c>。</b> 那条路要运行时类型信息，
/// 剪裁后会得到"字段全是默认值"的对象，只在发布版复现。事件层是纯数据遍历，
/// <c>IsAotCompatible</c> 照旧成立。
/// </para>
/// <para>
/// <b>只认 JSON 的那几种类型。</b> null、true/false、整数、浮点、字符串。
/// 判断顺序照 JSON：先整数、再浮点，都不成就是字符串。于是
/// <c>on</c>/<c>yes</c>/<c>0777</c>/<c>2020-01-01</c> 全是字符串——这也是上游
/// <c>JSON_SCHEMA</c> 的结果。<b>不许猜</b>：猜错不会报错，只会在很远的地方
/// 表现成"插件名找不到"。
/// </para>
/// <para>
/// <b><c>!!js</c> 读成 <see cref="JsExpression"/>，不求值（<c>C047</c>）。</b>
/// 上游把它构造成 <c>{__jsExpr: "..."}</c>，本仓有专门的类型。写回时按同一个 tag 还原，
/// 于是"用户写了什么"在往返里不丢——虽然本仓永远不会去执行它。
/// </para>
/// <para>
/// <b>锚点与别名是支持的。</b> YAML 的 <c>&amp;a</c> / <c>*a</c> 在配置里罕见但合法，
/// 上游的 js-yaml 也支持。这里按 YAML 语义让别名**共享同一个对象**——
/// 深拷贝会悄悄把一个"同一个东西"变成"两个恰好相等的副本"，而配置树里
/// "是不是同一个"有时是有意义的。
/// </para>
/// </remarks>
public static class YamlConfig
{
    /// <summary>表达式节点的 tag（上游 <c>tag:yaml.org,2002:js</c>）。</summary>
    public const string ExpressionTag = "tag:yaml.org,2002:js";

    /// <summary>把一段 YAML 读成配置数据（字典 / 列表 / 标量）。</summary>
    /// <param name="text">YAML 文本。</param>
    /// <returns>配置数据；空文档为 <see langword="null"/>。</returns>
    /// <exception cref="FormatException">文本不是合法的 YAML。</exception>
    /// <remarks>
    /// <b>空文档返回 <see langword="null"/>，不抛异常。</b> 上游 <c>yaml.load("")</c>
    /// 得到 <c>undefined</c>；调用方要拿它区分"文件被编辑器截断成空了"与"解析失败"——
    /// 前者在热重载里很常见，后者要保留旧树继续跑。
    /// </remarks>
    public static object? Load(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        try
        {
            var parser = new Parser(new StringReader(text));
            parser.Consume<StreamStart>();

            if (parser.Current is StreamEnd)
            {
                return null;
            }

            // 多文档 YAML（`---` 分隔）：上游 js-yaml 的 `load` 只处理第一个文档，
            // 后面的直接忽略。照抄——配置文件不是多文档格式。
            if (parser.Current is not DocumentStart)
            {
                return null;
            }

            parser.Consume<DocumentStart>();
            if (parser.Current is DocumentEnd)
            {
                parser.MoveNext();
                return null;
            }

            var anchors = new Dictionary<string, object?>(StringComparer.Ordinal);
            var value = Build(parser, anchors);

            parser.Consume<DocumentEnd>();
            while (parser.Current is not StreamEnd)
            {
                parser.MoveNext();
            }

            return value;
        }
        catch (YamlException error)
        {
            throw new FormatException(error.Message, error);
        }
    }

    /// <summary>把配置数据写成 YAML。</summary>
    /// <param name="value">配置数据。</param>
    /// <returns>YAML 文本。</returns>
    public static string Dump(object? value)
    {
        // ⚠️ 输出归一成 LF：上游 `js-yaml` 的 `dump` 恒用 `\n`，而 `--dump-config` 的字节
        // 是契约（T001/T004 要求 LF）。两条都得做——
        // ① `StringWriter.NewLine` 设 `"\n"`：它管的是 writer 自己的行尾；
        // ② YamlDotNet 18.1 的 `Emitter` **不读** `NewLine`，在 Windows 上仍产出 `\r\n`，
        //    所以最后把 CRLF 折成 LF。这是 `C180`（JSON 写回换行）在 YAML 侧的同一条漏网之处。
        var writer = new StringWriter(CultureInfo.InvariantCulture) { NewLine = "\n" };
        var emitter = new Emitter(writer, DumpSettings);

        emitter.Emit(new StreamStart());
        emitter.Emit(new DocumentStart());
        Emit(emitter, value);
        emitter.Emit(new DocumentEnd(true));
        emitter.Emit(new StreamEnd());

        return writer.ToString().Replace("\r\n", "\n", StringComparison.Ordinal);
    }

    /// <summary>写出 YAML 时用的发射器设置。</summary>
    /// <remarks>
    /// <para>
    /// <b><c>indentSequences: true</c> 是照上游 js-yaml 对齐的（`C378`）。</b>
    /// YamlDotNet 的默认值是 <see langword="false"/>，于是嵌套序列写成
    /// <code>
    /// thresholds:
    /// - 3
    /// </code>
    /// 而上游 js-yaml 写成
    /// <code>
    /// thresholds:
    ///   - 3
    /// </code>
    /// 两者 YAML 语义完全等价，但**字节不同**——而 `--dump-config` 的输出是要与上游
    /// 逐字节比对的。**顶层序列不受影响**（它本来就在最外层，缩进 0），
    /// 所以 `- id: llm` 那种行两边一模一样；只有**嵌套**的序列会变。
    /// </para>
    /// <para>
    /// <b><c>bestWidth: 80</c> 与上游的折叠阈值还不是一回事，见 <c>C378</c> 的剩余部分。</b>
    /// js-yaml 在 `lineWidth: 80` 之外还有一套"什么时候用 <c>&gt;</c> 折叠块"的规则，
    /// 本仓目前一律写双引号单行。那一半**本片没动**——它属于同一个公共层，
    /// 但需要先确认上游的完整阈值与折叠判定，见 `C378`。
    /// </para>
    /// <para>
    /// <b><c>maxSimpleKeyLength: 1024</c>（默认）保持不动。</b> 改变它会让长键从
    /// "简单键"退化成显式键（`? key` / `: value`），那是另一种字节差异。
    /// </para>
    /// </remarks>
    private static readonly EmitterSettings DumpSettings = new(
        bestIndent: 2,
        bestWidth: 80,
        isCanonical: false,
        maxSimpleKeyLength: 1024,
        indentSequences: true,
        newLine: "\n");

    private static object? Build(IParser parser, Dictionary<string, object?> anchors)
    {
        switch (parser.Current)
        {
            case AnchorAlias alias:
            {
                var name = alias.Value.Value;
                parser.MoveNext();

                // 指向一个没见过的锚点：YAML 的解析器层通常已经拦掉了，这里兜一层
                // 会抛比"索引越界"更有用的话。
                return anchors.TryGetValue(name, out var target)
                    ? target
                    : throw new FormatException($"unknown anchor '{name}'");
            }

            case Scalar scalar:
            {
                parser.MoveNext();
                var value = ConvertScalar(scalar);
                if (!scalar.Anchor.IsEmpty)
                {
                    anchors[scalar.Anchor.Value] = value;
                }

                return value;
            }

            case MappingStart mapping:
            {
                parser.MoveNext();
                var map = new Dictionary<string, object?>(StringComparer.Ordinal);

                // 锚点先登记再填内容：自引用结构（`&a {self: *a}`）在 YAML 里是合法的，
                // 后登记就会在内层查不到它。
                if (!mapping.Anchor.IsEmpty)
                {
                    anchors[mapping.Anchor.Value] = map;
                }

                while (parser.Current is not MappingEnd)
                {
                    var key = ReadKey(parser, anchors);
                    map[key] = Build(parser, anchors);
                }

                parser.MoveNext();
                return map;
            }

            case SequenceStart sequence:
            {
                parser.MoveNext();
                var list = new List<object?>();

                if (!sequence.Anchor.IsEmpty)
                {
                    anchors[sequence.Anchor.Value] = list;
                }

                while (parser.Current is not SequenceEnd)
                {
                    list.Add(Build(parser, anchors));
                }

                parser.MoveNext();
                return list;
            }

            default:
                throw new FormatException($"unexpected YAML node: {parser.Current?.GetType().Name}");
        }
    }

    private static string ReadKey(IParser parser, Dictionary<string, object?> anchors)
    {
        // 配置里的键必须是标量。非标量键（映射/序列当键）在 YAML 里合法但配置里没有意义，
        // 而且 JSON_SCHEMA 也表达不了它——给一个能指出位置的说法，比"索引越界"有用。
        if (parser.Current is not Scalar scalar)
        {
            throw new FormatException("configuration keys must be scalars");
        }

        var value = ConvertScalar(scalar);
        parser.MoveNext();

        return value switch
        {
            null => "null",
            bool flag => flag ? "true" : "false",
            long number => number.ToString(CultureInfo.InvariantCulture),
            double number => number.ToString("R", CultureInfo.InvariantCulture),
            string text => text,
            _ => throw new FormatException("configuration keys must be scalars"),
        };
    }

    private static object? ConvertScalar(Scalar scalar)
    {
        // 表达式：标签优先，不看内容。`!!js null` 也要保留成表达式而不是 null，
        // 因为它表达的是"这一段要在运行时算"，不是一个空值。
        if (!scalar.Tag.IsEmpty
            && !scalar.Tag.IsNonSpecific
            && string.Equals(scalar.Tag.Value, ExpressionTag, StringComparison.Ordinal))
        {
            // **`!!js` 后面什么都没有是错误，不是空表达式**（§139）。上游 tag 的 resolve 是
            // `data => typeof data === 'string'`，而 `a: !!js` 的标量正文"没有"，于是 resolve
            // 失败、js-yaml 抛"无法解析这个显式标签"——`user-patches.spec.ts` 有一条用例正等着它抛。
            // 区分靠 **Style**：`a: !!js ""` 是作者明确写了空串（DoubleQuoted），合法的空表达式；
            // `a: !!js` 是 Plain 空标量，那是没写正文。
            if (scalar.Value.Length == 0 && scalar.Style == ScalarStyle.Plain)
            {
                throw new FormatException("!!js requires an expression body");
            }

            return new JsExpression(scalar.Value);
        }

        // 显式引号或块标量：作者已经声明"这是字符串"。再猜一遍会把 "123" 变成数字。
        // 判据用 Style 而不是"值看起来像不像数字"——`"123"` 与 `123` 的值一样，
        // 只有 Style 能区分它们。
        if (scalar.Style is ScalarStyle.SingleQuoted
            or ScalarStyle.DoubleQuoted
            or ScalarStyle.Literal
            or ScalarStyle.Folded)
        {
            return scalar.Value;
        }

        // 带显式非特定标签（`! 123`）也是"作者要求按原文当字符串"。
        if (!scalar.Tag.IsEmpty
            && !scalar.Tag.IsNonSpecific
            && string.Equals(scalar.Tag.Value, "tag:yaml.org,2002:str", StringComparison.Ordinal))
        {
            return scalar.Value;
        }

        var text = scalar.Value;

        // JSON 的 null 写法，加上 YAML 惯用的 `~` 与"只有一个键没有值"。
        // 一个只写了一行 `key:` 的配置文件，两种方言的意图都是 null。
        if (text.Length == 0
            || string.Equals(text, "null", StringComparison.Ordinal)
            || string.Equals(text, "~", StringComparison.Ordinal))
        {
            return null;
        }

        if (string.Equals(text, "true", StringComparison.Ordinal))
        {
            return true;
        }

        if (string.Equals(text, "false", StringComparison.Ordinal))
        {
            return false;
        }

        // 数字：**按 JSON 的语法逐字符判定**，不靠 double.TryParse 猜。
        // 这一条必须严格：`double.TryParse("0777")` 是成功的，于是"看起来像数字就当数字"
        // 会把 `0777` 读成 777——前导零在 JSON 里不合法，上游 JSON_SCHEMA 下它是字符串。
        // 同一套语法还会挡掉 `.5`、`5.`、`0x10`、`1_000`。
        if (!TryScanJsonNumber(text, out var isInteger))
        {
            return text;
        }

        if (isInteger)
        {
            // 超出 long 的大整数退回字符串：转成 double 会丢精度，
            // 而配置里的 id / 时间戳这类值丢了精度比"类型不是数字"糟得多。
            return long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var integer)
                ? integer
                : text;
        }

        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
            ? number
            : text;
    }

    /// <summary>按 JSON 的数字语法扫描（ECMA-404：<c>-?(0|[1-9]\d*)(\.\d+)?([eE][+-]?\d+)?</c>）。</summary>
    /// <param name="text">待判定的文本。</param>
    /// <param name="isInteger">扫描成功时：是否没有小数与指数部分。</param>
    /// <returns>是不是一个 JSON 数字。</returns>
    /// <remarks>
    /// <b>不用 <c>double.TryParse</c> 代替。</b> 它对前导零、<c>+1</c>、
    /// 千分位、<c>Infinity</c> 的接受范围随文化与本仓的 <c>InvariantGlobalization</c>
    /// 设置而变，而配置文件读出来的类型不该取决于运行时设置。
    /// </remarks>
    private static bool TryScanJsonNumber(string text, out bool isInteger)
    {
        isInteger = false;

        var length = text.Length;
        var index = 0;
        if (length == 0)
        {
            return false;
        }

        if (text[index] == '-')
        {
            index++;
        }

        if (index >= length)
        {
            return false;
        }

        // 整数部分：单独的 `0`，或非零开头的连续数字。
        if (text[index] == '0')
        {
            index++;
        }
        else if (text[index] is >= '1' and <= '9')
        {
            while (index < length && char.IsAsciiDigit(text[index]))
            {
                index++;
            }
        }
        else
        {
            return false;
        }

        var real = false;

        if (index < length && text[index] == '.')
        {
            index++;
            real = true;
            if (index >= length || !char.IsAsciiDigit(text[index]))
            {
                return false;
            }

            while (index < length && char.IsAsciiDigit(text[index]))
            {
                index++;
            }
        }

        if (index < length && text[index] is 'e' or 'E')
        {
            index++;
            real = true;
            if (index < length && text[index] is '+' or '-')
            {
                index++;
            }

            if (index >= length || !char.IsAsciiDigit(text[index]))
            {
                return false;
            }

            while (index < length && char.IsAsciiDigit(text[index]))
            {
                index++;
            }
        }

        if (index != length)
        {
            return false;
        }

        isInteger = !real;
        return true;
    }

    private static void Emit(IEmitter emitter, object? value)
    {
        switch (value)
        {
            case null:
                emitter.Emit(new Scalar(AnchorName.Empty, TagName.Empty, "null", ScalarStyle.Plain, true, false));
                return;

            case bool flag:
                emitter.Emit(new Scalar(
                    AnchorName.Empty, TagName.Empty, flag ? "true" : "false", ScalarStyle.Plain, true, false));
                return;

            case int number:
                EmitPlain(emitter, number.ToString(CultureInfo.InvariantCulture));
                return;

            case long number:
                EmitPlain(emitter, number.ToString(CultureInfo.InvariantCulture));
                return;

            case double number:
                EmitPlain(emitter, number.ToString("R", CultureInfo.InvariantCulture));
                return;

            case string text:
                EmitString(emitter, text);
                return;

            case JsExpression expression:
                // 写回时按同一个 tag 还原：往返一次不能把表达式退化成字面量字符串，
                // 否则用户下次看到的是 "process.env.HOME" 这段文本而不是表达式。
                //
                // ⚠️ **表达式正文的引号风格也要照上游（`C377` ②）。**
                // 上游 js-yaml 对 `!!js '!ctx.get(''profileContext'')'` 用**单引号**并把
                // 内部的单引号写成 `''`；本仓原先一律 `Plain`，于是 YamlDotNet 发现
                // 「这串裸写不安全」时自己改成了双引号（`"!ctx.get('profileContext')"`）——
                // 语义等价、字节不同。
                // 这里显式选样式：能裸写就裸写（上游的 `!!js ctx.x.y` 就是裸的），
                // 不能裸写则按 <see cref="QuoteStyle"/> 优先单引号。
                emitter.Emit(new Scalar(
                    AnchorName.Empty,
                    ExpressionTag,
                    expression.Source,
                    NeedsQuoting(expression.Source) ? QuoteStyle(expression.Source) : ScalarStyle.Plain,
                    false,
                    false));
                return;

            case IEnumerable<KeyValuePair<string, object?>> map:
            {
                emitter.Emit(new MappingStart(AnchorName.Empty, TagName.Empty, true, MappingStyle.Block));
                foreach (var (key, item) in map)
                {
                    EmitString(emitter, key);
                    Emit(emitter, item);
                }

                emitter.Emit(new MappingEnd());
                return;
            }

            case System.Collections.IEnumerable list:
            {
                emitter.Emit(new SequenceStart(AnchorName.Empty, TagName.Empty, true, SequenceStyle.Block));
                foreach (var item in list)
                {
                    Emit(emitter, item);
                }

                emitter.Emit(new SequenceEnd());
                return;
            }

            default:
                EmitString(emitter, value.ToString() ?? string.Empty);
                return;
        }
    }

    private static void EmitPlain(IEmitter emitter, string text) =>
        emitter.Emit(new Scalar(AnchorName.Empty, TagName.Empty, text, ScalarStyle.Plain, true, false));

    /// <summary>写一个字符串标量：能不引就不引，必须引时**优先单引号**。</summary>
    /// <param name="emitter">发射器。</param>
    /// <param name="text">要写的文本。</param>
    /// <remarks>
    /// <para>
    /// <b>引号风格照上游 js-yaml（`C377` ②）。</b> 实测上游（`js-yaml` 的 `dump`）：
    /// <code>
    /// @scope/pkg   =>  '@scope/pkg'      ← 单引号
    /// has "quote"  =>  'has "quote"'     ← 仍是单引号
    /// has 'quote'  =>  it's              ← 裸写（单引号不强制引号）
    /// </code>
    /// 也就是说：**Plain 可以就不引；必须引时单引号；单引号里含单引号才退到双引号**
    /// （上游写作 <c>''</c> 转义，YamlDotNet 的 <see cref="ScalarStyle.SingleQuoted"/>
    /// 也按同一规则转义，所以直接用即可）。
    /// </para>
    /// <para>
    /// <b>为什么不用双引号。</b> 双引号会把 <c>\</c>、控制字符之类写成转义序列，
    /// 而上游对它们的选择不同（例如 `a\b` 上游是裸写、`a\tb` 才用双引号）。
    /// 两边的 <see cref="NeedsQuoting"/> 判断本就一致（同一批首字符），
    /// **差的只是"必须引时用哪个引号"**——所以只改这一处，判断逻辑不动。
    /// </para>
    /// <para>
    /// ⚠️ <b>含换行的值上游用块标量而不是引号字符串</b>（`line1\nline2` → <c>|-</c>），
    /// 那一半**本片没动**，仍走双引号。见 `C378` 的剩余部分。
    /// </para>
    /// </remarks>
    private static void EmitString(IEmitter emitter, string text) =>
        emitter.Emit(new Scalar(
            AnchorName.Empty,
            TagName.Empty,
            text,
            NeedsQuoting(text) ? QuoteStyle(text) : ScalarStyle.Plain,
            true,
            false));

    /// <summary>必须加引号时选哪一种：**默认单引号**，只有含控制字符才退到双引号。</summary>
    /// <param name="text">要写的文本。</param>
    /// <returns>标量样式。</returns>
    /// <remarks>
    /// <para>
    /// <b>含单引号**不退**双引号。</b> 单引号样式会把内部的单引号写成 <c>''</c>
    /// （YAML 的单引号转义规则，YamlDotNet 的 <see cref="ScalarStyle.SingleQuoted"/> 照此实现），
    /// 而上游 js-yaml 对 <c>!ctx.get('profileContext')</c> 写出来的正是
    /// <c>'!ctx.get(''profileContext'')'</c>。我第一版按"含单引号就退双引号"写，
    /// 结果那行仍是 <c>"!ctx.get('profileContext')"</c>——与上游字节不同。
    /// </para>
    /// <para>
    /// <b>只有控制字符必须退到双引号。</b> 换行、制表、其它 &lt; 0x20 的字符在单引号
    /// 样式里写不出来（单引号里没有转义序列），只有双引号能写成 <c>\n</c> / <c>\t</c>。
    /// </para>
    /// </remarks>
    private static ScalarStyle QuoteStyle(string text)
    {
        foreach (var character in text)
        {
            if (character < ' ')
            {
                return ScalarStyle.DoubleQuoted;
            }
        }

        return ScalarStyle.SingleQuoted;
    }

    /// <summary>裸写会被读成别的类型时必须加引号。</summary>
    /// <remarks>
    /// <para>
    /// <b>判据是"读回来还是不是同一个字符串"</b>，不是"看起来像不像数字"。
    /// 于是 <c>on</c> 不需要引号（本仓不认它作布尔），而 <c>true</c> 需要——
    /// 一个插件名恰好叫 <c>true</c> 时，裸写会让它下次读回来变成布尔。
    /// </para>
    /// <para>
    /// ⚠️ <b>含控制字符（含制表符、换行）也必须加引号（§631 补）。</b>
    /// 这一条原先**漏了**：只靠 <see cref="ConvertScalar"/> 的往返比对，
    /// 而它逐字符扫描时把制表符当普通字符照原样收下 ⇒ 往返相等 ⇒ 判成"不用引号"
    /// ⇒ 写出的文件里是一个**真实的裸制表符**。上游 js-yaml 对这种值用双引号
    /// 写成 <c>"x\ty"</c>。裸制表符在 YAML 里是合法缩进字符，读回来可能被当成
    /// 缩进吃掉——那是个只在特定值上出现的静默损坏。
    /// </para>
    /// </remarks>
    private static bool NeedsQuoting(string text)
    {
        if (text.Length == 0)
        {
            return true;
        }

        // 控制字符（含 \t \n \r）与 DEL：单引号样式写不出来，只有双引号能转义。
        // 放在最前面：这是"必须引"的硬条件，与后面的往返判定无关。
        foreach (var character in text)
        {
            if (character < ' ' || character == '\u007f')
            {
                return true;
            }
        }

        if (ConvertScalar(new Scalar(AnchorName.Empty, TagName.Empty, text, ScalarStyle.Plain, true, false)) is not string echoed)
        {
            return true;
        }

        if (!string.Equals(echoed, text, StringComparison.Ordinal))
        {
            return true;
        }

        // 会被 YAML 语法吃掉的首尾空白与特殊起始字符。
        if (char.IsWhiteSpace(text[0]) || char.IsWhiteSpace(text[^1]))
        {
            return true;
        }

        return text[0] is '-' or '?' or ':' or ',' or '[' or ']' or '{' or '}' or '#' or '&' or '*' or '!' or '|' or '>' or '\'' or '"' or '%' or '@' or '`';
    }
}
