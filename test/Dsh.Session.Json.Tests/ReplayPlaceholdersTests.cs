namespace Dsh.Session.Json.Tests;

using Dsh.Ai;
using Dsh.Session.Json;

/// <summary>
/// 回放脚本占位符解析的判据（§622）。
/// </summary>
/// <remarks>
/// <para>
/// <b>它为什么需要：</b>有些脚本参数静态文件写不出来——比如模型必须回显的那个随机目标 id。
/// 占位符让脚本在重放时去活请求里把值捞出来。
/// </para>
/// <para>
/// <b>这组判据的重心在三条非平凡规则上</b>：最后匹配胜出／捕获组优先／
/// 连续 <c>}</c> 的定界。三条都"看起来可以随便实现"，
/// 而随便实现的版本会在真实数据上错得很安静。
/// </para>
/// </remarks>
public sealed class ReplayPlaceholdersTests
{
    private static UserMessage Asked(string text) =>
        new(new MessageId("u1"), [new TextBlock(text)], new UserMessageSource());

    private static TextDeltaChunk Text(string text) => new(0, text);

    private static IReadOnlyList<StreamChunk> Run(string text) =>
        ReplayPlaceholders.Resolve([Text(text)], ReplayPlaceholders.CollectCorpus([Asked("x")]));

    [Fact]
    public void APlaceholderIsReplacedByIdentityPattern()
    {
        var corpus = ReplayPlaceholders.CollectCorpus([Asked("goal g-1234 began")]);

        var entry = ReplayPlaceholders.Resolve([Text("{{fromRequest:g-[0-9]+}}")], corpus);

        Assert.Equal("g-1234", Assert.IsType<TextDeltaChunk>(entry[0]).Text);
    }

    [Fact]
    public void TheLastMatchWinsNotTheFirst()
    {
        // ⚠️ **本片最要紧的一条。** 同一个 id 可能在很早的轮次出现过、在最近的请求里又出现。
        //    重放要的是**最近那次**（模型刚刚看到的）。取第一个会在多轮会话里拿到过期的值。
        var corpus = ReplayPlaceholders.CollectCorpus(
            [Asked("old g-1111 here"), Asked("new g-2222 here")]);

        var entry = ReplayPlaceholders.Resolve([Text("{{fromRequest:g-[0-9]+}}")], corpus);

        Assert.Equal("g-2222", Assert.IsType<TextDeltaChunk>(entry[0]).Text);
    }

    [Fact]
    public void TheFirstCaptureGroupWinsOverTheWholeMatch()
    {
        // ⚠️ 有捕获组就取第一组。这让"从一段已知文本里抠出一个值"成为可能，
        //    而不必让模式本身只匹配那个值。
        // ⚠️ 模式里的 `(` `)` 是**分组符号**，不是字面量——所以语料写 `id=g-9999;`。
        //    这一条正好体现"组优先于整段"：整段匹配是 `id=g-9999;`，组 1 是 `g-9999`，
        //    而替换进去的必须是组 1。
        var corpus = ReplayPlaceholders.CollectCorpus([Asked("id=g-9999;")]);

        var entry = ReplayPlaceholders.Resolve([Text("{{fromRequest:id=(g-[0-9]+);}}")], corpus);

        Assert.Equal("g-9999", Assert.IsType<TextDeltaChunk>(entry[0]).Text);
    }

    [Fact]
    public void ABraceQuantifierDoesNotTruncateThePattern()
    {
        // ⚠️ **第二条最要紧的。** 模式以花括号量词结尾时，`[0-9a-f]{4}}` 里
        //    连续的 `}}}` 中**最后两个**才是占位符结尾。
        //    按"第一个 `}}`" 找会切出 `[0-9a-f]{`，那是一个非法正则——
        //    而失败信息会说"模式非法"，**根本看不出是定界切错了**。
        var corpus = ReplayPlaceholders.CollectCorpus([Asked("hash deadbeef ok")]);

        var entry = ReplayPlaceholders.Resolve([Text("{{fromRequest:[0-9a-f]{4}}}")], corpus);

        // 最后匹配是 "beef"（deadbeef 里的尾巴）。
        Assert.Equal("beef", Assert.IsType<TextDeltaChunk>(entry[0]).Text);
    }

    [Fact]
    public void SeveralPlaceholdersInOneStringAllResolve()
    {
        var corpus = ReplayPlaceholders.CollectCorpus([Asked("a=1 b=2")]);

        var entry = ReplayPlaceholders.Resolve(
            [Text("{{fromRequest:a=([0-9]+)}}/{{fromRequest:b=([0-9]+)}}")], corpus);

        Assert.Equal("1/2", Assert.IsType<TextDeltaChunk>(entry[0]).Text);
    }

    [Fact]
    public void TailTextAfterAPlaceholderIsKept()
    {
        // ⚠️ 语料是**全部字符串叶子**（含角色名与消息 id），所以宽模式会撞上 `u1`。
        //    这不是缺陷，是上游的既定行为——写模式时要带足够的上下文：
        //    这里用 `n=([0-9]+)` 而不是裸 `([0-9]+)`。
        var corpus = ReplayPlaceholders.CollectCorpus([Asked("n=42")]);

        var entry = ReplayPlaceholders.Resolve([Text("v={{fromRequest:n=([0-9]+)}}!")], corpus);

        Assert.Equal("v=42!", Assert.IsType<TextDeltaChunk>(entry[0]).Text);
    }

    [Fact]
    public void APatternThatMatchesNothingFailsLoud()
    {
        // ⚠️ 静默跳过会让字面量 `{{fromRequest:…}}` 进入重放，
        //    而那在会话日志里看起来像一条正常消息——错误会被推迟很久才显形。
        var corpus = ReplayPlaceholders.CollectCorpus([Asked("nothing here")]);

        var error = Assert.Throws<InvalidOperationException>(() => Run("{{fromRequest:g-[0-9]+}}"));

        Assert.Contains("matched nothing", error.Message, StringComparison.Ordinal);
        _ = corpus;
    }

    [Fact]
    public void AnInvalidPatternNamesThePattern()
    {
        var error = Assert.Throws<InvalidOperationException>(() => Run("{{fromRequest:[unclosed}}"));

        Assert.Contains("invalid pattern", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AnUnterminatedPlaceholderFailsLoud()
    {
        var error = Assert.Throws<InvalidOperationException>(() => Run("{{fromRequest:g-[0-9]+"));

        Assert.Contains("unterminated", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ToolArgumentsAreAlsoResolved()
    {
        var corpus = ReplayPlaceholders.CollectCorpus([Asked("call g-7777")]);

        var entry = ReplayPlaceholders.Resolve(
            [new ToolCallDeltaChunk(0, new ToolCallId("c"), "goal", "{\"id\":\"{{fromRequest:g-[0-9]+}}\"}")],
            corpus);

        var tool = Assert.IsType<ToolCallDeltaChunk>(entry[0]);
        Assert.Equal("{\"id\":\"g-7777\"}", tool.ArgumentsDelta);
    }

    [Fact]
    public void AToolNameCanCarryAPlaceholder()
    {
        // 上游对整个条目做深度替换，工具名也不例外。
        var corpus = ReplayPlaceholders.CollectCorpus([Asked("op read_file")]);

        var entry = ReplayPlaceholders.Resolve(
            [new ToolCallDeltaChunk(0, new ToolCallId("c"), "{{fromRequest:op ([a-z_]+)}}", "{}")],
            corpus);

        Assert.Equal("read_file", Assert.IsType<ToolCallDeltaChunk>(entry[0]).Name);
    }

    [Fact]
    public void EntriesWithoutPlaceholdersPassThrough()
    {
        var entry = ReplayPlaceholders.Resolve([Text("plain")], "corpus");
        var chunk = Assert.IsType<TextDeltaChunk>(Assert.Single(entry));

        Assert.Equal("plain", chunk.Text);
    }

    [Fact]
    public void ContainsPlaceholderSeesEveryCarrier()
    {
        Assert.True(ReplayPlaceholders.ContainsPlaceholder([Text("{{fromRequest:x}}")]));
        Assert.True(ReplayPlaceholders.ContainsPlaceholder(
            [new ReasoningDeltaChunk(0, "{{fromRequest:x}}")]));
        Assert.True(ReplayPlaceholders.ContainsPlaceholder(
            [new ToolCallDeltaChunk(0, new ToolCallId("c"), null, "{{fromRequest:x}}")]));
        Assert.False(ReplayPlaceholders.ContainsPlaceholder([Text("plain")]));
        Assert.False(ReplayPlaceholders.ContainsPlaceholder([]));
    }

    [Fact]
    public void TheCorpusJoinsLeavesWithNewlines()
    {
        // ⚠️ 用换行连接是为了让"只在行首/行尾成立"的模式可写（`^` `$` 默认不跨行）。
        var corpus = ReplayPlaceholders.CollectCorpus([Asked("first"), Asked("second")]);

        Assert.Contains("first\n", corpus, StringComparison.Ordinal);
        Assert.Contains("second", corpus, StringComparison.Ordinal);
    }

    [Fact]
    public void NullArgumentsAreRejected()
    {
        Assert.Throws<ArgumentNullException>(() => ReplayPlaceholders.CollectCorpus(null!));
        Assert.Throws<ArgumentNullException>(() => ReplayPlaceholders.Resolve(null!, "c"));
        Assert.Throws<ArgumentNullException>(() => ReplayPlaceholders.Resolve([], null!));
        Assert.Throws<ArgumentNullException>(() => ReplayPlaceholders.ContainsPlaceholder(null!));
    }
}
