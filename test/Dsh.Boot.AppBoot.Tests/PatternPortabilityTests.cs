namespace Dsh.Boot.AppBoot.Tests;

using Dsh.Schema;

/// <summary>
/// <see cref="PatternPortability"/> 的判据。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 上游对这一片一条用例都没有。</b> <c>config-schema.spec.ts</c> 601 行里
/// <c>pattern</c> 一次都没出现，<c>dump-config-schema.expected.e2e.ts</c> 420 行里也没有——
/// 上游的 <c>pattern.ts</c>（62 行）只被真进程间接着跑。所以下面<b>每一条期望值都是从
/// <c>pattern.ts</c> 的算法反推出来的</b>，不是从本仓实现读出来的；
/// 反推过程写进每条的备注里，便于日后对照。
/// </para>
/// <para>
/// <b>三条"分岔"是这个函数的全部内容，判据要各自钉住两侧：</b>
/// <list type="number">
/// <item><description>标志位：<c>u</c> 与空串之外的标志一律不可移植（<c>i</c> 改的是"哪些字符串算匹配"，
/// 而 JSON Schema 的 <c>pattern</c> 只有一个 source 可用）。</description></item>
/// <item><description>带 <c>u</c> 时<b>解析得过就算可移植</b>；不带 <c>u</c> 时还要<b>两种解析的语法树相同</b>
/// ＋ <b>每个分支都不含 BMP 之外的构造</b>。所以同一条正则在两种标志下结论可以相反
/// （<c>(a)</c>：带 <c>u</c> 是可移植，不带就不是）。</description></item>
/// <item><description>孤零零一个"宽集合"（<c>.</c> / <c>\D</c> / <c>\S</c> / <c>\W</c>）问的是
/// "存不存在这么一个字符"，不受码元/码点之分影响 ⇒ 可移植；但同一个 <c>.</c>
/// 一旦带上别的元素（<c>^.$</c>）就不可移植。</description></item>
/// </list>
/// </para>
/// <para>
/// <b>拿不准的一律往"不可移植"倒</b>（<see cref="PatternPortability"/> 的类备注）。
/// 下面有三条期望值与上游不同（属性转义、命名分组、反向引用），
/// 那是 <c>C223</c> 登记的代价，每条都在备注里标了"上游会给什么"。
/// </para>
/// </remarks>
public class PatternPortabilityTests
{
    /// <summary>标志位不是空串也不是 <c>u</c> 时，一律不可移植。</summary>
    /// <param name="flags">标志。</param>
    /// <remarks>
    /// <b>三个标志各一行，不是一条用例。</b> 上游那句是 <c>flags !== '' &amp;&amp; flags !== 'u'</c>：
    /// <c>i</c>（大小写）与 <c>m</c>（多行）都会改变匹配集，<c>g</c> 则根本不影响匹配——
    /// 但上游对 <c>g</c> 同样返回 false，因为它没法在 <c>pattern</c> 关键字里表达。
    /// 只测 <c>i</c> 的话，"只挡了 <c>i</c>"的实现也能绿。
    /// </remarks>
    [Theory]
    [InlineData("i")]
    [InlineData("g")]
    [InlineData("m")]
    public void RejectsFlagsThatJsonSchemaPatternsCannotExpress(string flags)
    {
        Assert.False(PatternPortability.IsPortable("^abc$", flags));
    }

    /// <summary>普通字面量与字符类：可移植。</summary>
    /// <param name="source">正则正文。</param>
    /// <remarks>
    /// 四行分别覆盖：纯字面量、字符类区间、带量词的字符类、词边界＋数字。
    /// 它们的共同点是"每个元素都只涉及 BMP 且不含孤立代理"——
    /// <c>portableAlternative</c> 逐元素 <c>bmpOnly</c> 通过。
    /// </remarks>
    [Theory]
    [InlineData("^abc$")]
    [InlineData("[a-z]")]
    [InlineData("[a-z0-9_]+")]
    [InlineData(@"^\w+$")]
    public void AcceptsOrdinaryBmpPatterns(string source)
    {
        Assert.True(PatternPortability.IsPortable(source));
    }

    /// <summary>孤零零一个宽集合是可移植的，同一个宽集合带上别的元素就不是。</summary>
    /// <remarks>
    /// <para>
    /// <b>这是 <c>portableAlternative</c> 第一条特例的两侧，必须成对钉。</b>
    /// 一个元素且它是宽集合时上游直接 <c>return true</c>——理由写在备注里：
    /// "A lone, unanchored broad set asks only whether a matching character exists"，
    /// "存在"不受"一个码点还是两个码元"影响。
    /// </para>
    /// <para>
    /// 而 <c>^.$</c> 有三个元素，走不到那条捷径，于是 <c>.</c> 要过 <c>bmpOnly</c>，
    /// 而 <c>bmpOnly</c> 对 <c>CharacterSet</c> 只认 <c>digit</c>/<c>space</c>/<c>word</c>
    /// （且不取反），<c>any</c> 落到 <c>default: return false</c>。
    /// 只测 <c>.*</c> 的话，"没有那条捷径"的实现也能绿——因为 <c>.*</c> 还能靠
    /// 宽集合量词那条路通过。
    /// </para>
    /// </remarks>
    [Fact]
    public void DistinguishesALoneBroadSetFromTheSameSetBesideOtherElements()
    {
        Assert.True(PatternPortability.IsPortable("."));
        Assert.False(PatternPortability.IsPortable("^.$"));

        // 同一条理由的另一侧：带量词的宽集合走的是另一条路（max=Infinity 且 min≤1）。
        Assert.True(PatternPortability.IsPortable(@"\D"));
        Assert.True(PatternPortability.IsPortable(@"^.*$"));
    }

    /// <summary>宽集合的量词只允许出现一次，且不能与词边界断言同处一个分支。</summary>
    /// <remarks>
    /// 上游：<c>return !wordAssertion &amp;&amp; ++broadRepetitions === 1</c>。
    /// 两个宽集合能各自吃掉半个代理对；词边界断言能落在一个代理对的中间。
    /// 两行是<b>两个独立的理由</b>，删掉任何一个判断都会有另一条仍然红——
    /// 所以两条都要写，否则判据只钉住了最弱的那半。
    /// </remarks>
    [Fact]
    public void AllowsAtMostOneBroadRepetitionAndForbidsItBesideAWordAssertion()
    {
        Assert.False(PatternPortability.IsPortable(@"\D*\W*"));
        Assert.False(PatternPortability.IsPortable(@"\b\D*"));

        // 对照：只出现一次、且没有词边界时是可移植的。
        Assert.True(PatternPortability.IsPortable(@"\D*"));
    }

    /// <summary>取反的字符类不可移植：它把"半个代理对"也收进来了。</summary>
    [Fact]
    public void RejectsNegatedCharacterClasses()
    {
        Assert.False(PatternPortability.IsPortable("[^a]"));
        Assert.False(PatternPortability.IsPortable("^[^a]+$"));

        // 对照：不取反的同一个类是可移植的。
        Assert.True(PatternPortability.IsPortable("[a]"));
    }

    /// <summary>跨过代理块 <c>U+D800..U+DFFF</c> 的区间不可移植，即使两个端点本身都在 BMP 里。</summary>
    /// <remarks>
    /// <b>这条是 <c>bmpOnly(CharacterClassRange)</c> 里那个额外条件的唯一落点。</b>
    /// 上游：<c>(node.max.value &lt; 0xd800 || node.min.value &gt; 0xdfff)</c>。
    /// 端点检查（<c>bmpOnly(min) &amp;&amp; bmpOnly(max)</c>）挡不住这种区间——
    /// 两端都在 BMP、中间却跨了代理块。少了那半句，这条用例就会绿。
    /// </remarks>
    [Fact]
    public void RejectsARangeThatSpansTheSurrogateBlock()
    {
        Assert.False(PatternPortability.IsPortable(@"[\uD700-\uE000]"));
        Assert.False(PatternPortability.IsPortable(@"[\uD800-\uDFFF]"));

        // 对照：整个区间都在代理块之下／之上时是可移植的。
        Assert.True(PatternPortability.IsPortable(@"[\u0000-\uD7FF]"));
    }

    /// <summary>分组不可移植，但<b>带 <c>u</c> 标志时同一个分组是可移植的</b>。</summary>
    /// <remarks>
    /// <b>两个标志两种结论，这条用例存在的理由就是钉住这个不对称。</b>
    /// 不带 <c>u</c>：<c>bmpOnly</c> 不认识分组（<c>default: return false</c>）⇒ false。
    /// 带 <c>u</c>：上游在解析成功后直接 <c>return true</c>，根本不走 <c>portableAlternative</c> ⇒ true。
    /// 只写不带 <c>u</c> 那一行的话，"删掉 <c>if (flags === 'u') return true</c>"的实现照样绿。
    /// </remarks>
    [Fact]
    public void TrustsAnyParsablePatternThatAlreadyCarriesTheUnicodeFlag()
    {
        Assert.False(PatternPortability.IsPortable("(a|b)"));
        Assert.True(PatternPortability.IsPortable("(a|b)", "u"));
    }

    /// <summary>星文平面（astral）字符：两种解析的语法树不同，于是不可移植。</summary>
    /// <remarks>
    /// <para>
    /// <b>这是 <c>signature(native) === signature(unicode)</c> 那半句的唯一落点。</b>
    /// 源码里的 <c>😀</c> 不带 <c>u</c> 时是<b>两个</b>字符（高低代理各一），
    /// 带 <c>u</c> 时是<b>一个</b>码点；两种解析的语法树自然不同 ⇒ false。
    /// </para>
    /// <para>
    /// 两行覆盖两个来源：源码里的<b>字面量</b>与显式写的 <c>\uXXXX</c> 代理对
    /// （后者在带 <c>u</c> 时会被合成一个码点——这是"同一个 <see cref="string"/>
    /// 在两种语义下形状不同"的另一条路）。
    /// </para>
    /// </remarks>
    [Fact]
    public void RejectsAstralCharactersWhoseShapeDiffersBetweenTheTwoParses()
    {
        Assert.False(PatternPortability.IsPortable("\U0001F600"));
        Assert.False(PatternPortability.IsPortable(@"\uD83D\uDE00"));

        Assert.False(PatternPortability.IsPortable(@"\uD83D"));

        // 对照：带 `u` 时两者形状一致（都是一个码点），于是可移植。
        Assert.True(PatternPortability.IsPortable("\U0001F600", "u"));
        Assert.True(PatternPortability.IsPortable(@"\uD83D\uDE00", "u"));

        // 再一条对照：纯 BMP 的字面量在两种解析下形状相同，靠的不是这条捷径。
        Assert.True(PatternPortability.IsPortable("a"));
    }

    /// <summary><c>\u{…}</c> 码点转义：只有带 <c>u</c> 才是码点转义。</summary>
    /// <remarks>
    /// <c>\u{1F600}</c> 在不带 <c>u</c> 的 ECMAScript 里是另一回事（Annex B 把它读成
    /// <c>u</c> 重复若干次），与 JSON Schema 的语义不同 ⇒ 判不可移植。
    /// 本仓不做 Annex B 那套解释，直接判"解析不过"，结论与上游一致。
    /// </remarks>
    [Fact]
    public void TreatsBracedCodePointEscapesAsUnicodeOnly()
    {
        Assert.True(PatternPortability.IsPortable(@"\u{1F600}", "u"));
        Assert.False(PatternPortability.IsPortable(@"\u{1F600}"));
    }

    /// <summary>语法错的正则不可移植（而不是抛出去）。</summary>
    /// <param name="source">正则正文。</param>
    /// <remarks>
    /// 上游 <c>catch</c> 到 <c>SyntaxError</c> 时返回 <c>false</c>：插件写错正则不该让
    /// schema 转储整份崩掉，而是降级成一条 limitation。四行覆盖四种不同的语法错：
    /// 括号没关、类没关、量词区间反了、恒等转义在带 <c>u</c> 时不合法。
    /// </remarks>
    [Theory]
    [InlineData("(")]
    [InlineData("[a")]
    [InlineData("a{2,1}")]
    [InlineData(@"\a", "u")]
    public void ReportsUnparsablePatternsAsNotPortable(string source, string flags = "")
    {
        Assert.False(PatternPortability.IsPortable(source, flags));
    }

    /// <summary>本仓判定不了的构造：一律判不可移植（<c>C223</c> 的代价）。</summary>
    /// <param name="source">正则正文。</param>
    /// <remarks>
    /// <para>
    /// <b>这三条的期望值与上游不同，是已知的、登记过的差别。</b>
    /// <list type="bullet">
    /// <item><description>Unicode 属性转义 <c>\p{L}</c>：上游带 <c>u</c> 时返回 <c>true</c>
    /// （它只要解析得过就信），本仓算不出 <c>\p{L}</c> 的字符集，判 <c>false</c>。</description></item>
    /// <item><description>反向引用 <c>(a)\1</c>：上游能解析，但 <c>bmpOnly</c> 不认识它
    /// （<c>default: false</c>）⇒ 也是 <c>false</c>。<b>结论相同，路径不同。</b></description></item>
    /// <item><description>命名分组 <c>(?&lt;x&gt;a)</c>：上游能解析，<c>bmpOnly</c> 同样给 <c>false</c>。</description></item>
    /// </list>
    /// </para>
    /// <para>
    /// 三条都往"不可移植"倒——这是有意的：多一条 limitation 用户看得到，
    /// 而"声称可移植其实不是"会产出一份会说谎的 schema。
    /// </para>
    /// </remarks>
    [Theory]
    [InlineData(@"\p{L}", "u")]
    [InlineData(@"(a)\1")]
    [InlineData("(?<x>a)")]
    public void FallsBackToNotPortableForConstructsThisPortCannotJudge(string source, string flags = "")
    {
        Assert.False(PatternPortability.IsPortable(source, flags));
    }

    /// <summary>惰性量词与 <c>{n,m}</c> 不影响可移植性判定。</summary>
    /// <remarks>
    /// 惰性（<c>?</c>）改的是"匹配多长"，<c>{n,m}</c> 改的是"重复几次"——
    /// 都<b>不改"哪些字符串算匹配"</b>。上游在 <c>bmpOnly(Quantifier)</c> 里只看
    /// <c>element</c>，也就是这个理由。这条用例是防止后来有人把 <c>Max == Infinite</c>
    /// 那个判断误写成"所有量词都要检查"。
    /// </remarks>
    [Fact]
    public void IgnoresQuantifierBoundsThatDoNotChangeTheAcceptedSet()
    {
        Assert.True(PatternPortability.IsPortable("a{2,3}"));
        Assert.True(PatternPortability.IsPortable("a{2,3}?"));
        Assert.True(PatternPortability.IsPortable("a{2,}"));
        Assert.True(PatternPortability.IsPortable("^a*$"));
    }

    /// <summary>空正则与只有一个断言的正则都是可移植的。</summary>
    /// <remarks>
    /// <b>空正则走的是"分支里没有元素"，不是"分支里有一个空元素"。</b>
    /// 上游 <c>alternative.elements.every(...)</c> 对空数组返回 <c>true</c>；
    /// 本仓 <c>TrueForAll</c> 同样。这条用例钉的是"不要把它当成畸形输入拒掉"——
    /// 空 pattern 在 schema 里就是"不过滤"。
    /// </remarks>
    [Fact]
    public void AcceptsEmptyAndAssertionOnlyPatterns()
    {
        Assert.True(PatternPortability.IsPortable(string.Empty));
        Assert.True(PatternPortability.IsPortable("^"));
        Assert.True(PatternPortability.IsPortable(@"^\b$"));
    }

    /// <summary>只有不带 <c>u</c> 才合法的构造<b>仍然</b>不可移植：带 <c>u</c> 的那次解析先跑。</summary>
    /// <param name="source">正则正文。</param>
    /// <remarks>
    /// <para>
    /// <b>这条用例一开始被我写反了</b>（原以为不带 <c>u</c> 时 <c>a{</c> 能当字面量 ⇒ 可移植）。
    /// 拿 Node 实测一遍才看清：<c>/a{/u</c>、<c>/]/u</c>、<c>/}/u</c> 全是 <c>SyntaxError</c>，
    /// 而不带 <c>u</c> 的三个都解析得过（Annex B 的宽容规则）。
    /// 关键是<b>顺序</b>——上游先做带 <c>u</c> 的解析，语法错当场 <c>return false</c>，
    /// 根本轮不到后面那次解析与指纹比较。所以"只有不带 <c>u</c> 才接受"的构造
    /// <b>一律</b>不可移植，与传进来的标志无关。
    /// </para>
    /// <para>
    /// <b>推论（写进实现的注释里了）</b>：既然如此，"不带 <c>u</c> 时 <c>{</c> 当字面量"
    /// 这条 Annex B 分支在实现里是<b>永远到不了</b>的——照抄它只会多一段死代码。
    /// </para>
    /// </remarks>
    [Theory]
    [InlineData("a{")]
    [InlineData("]")]
    [InlineData("}")]
    public void ReportsSyntaxErrorsAsNotPortableWhateverTheFlagSays(string source)
    {
        Assert.False(PatternPortability.IsPortable(source));
        Assert.False(PatternPortability.IsPortable(source, "u"));
    }

    /// <summary><see cref="SchemaPattern"/> 那个重载读的是 <c>Source</c> 与 <c>Flags</c>，不是字面量。</summary>
    /// <remarks>
    /// <b>这条判的是"适配层"而不是算法。</b> 插件的正则存在
    /// <see cref="SchemaPattern"/> 里（上游把 <c>RegExp</c> 拍平成 <c>{source, flags}</c>），
    /// 投影时读的是那两个字段。只测字符串重载的话，"重载读错了字段"永远不会被发现——
    /// 而那正是上游 <c>meta.pattern</c> 的形状。
    /// </remarks>
    [Fact]
    public void ReadsTheSourceAndFlagsOffTheSchemaPattern()
    {
        Assert.True(PatternPortability.IsPortable(new SchemaPattern(@"\u{1F600}", "u")));
        Assert.False(PatternPortability.IsPortable(new SchemaPattern(@"\u{1F600}")));
        Assert.False(PatternPortability.IsPortable(new SchemaPattern("^abc$", "i")));
    }
}
