namespace Dsh.Infra.Tests;

/// <summary>
/// 凭据引用与凭据键的语法（上游
/// <c>packages/credentials/credentials/src/index.ts</c>；判据
/// <c>tests/credentials.spec.ts</c> 的前 3 条纯函数档）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 本片只落 3 条一对一判据。</b> 同文件另 4 条（<c>mounts as ctx.credentials...</c>、
/// <c>treats an empty stored value as absent</c>、<c>stores through set, removes through unset</c>、
/// <c>rejects an empty set and keeps an absent unset silent</c>、<c>removes the service with its fiber</c>）
/// 依赖 <c>Context</c> ＋ <c>Credentials</c> 服务本体 ⇒ **留后，本片不声明它们的后果**。
/// </para>
/// <para>
/// <b>⚠️ 形状差（§198）：</b> 上游 <c>toThrow(TypeError)</c> → 本仓
/// <see cref="ArgumentException"/>（C# 惯例）；品牌类型 <c>Branded&lt;'CredentialRef'&gt;</c> →
/// 只由 <see cref="CredentialGrammar.Ref"/> 构造的 <c>readonly struct</c>。
/// 判据的观察点是**语法是否被接受**，不是品牌的运行时表示。
/// </para>
/// </remarks>
public sealed class CredentialGrammarTests
{
    /// <summary>一比一 <c>:14</c>：接受 POSIX shell 标识符形状。</summary>
    [Fact]
    public void BrandsPosixShellIdentifiers()
    {
        Assert.Equal("DEEPSEEK_API_KEY", CredentialGrammar.Ref("DEEPSEEK_API_KEY").Value);
        Assert.Equal("_private", CredentialGrammar.Ref("_private").Value);
        Assert.Equal("lower_case9", CredentialGrammar.Ref("lower_case9").Value);
    }

    /// <summary>一比一 <c>:20</c>：拒绝其他一切形状。</summary>
    [Fact]
    public void RejectsEveryOtherShape()
    {
        foreach (var invalid in new[] { string.Empty, "9LEADING", "WITH-DASH", "WITH SPACE", "ns:key" })
        {
            Assert.Throws<ArgumentException>(() => CredentialGrammar.Ref(invalid));
        }
    }

    /// <summary>一比一 <c>:28</c>：回答 <c>credentialKey</c> 会不会接受这个段。</summary>
    /// <remarks>
    /// 上游那两档注释点明了这条判据的用途：**任意设置字典键可能长成的形状——而记录 id 不行**——
    /// 消费者在这里问，而不是从抛错里学。
    /// </remarks>
    [Fact]
    public void AnswersWhetherCredentialKeyWouldAcceptTheSegment()
    {
        foreach (var valid in new[] { "llm-pi-ai", "openai-codex", "a", "z9" })
        {
            Assert.True(CredentialGrammar.IsKeySegment(valid), $"should accept: {valid}");
        }

        // 任意设置字典键可能长成的形状：一个消费者在这里问，而不是从抛错里学。
        // ⚠️ `a_b` 这一档是**补的**：上游那 6 档里没有「小写开头但含下划线」的串，
        // 于是「键段后续字符类里混进下划线」这个变异完全不可观测。补它是同一观察点的
        // 另一半后果（`My_Proxy` 被拒是因为大写，`a_b` 被拒才是因为下划线）。
        foreach (var invalid in new[] { string.Empty, "My_Proxy", "z.ai", "UPPER", "9leading", "a/b", "a_b" })
        {
            Assert.False(CredentialGrammar.IsKeySegment(invalid), $"should reject: {invalid}");
        }
    }

    /// <summary>
    /// 甲：两个语法**故意不相交**——引用的合法形状里有键段不合法的，反之亦然。
    /// </summary>
    /// <remarks>
    /// <b>这是上游注释里点明、但没有判据的设计意图</b>（<c>keeps this grammar disjoint from
    /// CredentialRef, so the two key...</c>）。落地它是因为：一旦有人把两个正则写成同一个，
    /// 「引用」与「键」就会互相接受，而 <c>/</c> 也就不再是可靠的分隔符。
    /// </remarks>
    [Fact]
    public void TheTwoGrammarsAreDeliberatelyDisjoint()
    {
        // 合法引用、不是合法键段（大写与下划线）。
        Assert.True(CredentialGrammar.IsReferenceName("DEEPSEEK_API_KEY"));
        Assert.False(CredentialGrammar.IsKeySegment("DEEPSEEK_API_KEY"));

        // 合法键段、不是合法引用（连字符）。
        Assert.True(CredentialGrammar.IsKeySegment("llm-pi-ai"));
        Assert.False(CredentialGrammar.IsReferenceName("llm-pi-ai"));

        // 两边都合法的只有「小写字母开头、仅小写字母与数字」。
        Assert.True(CredentialGrammar.IsReferenceName("openai"));
        Assert.True(CredentialGrammar.IsKeySegment("openai"));
    }

    /// <summary>
    /// 乙：<see cref="CredentialGrammar.IsReferenceName"/> 与
    /// <see cref="CredentialGrammar.Ref"/> **必须给出同一个答案**（上游明写「true when
    /// credentialRef would accept it」）。
    /// </summary>
    /// <remarks>
    /// <b>这条钉的是两个函数之间的契约一致性。</b> 一旦有人只改其中一侧，
    /// 消费者问「能不能当引用」得到的答案就会与实际调用 <c>Ref</c> 的结果分岔——
    /// 而那种分岔的表现是「探测说可以、真用却抛」。
    /// </remarks>
    [Fact]
    public void IsReferenceNameAgreesWithRefOnEveryShape()
    {
        var probes = new[]
        {
            "DEEPSEEK_API_KEY", "_private", "lower_case9", "openai", "A1",
            string.Empty, "9LEADING", "WITH-DASH", "WITH SPACE", "ns:key", "a.b", "a/b",
            "a\n", "a ", " a", "ünïcode",
        };

        foreach (var probe in probes)
        {
            var accepts = true;
            try
            {
                _ = CredentialGrammar.Ref(probe);
            }
            catch (ArgumentException)
            {
                accepts = false;
            }

            Assert.Equal(accepts, CredentialGrammar.IsReferenceName(probe));
        }
    }

    /// <summary>
    /// 丙：键构造与拆分往返——<c>scope/id</c> 两段都能原样取回，且斜杠是唯一的分隔符。
    /// </summary>
    /// <remarks>
    /// 上游 <c>credentialKeyScope</c> 的注释说「两个构造器都校验过两段，所以这里的切分
    /// 不可能切短」——但它**没有判据**。落地它的意义是：键段语法禁掉了 <c>/</c>，
    /// 于是「第一个斜杠」就一定是分隔符，round-trip 必须成立。
    /// </remarks>
    [Fact]
    public void KeyRoundTripsBothSegments()
    {
        var key = CredentialGrammar.Key("llm-pi-ai", "openai-codex");

        Assert.Equal("llm-pi-ai/openai-codex", key.Value);
        Assert.Equal("llm-pi-ai", CredentialGrammar.KeyScope(key));
        Assert.Equal("openai-codex", CredentialGrammar.KeyId(key));

        // 含连字符的段都合法，且斜杠只出现一次。
        Assert.Equal(1, key.Value.Count(c => c == '/'));
    }

    /// <summary>丁：任一段非法则 <see cref="CredentialGrammar.Key"/> 抛错，且两段都被校验。</summary>
    /// <remarks>
    /// <b>「两段都被校验」是这条的重点。</b> 只校验第一段是很容易写出的 bug，
    /// 而它的表现是「前半段拦住、后半段放过去」。
    /// </remarks>
    [Fact]
    public void KeyRejectsAnInvalidSegmentOnEitherSide()
    {
        Assert.Throws<ArgumentException>(() => CredentialGrammar.Key("UPPER", "ok"));
        Assert.Throws<ArgumentException>(() => CredentialGrammar.Key("ok", "UPPER"));
        Assert.Throws<ArgumentException>(() => CredentialGrammar.Key(string.Empty, "ok"));
        Assert.Throws<ArgumentException>(() => CredentialGrammar.Key("ok", string.Empty));
        Assert.Throws<ArgumentException>(() => CredentialGrammar.Key("a/b", "ok"));
        Assert.Throws<ArgumentException>(() => CredentialGrammar.Key("ok", "a/b"));
    }

    /// <summary>
    /// 戊：两个正则都不许放行**带尾随换行**的名字。
    /// </summary>
    /// <remarks>
    /// <b>⚠️ 这条是本仓必须显式钉的跨语言差异（§461 的同一个坑）。</b>
    /// 上游 <c>/^…$/</c> 在 JS（无 <c>m</c> 标志）里 <c>$</c> 只匹配真正末尾；
    /// 而 **.NET 的 <c>$</c> 还会匹配「末尾换行之前」** ⇒ 若不改成 <c>\z</c>，
    /// <c>"ABC\n"</c> 会被静默当成合法引用。
    /// </remarks>
    [Fact]
    public void NeitherGrammarAcceptsATrailingNewline()
    {
        foreach (var suffixed in new[] { "ABC\n", "abc\n", "abc\r\n", "A\t", "a " })
        {
            Assert.False(CredentialGrammar.IsReferenceName(suffixed), $"ref should reject: {suffixed}");
            Assert.False(CredentialGrammar.IsKeySegment(suffixed), $"segment should reject: {suffixed}");
        }

        Assert.Throws<ArgumentException>(() => CredentialGrammar.Ref("ABC\n"));
        Assert.Throws<ArgumentException>(() => CredentialGrammar.Key("abc\n", "ok"));
    }
}
