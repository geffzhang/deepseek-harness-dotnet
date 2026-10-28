namespace Dsh.Boot.AppBoot;

using System.Globalization;
using System.Text;
using Dsh.Schema;

/// <summary>
/// 正则可移植性判定（上游 <c>config-schema/pattern.ts</c> 的 <c>createPatternCheck</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>它回答的问题只有一个</b>：插件在 <c>Schema.string().pattern(/re/)</c> 里写的那条正则，
/// 能不能原样写进 JSON Schema 的 <c>pattern</c> 关键字。JSON Schema 的 <c>pattern</c>
/// 是 <b>ECMA-262 带 <c>u</c> 标志</b>的语义，而插件写的可能是<b>不带 <c>u</c></b> 的正则——
/// 两者在"星文平面字符（astral）"上会分岔：不带 <c>u</c> 时 <c>😀</c> 是<b>两个</b>字符
/// （高低代理各一），带 <c>u</c> 时是<b>一个</b>码点。于是 <c>^.$</c> 在两种语义下接受的输入不同，
/// 把它原样写进 JSON Schema 等于<b>替插件改了它的接受集</b>。
/// </para>
/// <para>
/// <b>判不下来就往"不可移植"这一侧倒。</b> 判成不可移植的后果只是多一条 limitation
/// （<c>partial</c> ⇒ <c>complete: false</c> ⇒ 退出码 1），用户看得到、也查得到；
/// 判成可移植而实际不是，后果是<b>一份会说谎的 schema</b>——它声称某个值合法，而插件自己不认。
/// 两条路的代价不对称，所以凡是拿不准的语法，一律返回 <see langword="false"/>。
/// </para>
/// <para>
/// <b>⚠️ 上游那句 <c>await import('@eslint-community/regexpp')</c> 在本仓是自建的（<c>C223</c>）。</b>
/// .NET 没有公开的正则 AST（<c>System.Text.RegularExpressions</c> 只给匹配器，不给语法树），
/// 所以这里自带一个 ECMAScript 正则的<b>子集</b>解析器：字面量、转义、字符类、量词、
/// 断言、分组、选择都能解析；<c>\p{…}</c>、反向引用、命名分组、后行断言一律判为不可移植。
/// 覆盖范围比 regexpp 窄——这是登记的代价，不是实现缺陷。
/// </para>
/// <para>
/// <b>上游对 <c>flags === 'u'</c> 是"能解析就算可移植"</b>（<c>return true</c>），
/// 因为带 <c>u</c> 的正则与 JSON Schema 的语义本来就一致。本仓照抄这条，
/// 但"能解析"的范围被上面的子集收窄了（<c>\p{L}</c> 带 <c>u</c> 上游给 true、本仓给 false）。
/// </para>
/// </remarks>
public static class PatternPortability
{
    /// <summary>量词的"无穷"（上游 <c>Infinity</c>）。</summary>
    private const int Infinite = -1;

    /// <summary>判断一条正则能不能原样写进 JSON Schema 的 <c>pattern</c>。</summary>
    /// <param name="pattern">插件声明的正则（<c>source</c> 与 <c>flags</c>）。</param>
    /// <returns>可移植返回 <see langword="true"/>。</returns>
    public static bool IsPortable(SchemaPattern pattern)
    {
        ArgumentNullException.ThrowIfNull(pattern);

        return IsPortable(pattern.Source, pattern.Flags);
    }

    /// <summary>判断一条正则能不能原样写进 JSON Schema 的 <c>pattern</c>。</summary>
    /// <param name="source">正则正文（不含斜杠）。</param>
    /// <param name="flags">标志；只允许空串与 <c>u</c>——其余标志（<c>i</c> / <c>g</c> / <c>m</c>…）
    /// 在 JSON Schema 的 <c>pattern</c> 里无法表达。</param>
    /// <returns>可移植返回 <see langword="true"/>。</returns>
    /// <remarks>
    /// <b>两个分支的判据不一样，别合并。</b> 带 <c>u</c> 时只要<b>解析得过</b>就算可移植；
    /// 不带 <c>u</c> 时还要额外满足两件事：① 两种解析（带 <c>u</c> / 不带 <c>u</c>）的
    /// 语法树<b>逐字节相同</b>（否则说明这条正则在两种语义下形状不同）；
    /// ② 每一个分支都不含"BMP 之外"或"能看见代理对中间点"的构造。
    /// </remarks>
    public static bool IsPortable(string source, string flags = "")
    {
        ArgumentNullException.ThrowIfNull(source);

        // `i` / `g` / `m` 这些在 JSON Schema 的 pattern 里根本没有对应物：
        // 它们会改变"哪些字符串算匹配"，而 pattern 关键字只有一个 source。
        if (flags.Length != 0 && !string.Equals(flags, "u", StringComparison.Ordinal))
        {
            return false;
        }

        PatternNode withFlag;
        try
        {
            withFlag = new Parser(source, unicode: true).Parse();
        }
        catch (PatternSyntaxException)
        {
            return false;
        }

        // 带 `u` 的正则与 JSON Schema 的语义一致，能解析就可以原样写出去。
        if (flags.Length != 0)
        {
            return true;
        }

        PatternNode withoutFlag;
        try
        {
            withoutFlag = new Parser(source, unicode: false).Parse();
        }
        catch (PatternSyntaxException)
        {
            return false;
        }

        return Signature(withoutFlag) == Signature(withFlag)
            && withoutFlag.Alternatives.TrueForAll(PortableAlternative);
    }

    // ── 上游 `portableAlternative` / `bmpOnly` / `broadSet` ──────────────

    /// <summary>一个分支里的每个元素都"不会看见代理对的中间点"。</summary>
    /// <param name="alternative">分支。</param>
    /// <returns>可移植返回 <see langword="true"/>。</returns>
    /// <remarks>
    /// <b>第一条是上游的一条特例，别当成"元素少所以简单"。</b>
    /// 孤零零一个 <c>.</c> / <c>\D</c> / <c>\S</c> / <c>\W</c> 问的是"存不存在这么一个字符"，
    /// 而"存在"这件事不受"一个码点还是两个码元"影响——所以它是可移植的，
    /// 尽管 <c>.</c> 本身过不了 <see cref="BmpOnly"/>。
    /// </remarks>
    private static bool PortableAlternative(AlternativeNode alternative)
    {
        if (alternative.Elements.Count == 1 && alternative.Elements.Exists(BroadSet))
        {
            return true;
        }

        var broadRepetitions = 0;

        // 词边界断言能"落在一个代理对的中间"，于是它旁边的宽集合就不安全了。
        var wordAssertion = alternative.Elements.Exists(element => element is AssertionNode { Kind: "word" });
        foreach (var element in alternative.Elements)
        {
            if (element is QuantifierNode quantifier
                && quantifier.Max == Infinite && quantifier.Min <= 1 && BroadSet(quantifier.Element))
            {
                // 只允许出现一次：两个宽集合就能各自吃掉半个代理对。
                if (wordAssertion || ++broadRepetitions != 1)
                {
                    return false;
                }

                continue;
            }

            if (!BmpOnly(element))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>能匹配"半个代理对"的字符集合（<c>.</c> 与取反的 <c>\d</c>/<c>\s</c>/<c>\w</c>）。</summary>
    private static bool BroadSet(Node node) => node is SetNode set
        && (string.Equals(set.Kind, "any", StringComparison.Ordinal)
            || ((string.Equals(set.Kind, "digit", StringComparison.Ordinal)
                || string.Equals(set.Kind, "space", StringComparison.Ordinal)
                || string.Equals(set.Kind, "word", StringComparison.Ordinal))
                && set.Negate));

    /// <summary>元素是否只涉及 BMP、且不含孤立代理。</summary>
    private static bool BmpOnly(Node node) => node switch
    {
        CharacterNode character => Bmp(character.Value),
        RangeNode range => Bmp(range.Min) && Bmp(range.Max) && (range.Max < 0xD800 || range.Min > 0xDFFF),
        ClassNode group => !group.Negate && group.Elements.TrueForAll(BmpOnly),
        SetNode set => !set.Negate
            && (string.Equals(set.Kind, "digit", StringComparison.Ordinal)
                || string.Equals(set.Kind, "space", StringComparison.Ordinal)
                || string.Equals(set.Kind, "word", StringComparison.Ordinal)),
        QuantifierNode quantifier => BmpOnly(quantifier.Element),
        AssertionNode assertion => assertion.Kind is "start" or "end" or "word",

        // 分组、反向引用、后行断言……上游这一支也是 `default: return false`：
        // 它们内部可能出现任意东西，静态看不出来。
        _ => false,
    };

    /// <summary>码点落在 BMP 且不是代理块。</summary>
    private static bool Bmp(int value) => value <= 0xFFFF && (value < 0xD800 || value > 0xDFFF);

    /// <summary>两条解析的语法树指纹（上游 <c>signature</c>：把 AST 序列化后比字符串）。</summary>
    private static string Signature(Node node)
    {
        var text = new StringBuilder();
        Append(text, node);
        return text.ToString();
    }

    private static void Append(StringBuilder text, Node node)
    {
        switch (node)
        {
            case PatternNode pattern:
                text.Append('P');
                foreach (var alternative in pattern.Alternatives)
                {
                    Append(text, alternative);
                    text.Append('|');
                }

                break;
            case AlternativeNode alternative:
                text.Append('A');
                foreach (var element in alternative.Elements)
                {
                    Append(text, element);
                    text.Append(',');
                }

                break;
            case CharacterNode character:
                text.Append(CultureInfo.InvariantCulture, $"C{character.Value:X}");
                break;
            case RangeNode range:
                text.Append(CultureInfo.InvariantCulture, $"R{range.Min:X}-{range.Max:X}");
                break;
            case SetNode set:
                text.Append(CultureInfo.InvariantCulture, $"S{set.Kind}{(set.Negate ? "!" : string.Empty)}");
                break;
            case ClassNode group:
                text.Append(CultureInfo.InvariantCulture, $"K{(group.Negate ? "!" : string.Empty)}");
                foreach (var element in group.Elements)
                {
                    Append(text, element);
                    text.Append(',');
                }

                break;
            case QuantifierNode quantifier:
                text.Append(CultureInfo.InvariantCulture, $"Q{quantifier.Min},{quantifier.Max},");
                Append(text, quantifier.Element);
                break;
            case AssertionNode assertion:
                text.Append(CultureInfo.InvariantCulture, $"T{assertion.Kind}{(assertion.Negate ? "!" : string.Empty)}");
                break;
            case GroupNode group:
                text.Append('G');
                foreach (var alternative in group.Alternatives)
                {
                    Append(text, alternative);
                    text.Append('|');
                }

                break;
            default:
                text.Append('?');
                break;
        }
    }

    // ── 自建的 ECMAScript 正则子集解析器（<c>C223</c>）───────────────────

    /// <summary>解析不过（语法错，或落在本仓判定不了的子集之外）。</summary>
    /// <remarks>
    /// <b>它是私有的、且只在 <see cref="IsPortable(string, string)"/> 里被吞掉。</b>
    /// 上游区分 <c>SyntaxError</c>（返回 false）与其他错误（上抛）；本解析器只会抛这一种，
    /// 于是"吞掉即可"与"只吞语法错"是同一件事。
    /// </remarks>
    private sealed class PatternSyntaxException(string message) : Exception(message);

    private abstract class Node;

    private sealed class PatternNode : Node
    {
        public List<AlternativeNode> Alternatives { get; } = [];
    }

    private sealed class AlternativeNode : Node
    {
        public List<Node> Elements { get; } = [];
    }

    private sealed class CharacterNode : Node
    {
        public int Value { get; init; }
    }

    private sealed class RangeNode : Node
    {
        public int Min { get; init; }

        public int Max { get; init; }
    }

    /// <summary><c>.</c> / <c>\d</c> / <c>\D</c> / <c>\s</c> / <c>\S</c> / <c>\w</c> / <c>\W</c>。</summary>
    private sealed class SetNode : Node
    {
        public string Kind { get; init; } = string.Empty;

        public bool Negate { get; init; }
    }

    private sealed class ClassNode : Node
    {
        public bool Negate { get; init; }

        public List<Node> Elements { get; } = [];
    }

    private sealed class QuantifierNode : Node
    {
        public int Min { get; init; }

        public int Max { get; init; }

        public Node Element { get; init; } = new CharacterNode();
    }

    /// <summary><c>^</c> / <c>$</c> / <c>\b</c> / <c>\B</c>。</summary>
    private sealed class AssertionNode : Node
    {
        public string Kind { get; init; } = string.Empty;

        public bool Negate { get; init; }
    }

    private sealed class GroupNode : Node
    {
        public List<AlternativeNode> Alternatives { get; } = [];
    }

    /// <summary>
    /// 一个只会往前走的递归下降解析器。
    /// </summary>
    /// <remarks>
    /// <b>输入先按"码点"或"码元"拍开，这是两种解析唯一的差别来源（除 <c>\u{…}</c> 之外）。</b>
    /// 带 <c>u</c> 时按码点走（<c>😀</c> 是一个元素），不带 <c>u</c> 时按 UTF-16 码元走
    /// （它是两个元素）——于是"同一个字面量在两种语义下形状不同"这件事不用额外判断，
    /// 它自己就会体现在指纹里。
    /// </remarks>
    private sealed class Parser(string source, bool unicode)
    {
        private readonly List<int> _codes = Flatten(source, unicode);
        private int _at;

        public PatternNode Parse()
        {
            var pattern = new PatternNode();
            pattern.Alternatives.Add(Alternative());
            while (!End && Current == '|')
            {
                _at++;
                pattern.Alternatives.Add(Alternative());
            }

            if (!End)
            {
                // 顶层能提前停下来的只有 `)`：括号没配对。
                throw Syntax("unmatched ')'");
            }

            return pattern;
        }

        /// <summary>把源码拍成码点（带 <c>u</c>）或码元（不带 <c>u</c>）序列。</summary>
        private static List<int> Flatten(string text, bool byCodePoint)
        {
            var codes = new List<int>(text.Length);
            for (var i = 0; i < text.Length; i++)
            {
                var unit = text[i];
                if (byCodePoint && char.IsHighSurrogate(unit) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                {
                    codes.Add(char.ConvertToUtf32(unit, text[i + 1]));
                    i++;
                }
                else
                {
                    codes.Add(unit);
                }
            }

            return codes;
        }

        private bool End => _at >= _codes.Count;

        private int Current => End ? -1 : _codes[_at];

        private AlternativeNode Alternative()
        {
            var node = new AlternativeNode();
            while (!End && Current != '|' && Current != ')')
            {
                node.Elements.Add(Term());
            }

            return node;
        }

        private Node Term()
        {
            var atom = Atom();
            if (!TryQuantifier(out var min, out var max))
            {
                return atom;
            }

            if (atom is AssertionNode)
            {
                throw Syntax("nothing to repeat");
            }

            return new QuantifierNode { Min = min, Max = max, Element = atom };
        }

        private bool TryQuantifier(out int min, out int max)
        {
            min = 0;
            max = 0;
            if (End)
            {
                return false;
            }

            switch (Current)
            {
                case '*':
                    _at++;
                    min = 0;
                    max = Infinite;
                    break;
                case '+':
                    _at++;
                    min = 1;
                    max = Infinite;
                    break;
                case '?':
                    _at++;
                    min = 0;
                    max = 1;
                    break;
                case '{':
                    {
                        _at++;
                        if (!TryDigits(out min))
                        {
                            throw Syntax("invalid quantifier");
                        }

                        if (Current == '}')
                        {
                            _at++;
                            max = min;
                            break;
                        }

                        if (Current != ',' || !TryUpperBound(min, out max))
                        {
                            throw Syntax("invalid quantifier");
                        }

                        break;
                    }

                default:
                    return false;
            }

            // 惰性量词（`*?` / `+?`）改的是"匹配多长"，不改"能不能匹配"，指纹里不体现。
            if (!End && Current == '?')
            {
                _at++;
            }

            return true;
        }

        private bool TryUpperBound(int min, out int max)
        {
            max = 0;
            _at++;
            if (Current == '}')
            {
                _at++;
                max = Infinite;
                return true;
            }

            if (!TryDigits(out max) || Current != '}')
            {
                return false;
            }

            _at++;
            if (max < min)
            {
                throw Syntax("numbers out of order in quantifier");
            }

            return true;
        }

        private bool TryDigits(out int value)
        {
            value = 0;
            var start = _at;
            while (!End && Current >= '0' && Current <= '9')
            {
                value = (value * 10) + (Current - '0');
                _at++;
            }

            return _at > start;
        }

        private Node Atom()
        {
            var code = Current;
            switch (code)
            {
                case '^':
                    _at++;
                    return new AssertionNode { Kind = "start" };
                case '$':
                    _at++;
                    return new AssertionNode { Kind = "end" };
                case '.':
                    _at++;
                    return new SetNode { Kind = "any" };
                case '\\':
                    _at++;
                    return Escape(inClass: false);
                case '(':
                    return Group();
                case '[':
                    return CharacterClass();
                case '*':
                case '+':
                case '?':
                    throw Syntax("nothing to repeat");
                case ']':
                case '}':
                    // ⚠️ 这里**不**实现"不带 `u` 时可以当字面量"那条 Annex B 宽容规则：
                    // 带 `u` 的解析先跑、语法错就直接返回 false，于是只有不带 `u` 才接受的构造
                    // 永远走不到下面那次解析——这条分支若照抄 Annex B 就是一段到不了的代码。
                    throw Syntax($"unexpected '{(char)code}'");
                default:
                    _at++;
                    return new CharacterNode { Value = code };
            }
        }

        private Node Group()
        {
            _at++;
            if (!End && Current == '?')
            {
                _at++;
                if (End || Current != ':')
                {
                    // 前瞻 / 后顾 / 命名分组：语法合法，但本仓不判它们的可移植性（`C223`）。
                    throw Syntax("unsupported group");
                }

                _at++;
            }

            var node = new GroupNode();
            node.Alternatives.Add(Alternative());
            while (!End && Current == '|')
            {
                _at++;
                node.Alternatives.Add(Alternative());
            }

            if (End || Current != ')')
            {
                throw Syntax("unterminated group");
            }

            _at++;
            return node;
        }

        private Node CharacterClass()
        {
            _at++;
            var negate = !End && Current == '^';
            if (negate)
            {
                _at++;
            }

            var node = new ClassNode { Negate = negate };
            while (!End && Current != ']')
            {
                var left = ClassAtom();
                if (!End && Current == '-' && _at + 1 < _codes.Count && _codes[_at + 1] != ']')
                {
                    _at++;
                    var right = ClassAtom();
                    if (left is not CharacterNode low || right is not CharacterNode high)
                    {
                        throw Syntax("invalid character class range");
                    }

                    if (high.Value < low.Value)
                    {
                        throw Syntax("range out of order in character class");
                    }

                    node.Elements.Add(new RangeNode { Min = low.Value, Max = high.Value });
                    continue;
                }

                node.Elements.Add(left);
            }

            if (End)
            {
                throw Syntax("unterminated character class");
            }

            _at++;
            return node;
        }

        private Node ClassAtom()
        {
            if (Current == '\\')
            {
                _at++;
                return Escape(inClass: true);
            }

            var code = Current;
            _at++;
            return new CharacterNode { Value = code };
        }

        private Node Escape(bool inClass)
        {
            if (End)
            {
                throw Syntax("trailing backslash");
            }

            var code = Current;
            switch (code)
            {
                case 'd':
                    _at++;
                    return new SetNode { Kind = "digit" };
                case 'D':
                    _at++;
                    return new SetNode { Kind = "digit", Negate = true };
                case 's':
                    _at++;
                    return new SetNode { Kind = "space" };
                case 'S':
                    _at++;
                    return new SetNode { Kind = "space", Negate = true };
                case 'w':
                    _at++;
                    return new SetNode { Kind = "word" };
                case 'W':
                    _at++;
                    return new SetNode { Kind = "word", Negate = true };
                case 'b':
                    _at++;

                    // 类里面 `\b` 是退格（U+0008），类外面是词边界——上游也是这个分岔。
                    return inClass ? new CharacterNode { Value = 0x08 } : new AssertionNode { Kind = "word" };
                case 'B':
                    if (inClass)
                    {
                        throw Syntax("invalid escape in character class");
                    }

                    _at++;
                    return new AssertionNode { Kind = "word", Negate = true };
                case 'f':
                    _at++;
                    return new CharacterNode { Value = 0x0C };
                case 'n':
                    _at++;
                    return new CharacterNode { Value = 0x0A };
                case 'r':
                    _at++;
                    return new CharacterNode { Value = 0x0D };
                case 't':
                    _at++;
                    return new CharacterNode { Value = 0x09 };
                case 'v':
                    _at++;
                    return new CharacterNode { Value = 0x0B };
                case 'c':
                    {
                        _at++;
                        if (End || !IsLetter(Current))
                        {
                            throw Syntax("invalid control escape");
                        }

                        var letter = Current;
                        _at++;
                        return new CharacterNode { Value = letter % 32 };
                    }

                case '0':
                    _at++;
                    if (!End && Current >= '0' && Current <= '9')
                    {
                        throw Syntax("octal escapes are not supported");
                    }

                    return new CharacterNode { Value = 0 };
                case 'x':
                    _at++;
                    return new CharacterNode { Value = Hex(2) };
                case 'u':
                    return UnicodeEscape();
                case 'p':
                case 'P':
                    // Unicode 属性转义：合法语法，但它的字符集本仓算不出来（`C223`）。
                    throw Syntax("unicode property escapes are not projected");
                case 'k':
                    throw Syntax("named backreferences are not projected");
                default:
                    if (code >= '1' && code <= '9')
                    {
                        throw Syntax("backreferences are not projected");
                    }

                    // 恒等转义：带 `u` 时只允许语法字符与 `/`（类里还允许 `-`）。
                    if (unicode && !IsSyntaxCharacter(code) && code != '/' && !(inClass && code == '-'))
                    {
                        throw Syntax("invalid identity escape");
                    }

                    _at++;
                    return new CharacterNode { Value = code };
            }
        }

        private Node UnicodeEscape()
        {
            _at++;
            if (!End && Current == '{')
            {
                // ⚠️ 不带 `u` 时 `\u{…}` **不是语法错**（Node 实测 `/a\u{1F600}/` 照样解析得过），
                // 而是被 Annex B 解释成了别的东西——字面量 `u` 加一串字符。两种解释的接受集不同，
                // 本仓不实现那套解释，直接判不可移植（与上游的结论一致，路径不同）。
                if (!unicode)
                {
                    throw Syntax("braced code point escapes mean something else without the u flag");
                }

                _at++;
                var value = 0;
                var digits = 0;
                while (!End && Current != '}')
                {
                    value = (value * 16) + HexDigit();
                    digits++;
                    if (value > 0x10FFFF)
                    {
                        throw Syntax("code point out of range");
                    }
                }

                if (End || digits == 0)
                {
                    throw Syntax("invalid code point escape");
                }

                _at++;
                return new CharacterNode { Value = value };
            }

            var high = Hex(4);

            // 带 `u` 时相邻的一对代理转义合成一个码点（与"源码里的字面量"同一个规则）。
            if (unicode && high >= 0xD800 && high <= 0xDBFF)
            {
                var saved = _at;
                if (_at + 1 < _codes.Count && _codes[_at] == '\\' && _codes[_at + 1] == 'u')
                {
                    _at += 2;
                    try
                    {
                        var low = Hex(4);
                        if (low >= 0xDC00 && low <= 0xDFFF)
                        {
                            return new CharacterNode { Value = char.ConvertToUtf32((char)high, (char)low) };
                        }
                    }
                    catch (PatternSyntaxException)
                    {
                        // 后面不是合法的 `\uXXXX`：退回去，把 `\uXXXX` 当孤立代理处理。
                    }

                    _at = saved;
                }
            }

            return new CharacterNode { Value = high };
        }

        private int Hex(int count)
        {
            var value = 0;
            for (var i = 0; i < count; i++)
            {
                value = (value * 16) + HexDigit();
            }

            return value;
        }

        private int HexDigit()
        {
            if (End)
            {
                throw Syntax("incomplete escape");
            }

            var code = Current;
            var digit = code >= '0' && code <= '9' ? code - '0'
                : code >= 'a' && code <= 'f' ? code - 'a' + 10
                : code >= 'A' && code <= 'F' ? code - 'A' + 10
                : -1;
            if (digit < 0)
            {
                throw Syntax("invalid hexadecimal digit");
            }

            _at++;
            return digit;
        }

        private static bool IsLetter(int code) =>
            (code >= 'A' && code <= 'Z') || (code >= 'a' && code <= 'z');

        private static bool IsSyntaxCharacter(int code) => code is '^' or '$' or '\\' or '.' or '*'
            or '+' or '?' or '(' or ')' or '[' or ']' or '{' or '}' or '|';

        private static PatternSyntaxException Syntax(string message) => new(message);
    }
}
