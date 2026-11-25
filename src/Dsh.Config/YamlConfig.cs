namespace Dsh.Config;

using System.Globalization;
using System.Text;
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

        var text = writer.ToString().Replace("\r\n", "\n", StringComparison.Ordinal);

        // ⚠️ **最后一道：把折叠块内的换行位置改成上游的**（§632，`C378` ③）。
        // YamlDotNet 的 `Folded` 样式折行位置与 js-yaml 不同（实测本仓 ~100 列、
        // 上游 ~78 列），而**折叠块内的换行只是可读性、不改变语义**
        // （折叠块把换行当空格），所以重排是安全的。
        // ⚠️ **最后一道：把双引号里残留的真制表符换成 `\t` 两字符**（§634，`C378` ④）。
        // YamlDotNet 的 `DoubleQuoted` 对**其它**控制字符都会转义（`\r` → `\r`、
        // `\0` → `\0`、DEL → `\x7F`，实测与上游逐字节一致），**唯独制表符原样吐**；
        // 而上游 js-yaml 写 `\t`。这是本片实测出的唯一一处转义差。
        return EscapeTabsInDoubleQuoted(RefoldFoldedBlocks(text));
    }

    /// <summary>把双引号标量里的真制表符换成 <c>\t</c> 两字符。</summary>
    /// <param name="yaml">已经发射完的 YAML 文本。</param>
    /// <returns>替换后的文本。</returns>
    /// <remarks>
    /// <para>
    /// <b>为什么可以事后做。</b> 双引号标量里 `<c>\t</c>`（反斜杠+t 两字符）与
    /// 真制表符在 YAML 语义上**完全等价**（双引号样式定义了 `<c>\t</c>` 这个转义），
    /// 所以替换不改变读回来的值——只有字节变。上游写 `<c>\t</c>`。
    /// </para>
    /// <para>
    /// <b>只处理双引号标量。</b> 折叠块（`&gt;`）与字面块（`|`）里制表符是**内容的一部分**，
    /// 替换成 `<c>\t</c>` 会让它变成两个字面字符——那是改语义。
    /// 而 YamlDotNet 在块样式里本来也不会把制表符吐成裸字符（它要么转义、要么拒绝），
    /// 所以按"这一行的标量部分是双引号"来判就够了。
    /// </para>
    /// <para>
    /// <b>怎么判「这一行的值是双引号标量」。</b> 含制表符的行必然含有引号
    /// （`NeedsQuoting` 会把控制字符判成必须加引号），而块样式的行不以
    /// `<c>: "</c>` / `<c>- "</c>` 开头。所以：**只在该行出现 `<c>: "</c>` 或 `<c>- "</c>`
    /// 且以引号收尾时才替换**，其余行原样保留。
    /// </para>
    /// </remarks>
    private static string EscapeTabsInDoubleQuoted(string yaml)
    {
        if (!yaml.Contains('\t', StringComparison.Ordinal))
        {
            return yaml;
        }

        var lines = yaml.Split('\n');
        for (var index = 0; index < lines.Length; index++)
        {
            var line = lines[index];
            if (!line.Contains('\t', StringComparison.Ordinal))
            {
                continue;
            }

            // 只在"值是双引号标量"的行上替换：该行要同时有 `"` 与制表符。
            // 块样式（`>-` / `|`）的正文行不含引号 ⇒ 自然被排除。
            if (line.Contains('"', StringComparison.Ordinal))
            {
                lines[index] = line.Replace("\t", "\\t", StringComparison.Ordinal);
            }
        }

        return string.Join("\n", lines);
    }

    /// <summary>把折叠块（<c>&gt;</c> / <c>&gt;-</c>）内的行按上游 js-yaml 的规则重排。</summary>
    /// <param name="yaml">已经发射完的 YAML 文本（LF）。</param>
    /// <returns>重排后的文本。</returns>
    /// <remarks>
    /// <para>
    /// <b>为什么要在发射之后再做一次。</b> YamlDotNet 的 <see cref="ScalarStyle.Folded"/>
    /// 会折行，但断行位置由它自己的 `bestWidth` 贪心逻辑决定，实测与上游差约 20 列。
    /// 那个值**也影响其它地方**（超长 plain 标量、双引号字符串），改它会牵动全局；
    /// 而折叠块的换行是**唯一可以事后调整而不改语义**的东西——折叠块把单个换行
    /// 折成空格，只要"段落分隔"（空行）不动，换到哪里断都一样。
    /// </para>
    /// <para>
    /// <b>上游的规则（实测 79/80 临界）。</b> js-yaml 按
    /// <c>缩进 + 当前行宽 &gt; 78</c> 就换行，尽量把词塞满——纯贪心，不追求均衡。
    /// 判据见 `Dump_WhenALongValueIsFolded_ShouldBreakLinesLikeUpstream`。
    /// </para>
    /// <para>
    /// <b>怎么认出折叠块。</b> 形如 <c>&lt;indent&gt;key: &gt;</c> 或
    /// <c>&lt;indent&gt;key: &gt;-</c>（也含 <c>!!js &gt;</c> 那种带 tag 的），
    /// 之后**缩进更深的连续行**是它的正文；遇到空行、或缩进不深于键的行就结束。
    /// <b>块内的空行是段落分隔，必须原样保留</b>——它是"这个换行不折叠成空格"的唯一表达。
    /// </para>
    /// </remarks>
    private static string RefoldFoldedBlocks(string yaml)
    {
        var lines = yaml.Split('\n');
        var output = new List<string>(lines.Length);
        var index = 0;
        while (index < lines.Length)
        {
            var line = lines[index];
            output.Add(line);

            if (!TryFoldedHeader(line, out var indent))
            {
                index++;
                continue;
            }

            // 收集正文：缩进比键更深、或空行（段落分隔）。
            index++;
            var body = new List<string>();
            while (index < lines.Length)
            {
                var candidate = lines[index];
                if (candidate.Length == 0)
                {
                    // ⚠️ **要看穿连续空行。** 多段落折叠块在 YamlDotNet 的输出里
                    // 会出现**两个**连续空行（`>-` 的段落分隔写法），
                    // 只在第一个空行处 peek 下一个会把它误判成块尾 ——
                    // 于是第二个段落往后全都不重折（我第一版就这样，`section` 第 2 段
                    // 的行宽到 85 而没被收窄）。
                    var next = index;
                    while (next < lines.Length && lines[next].Length == 0)
                    {
                        next++;
                    }

                    if (next < lines.Length && IndentOf(lines[next]) > indent)
                    {
                        // 空行全归本块（原样保留，它们是段落分隔）。
                        for (var blank = index; blank < next; blank++)
                        {
                            body.Add(string.Empty);
                        }

                        index = next;
                        continue;
                    }

                    break;
                }

                if (IndentOf(candidate) <= indent)
                {
                    break;
                }

                body.Add(candidate);
                index++;
            }

            foreach (var refolded in Refold(body, indent))
            {
                output.Add(refolded);
            }
        }

        return string.Join("\n", output);
    }

    /// <summary>把一段折叠块正文重排成上游的断行位置。</summary>
    /// <param name="body">正文行（已去掉块头，含表示段落分隔的空行）。</param>
    /// <param name="indent">块的缩进（键所在那一层的缩进）。</param>
    /// <returns>重排后的行。</returns>
    /// <remarks>
    /// <b>正文缩进 = 块缩进 + 2</b>（YAML 的块标量固定缩进两级）。段落用空行分隔，
    /// 空行前后各自独立折行——**不能跨段落合并**，那会把两个段落并成一个。
    /// </remarks>
    private static List<string> Refold(List<string> body, int indent)
    {
        var result = new List<string>(body.Count);
        var contentIndent = new string(' ', indent + 2);

        // 按空行切段落；每段单独贪心折行。
        var paragraph = new List<string>();
        void Flush()
        {
            if (paragraph.Count == 0)
            {
                return;
            }

            var text = string.Join(" ", paragraph.Select(part => part.Trim())).Trim();
            paragraph.Clear();
            if (text.Length == 0)
            {
                return;
            }

            var current = new StringBuilder();
            foreach (var word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                var candidate = current.Length == 0 ? word : current + " " + word;
                // ⚠️ 阈值 78：上游实测 `indent + width > 78` 就断（79/80 是临界）。
                if (current.Length > 0 && indent + 2 + candidate.Length > FoldLineWidth)
                {
                    result.Add(contentIndent + current);
                    current.Clear().Append(word);
                }
                else
                {
                    current.Clear().Append(candidate);
                }
            }

            if (current.Length > 0)
            {
                result.Add(contentIndent + current);
            }
        }

        foreach (var line in body)
        {
            if (line.Length == 0)
            {
                Flush();
                result.Add(string.Empty);
                continue;
            }

            paragraph.Add(line.TrimEnd());
        }

        Flush();

        // 段落末尾那个空行是我们自己加的，去掉（块尾不该多一个空行）。
        if (result.Count > 0 && result[^1].Length == 0)
        {
            result.RemoveAt(result.Count - 1);
        }

        return result;
    }

    /// <summary>上游 js-yaml 的折行上限（实测 <c>缩进 + 行宽 &gt; 80</c> 时断）。</summary>
    /// <remarks>
    /// <b>是 80，不是 78。</b> 我先前用 `!!js` 那几块量出 78，那是因为它们的缩进是 2
    /// （<c>2 + 77 = 79</c> 不断、<c>2 + 78 = 80</c> 断）——把缩进算进去之后上限就是 80。
    /// 用 `section` 那段（缩进 6）复核：限定 80 时逐词贪心折出来的破行位置
    /// 与上游**完全一致**，79 与 81 都不对。见 `RefoldFoldedBlocks` 的注释。
    /// </remarks>
    private const int FoldLineWidth = 80;

    /// <summary>判断这一行是不是折叠块的块头，并给出键的缩进。</summary>
    /// <param name="line">一行。</param>
    /// <param name="indent">键的缩进。</param>
    /// <returns>是块头时为 <see langword="true"/>。</returns>
    /// <remarks>
    /// <b>必须认出带 tag 的形态。</b> <c>!!js &gt;-</c> 那种写法里，块指示符在 tag 之后——
    /// 本仓的表达式正文正是这样写的，漏掉它等于没改。
    /// </remarks>
    private static bool TryFoldedHeader(string line, out int indent)
    {
        indent = IndentOf(line);
        var trimmed = line.TrimEnd();
        return trimmed.EndsWith(": >", StringComparison.Ordinal)
            || trimmed.EndsWith(": >-", StringComparison.Ordinal)
            || trimmed.EndsWith("!!js >", StringComparison.Ordinal)
            || trimmed.EndsWith("!!js >-", StringComparison.Ordinal);
    }

    /// <summary>一行的前导空格数。</summary>
    /// <param name="line">一行。</param>
    /// <returns>空格数。</returns>
    private static int IndentOf(string line)
    {
        var count = 0;
        while (count < line.Length && line[count] == ' ')
        {
            count++;
        }

        return count;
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
    /// <b><c>bestWidth</c> 设成一个很大的值，**故意让发射器永不自己折行**（§635）。</b>
    /// 折行位置必须与上游 js-yaml 逐字节一致，而 YamlDotNet 的折行策略实测差约 20 列
    /// （见 <see cref="RefoldFoldedBlocks"/>）。既然反正要事后重排，不如**从源头禁止它折**——
    /// 否则会多出一类难查的情形：对**不该折**的值（正文 73 字符、缩进 4 ⇒ 整行 77 &lt; 80），
    /// 发射器按自己的宽度折了，而 <see cref="RefoldFoldedBlocks"/> 只处理**已经是块样式**的行，
    /// 根本不管这种 plain/引号折行 —— 结果是本仓折了、上游不折。
    /// </para>
    /// <para>
    /// <b>折行与否由 <see cref="StringStyle"/>（选样式）+ <see cref="RefoldFoldedBlocks"/>（排断点）
    /// 两处共同决定</b>，都与上游对齐；发射器只负责写出来。
    /// </para>
    /// <para>
    /// <b><c>maxSimpleKeyLength: 1024</c>（默认）保持不动。</b> 改变它会让长键从
    /// "简单键"退化成显式键（`? key` / `: value`），那是另一种字节差异。
    /// </para>
    /// </remarks>
    private static readonly EmitterSettings DumpSettings = new(
        bestIndent: 2,
        // ⚠️ **不是 80。** 见上面那段：折行完全由本仓自己算，发射器不许插手。
        // 取一个远大于任何真实行长上限的值即可（配置行不会有几万字符）。
        bestWidth: 1_000_000,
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
                // ⚠️ **表达式正文的样式也要照上游（`C377` ②、`C378` ③）。**
                // 上游实测：
                //   短表达式      `!!js ctx.x.y`        ← 裸写
                //   含单引号      `!!js '!ctx.get(''profileContext'')'`  ← 单引号 + '' 转义
                //   超宽          `!!js >-\n  <折行正文>`               ← 折叠块
                // 本仓原先一律 `Plain`，YamlDotNet 遇到「裸写不安全」就自己改成双引号
                // （`"!ctx.get('profileContext')"`）——语义等价、字节不同。
                // 这里走与普通字符串**同一套** <see cref="StringStyle"/>：
                // 两边的规则本来就一样，表达式多的只是那个 tag。
                emitter.Emit(new Scalar(
                    AnchorName.Empty,
                    ExpressionTag,
                    expression.Source,
                    StringStyle(expression.Source),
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
            StringStyle(text),
            true,
            false));

    /// <summary>写一个字符串标量时选哪种样式（照上游 js-yaml 的三条规则）。</summary>
    /// <param name="text">要写的文本。</param>
    /// <returns>标量样式。</returns>
    /// <remarks>
    /// <para>
    /// <b>三条规则，按顺序判（§632，`C378` ③）。</b> 实测上游 `js-yaml` 的 `dump`
    /// （`lineWidth: 80`，本仓用同一个 <c>bestWidth</c>）：
    /// </para>
    /// <list type="number">
    /// <item><b>含换行 ⇒ 字面块 <c>|-</c></b>。<c>line one\nline two</c> 写成
    /// <c>|-\n  line one\n  line two</c>——**保留换行**。（`-` 表示末尾不带额外换行。）</item>
    /// <item><b>无换行但超宽 ⇒ 折叠块 <c>&gt;-</c></b>。79 个 <c>a</c> 仍裸写、
    /// 80 个就变 <c>&gt;-</c>——**折行时把换行折叠成空格**，语义仍是原来那一行。</item>
    /// <item><b>其余 ⇒ 能裸写就裸写，必须引时按 <see cref="QuoteStyle"/></b>。</item>
    /// </list>
    /// <para>
    /// ⚠️ <b>第 1 条与上游在**一个情形**下不同，本片如实留着。</b>
    /// 上游对"含换行**且末尾有换行**"的值用 <c>&gt;</c>（折叠，不带 <c>-</c>）：
    /// <code>
    /// 输入 "aaaa…\n"  ⇒  "s: &gt;\n  aaaa…\n"
    /// </code>
    /// 而含换行但**末尾无换行**时用 <c>|-</c>。本仓目前一律 <c>|-</c>。
    /// 差别在于「末尾那个换行要不要被吃掉」——`>` 会保留它（折叠块的末尾换行即段落分隔），
    /// `|-` 会去掉它。**配置里的真实值大多不带末尾换行**（YAML 解析时已剥掉），
    /// 所以这条差异在实测的 382 行里只影响极少数行；要精确对齐得先弄清
    /// js-yaml 的"末尾换行判定"，见 `C378` 的残余记录。
    /// </para>
    /// <para>
    /// ⚠️ <b>另一个已知差异：折叠块里的**断行位置**。</b>
    /// 两边都按 80 列贪心折，但 YamlDotNet 的贪心边界与 js-yaml 不完全一致
    /// （实测本仓在第 100 列附近断、上游在第 78 列附近断）。
    /// 这属于发射器行为，**已并入 `C378` 的残余**，本片不动。
    /// </para>
    /// </remarks>
    private static ScalarStyle StringStyle(string text)
    {
        // ⚠️ **顺序是契约：先判"要不要折行"，再判"是不是多行"。**
        //
        // 上游实测（js-yaml `lineWidth: 80`）：
        //   含换行 + 某行超宽  =>  `>-` / `>`   （折叠，因为要折行）
        //   含换行 + 都不超宽  =>  `|-` / `|` / `|+`（字面）
        //   无换行 + 超宽      =>  `>-`
        //   无换行 + 不超宽    =>  Plain 或引号
        //
        // 我第一版把"含换行 ⇒ 字面块"放在最前面，于是 `section` 那段
        // （多个超宽段落）被写成 `|`、上游是 `>` —— 两边都是"保留段落"的语义
        // （字面块保留换行、折叠块靠空行保留段落），但字节不同。
        //
        // **为什么超宽时必须折叠**：字面块不折行，超宽的行会一路写到底；
        // 而折叠块会把段落内的换行折成空格 ⇒ 可以按 80 列重排。
        if (HasOverlongLine(text))
        {
            return ScalarStyle.Folded;
        }

        if (text.Contains('\n', StringComparison.Ordinal))
        {
            return ScalarStyle.Literal;
        }

        // 其余：能裸写就裸写，必须引时用单引号（含控制字符才退双引号）。
        return NeedsQuoting(text) ? QuoteStyle(text) : ScalarStyle.Plain;
    }

    /// <summary>这段文本里有没有一行超过折行宽度。</summary>
    /// <param name="text">文本。</param>
    /// <returns>有超宽行时为 <see langword="true"/>。</returns>
    /// <remarks>
    /// <b>逐行判，不判整段。</b> 一段由多行组成的文本里只要**有一行**超宽，
    /// 上游整个值就用折叠块——因为字面块没法把那一行折断。
    /// 反过来，短的段落拼接（每行都不超）上游用字面块，那种情形折叠会改变语义
    /// （把行内换行折成空格）。
    /// </remarks>
    private static bool HasOverlongLine(string text)
    {
        foreach (var line in text.Split('\n'))
        {
            if (NeedsFolding(line))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>这一行会不会因为太长而被折叠。</summary>
    /// <param name="text">文本。</param>
    /// <returns>要折成 <c>&gt;-</c> 时为 <see langword="true"/>。</returns>
    /// <remarks>
    /// <b>阈值取 <c>bestWidth</c>（80），与上游实测对齐。</b>
    /// js-yaml 的判定是 <c>indent + length &gt; lineWidth</c> 且折行后确实能缩短；
    /// 对配置里常见的两空格缩进，临界值落在 79/80 之间（79 裸写、80 折叠）。
    /// <b>含控制字符（制表符之类）的不走这条</b>——它们归 <see cref="QuoteStyle"/> 的
    /// 双引号分支，因为折叠块里写不出制表符转义。
    /// </remarks>
    private static bool NeedsFolding(string text)
    {
        if (text.Length < FoldWidth)
        {
            return false;
        }

        // 折叠块写不了控制字符：那种值必须留给双引号转义。
        foreach (var character in text)
        {
            if (character < ' ')
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>折行宽度（上游 <c>lineWidth</c> 的默认值）。</summary>
    private const int FoldWidth = 80;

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
