namespace Dsh.SystemPrompt.Tests;

using System.Collections.Generic;

using Dsh.Ai;

/// <summary>
/// 渲染层与插值器（上游 <c>packages/core/system-prompt/tests/system-prompt.spec.ts</c>
/// 里那批**不挂 <c>ctx</c>** 的用例）。
/// </summary>
/// <remarks>
/// <para>
/// <b>这一片只判纯函数。</b> 上游 53 个 <c>it</c> 里有 12 个（13 次执行）不需要服务：
/// 它们手搓一份 assembly、调 <c>renderPrompt</c> / <c>renderContextSnapshot</c>，
/// 期望值是一段写死的字符串或一句写死的错误文案。剩下的 41 个都要真
/// <c>ctx.plugin(SystemPrompt)</c>，属 `B3.4b`。
/// </para>
/// <para>
/// <b>⚠️ 插值器是这一片唯一"每条分支都要自己判"的东西。</b> 它一段正文里能走的路有六条：
/// 替换成功、后面还有 <c>}}</c> 的写坏、后面再没有 <c>}}</c> 的字面正文、名字不合法、
/// 变量没注册、变量注册了但没值。其中"字面正文"那一条是唯一**不抛**的错路，
/// 也就是说把它写成抛、或者把"写坏"写成"当字面"的人，都只会在少数输入上看出差别。
/// </para>
/// </remarks>
public sealed class PromptRenderTests
{
    // ---- 上游 12 个 it（13 次执行） -------------------------------------------

    /// <summary>空正文的分区在渲染时被丢掉，不留分隔符。</summary>
    /// <remarks>上游原文：<c>filters out empty section text from renderPrompt</c>。</remarks>
    [Fact]
    public void FiltersOutEmptySectionTextFromRenderPrompt()
    {
        var assembly = Assembly(
            [
                Section("empty", string.Empty),
                Section("real", "content"),
            ]);

        Assert.Equal("content", PromptRender.RenderPrompt(assembly));
    }

    /// <summary>上下文里的插值失败要归给**贡献它的那条上下文**，不是归给分区。</summary>
    /// <remarks>
    /// 上游原文：<c>attributes context interpolation failures to the contributing context</c>。
    /// 归因错了的代价是：一个上下文提供者写坏了变量名，报错却指向某个无关的系统提示词分区，
    /// 于是排查方向整个跑偏。
    /// </remarks>
    [Fact]
    public void AttributesContextInterpolationFailuresToTheContributingContext()
    {
        var assembly = Assembly(
            contexts: [Context("policy", "Mode: {{missing}}.")]);

        var error = Assert.Throws<InvalidOperationException>(
            () => PromptRender.RenderContextSnapshot(assembly));

        Assert.Equal(
            "unknown prompt variable \"{{missing}}\" in context \"policy\"; registered variables: (none)",
            error.Message);
    }

    /// <summary>一个变量都没注册时，那句提示里写的是 <c>(none)</c> 而不是空串。</summary>
    /// <remarks>
    /// 上游原文：<c>names "(none)" when no variables are registered at all</c>。
    /// 空串会让"<c>registered variables: </c>"看起来像日志被截断了。
    /// </remarks>
    [Fact]
    public void NamesNoneWhenNoVariablesAreRegisteredAtAll()
    {
        var assembly = Assembly([Section("s", "{{x}}")]);

        var error = Assert.Throws<InvalidOperationException>(
            () => PromptRender.RenderPrompt(assembly));

        Assert.Equal(
            "unknown prompt variable \"{{x}}\" in section \"s\"; registered variables: (none)",
            error.Message);
    }

    /// <summary>变量注册过、但本次装配里没有值：这是第三条错误，与"没注册"分开。</summary>
    /// <remarks>
    /// 上游原文：<c>throws when a referenced variable has no value for this assembly</c>。
    /// 两条文案必须不同——"这个名字根本不是变量"与"它是变量、只是此刻没值"要给出的修法不一样。
    /// </remarks>
    [Fact]
    public void ThrowsWhenAReferencedVariableHasNoValueForThisAssembly()
    {
        var variables = new OrderedDictionary<string, string?> { ["cwd"] = null };
        var assembly = Assembly([Section("persona", "in {{cwd}}")], variables: variables);

        var error = Assert.Throws<InvalidOperationException>(
            () => PromptRender.RenderPrompt(assembly));

        Assert.Equal(
            "prompt variable \"{{cwd}}\" has no value for this assembly (section \"persona\")",
            error.Message);
    }

    /// <summary>名字里带空格是<em>写坏</em>，不是"未注册"。</summary>
    /// <remarks>
    /// 上游原文：<c>throws on a malformed complete reference, e.g. inner spaces</c>。
    /// 这两条路的区别在文案的第一个词（<c>malformed</c> vs <c>unknown</c>），
    /// 而两者都抛——所以只有一个用例能分开它们。
    /// </remarks>
    [Fact]
    public void ThrowsOnAMalformedReferenceWithInnerSpaces()
    {
        var variables = new OrderedDictionary<string, string?> { ["model"] = "m" };
        var assembly = Assembly([Section("s", "on {{ model }}")], variables: variables);

        var error = Assert.Throws<InvalidOperationException>(
            () => PromptRender.RenderPrompt(assembly));

        Assert.StartsWith("malformed prompt variable reference \"{{ model }}\" in section \"s\"", error.Message, StringComparison.Ordinal);
    }

    /// <summary>一个 <c>{{</c> 之后**再也找不到** <c>}}</c>：原样保留，不抛。</summary>
    /// <remarks>
    /// 上游原文：<c>leaves a lone {{ verbatim only when NO }} follows anywhere after it</c>。
    /// 用例里的 <c>${X:-{{fallback}</c> 是 shell 参数展开的默认值写法——提示词里真的会写这个。
    /// </remarks>
    [Fact]
    public void LeavesALoneOpenBraceVerbatimWhenNoClosingBraceFollows()
    {
        const string Text = "shell ${X:-{{fallback} stays";
        var assembly = Assembly([Section("s", Text)]);

        Assert.Equal(Text, PromptRender.RenderPrompt(assembly));
    }

    /// <summary>后面还有 <c>}}</c> 的畸形引用一律抛。</summary>
    /// <param name="text">正文。</param>
    /// <remarks>
    /// 上游原文：<c>throws on a mangled reference with a }} still following</c>，两例。
    /// <c>{{{model}}}</c> 是"多一层外括号"、<c>x {{a{b}} y {{model}}</c> 是"组里嵌了个左括号"——
    /// 两个都让 <c>[^{}]*</c> 匹配不上，但都还剩一个 <c>}}</c>，于是走同一条抛。
    /// </remarks>
    [Theory]
    [InlineData("{{{model}}}")]
    [InlineData("x {{a{b}} y {{model}}")]
    public void ThrowsOnAMangledReferenceWithAClosingBraceStillFollowing(string text)
    {
        var variables = new OrderedDictionary<string, string?> { ["model"] = "m" };
        var assembly = Assembly([Section("s", text)], variables: variables);

        var error = Assert.Throws<InvalidOperationException>(
            () => PromptRender.RenderPrompt(assembly));

        Assert.StartsWith("malformed prompt variable reference at", error.Message, StringComparison.Ordinal);
    }

    /// <summary><c>{{constructor}}</c> 是**未注册**，不是"从原型链上取到一个函数"。</summary>
    /// <remarks>
    /// <para>
    /// 上游原文：<c>rejects {{constructor}} as UNKNOWN — prototype properties are not variables</c>。
    /// 它的动机很具体：JS 里用 <c>name in variables</c> 会找到 <c>Object.prototype.constructor</c>，
    /// 于是 <c>Function</c> 的源码被插进系统提示词。
    /// </para>
    /// <para>
    /// <b>⚠️ 这一条在本仓是「结构上恒真」的，不是活陷阱。</b>
    /// <see cref="OrderedDictionary{TKey,TValue}"/> 没有继承来的成员，
    /// <see cref="OrderedDictionary{TKey,TValue}.TryGetValue"/> 只可能命中真注册过的键。
    /// 保留它是当**钉子**：一旦有人把查找换成反射或大小写不敏感的比较，它才会变红。
    /// 记在 `C245` 里，不假装它在判原型链。
    /// </para>
    /// </remarks>
    [Fact]
    public void RejectsAPrototypePropertyNameAsUnknown()
    {
        var variables = new OrderedDictionary<string, string?> { ["model"] = "m" };
        var assembly = Assembly([Section("s", "on {{constructor}}")], variables: variables);

        var error = Assert.Throws<InvalidOperationException>(
            () => PromptRender.RenderPrompt(assembly));

        Assert.StartsWith("unknown prompt variable \"{{constructor}}\"", error.Message, StringComparison.Ordinal);
    }

    /// <summary>替换进去的值不再被扫描：它里面的 <c>{{sneaky}}</c> 原样留着。</summary>
    /// <remarks>
    /// 上游原文：<c>never re-scans substituted values (a value containing {{sneaky}} stays literal)</c>。
    /// 值来自用户数据，再扫一遍等于把数据当模板执行。
    /// </remarks>
    [Fact]
    public void NeverReScansSubstitutedValues()
    {
        var variables = new OrderedDictionary<string, string?> { ["model"] = "literal {{sneaky}} inside" };
        var assembly = Assembly([Section("s", "v = {{model}}!")], variables: variables);

        Assert.Equal("v = literal {{sneaky}} inside!", PromptRender.RenderPrompt(assembly));
    }

    /// <summary>分区位置表：全是整数、互不相同、排序后相邻至少差 10。</summary>
    /// <remarks>
    /// <para>
    /// 上游原文：<c>keeps repository section placements unique, integral, and at least ten apart</c>。
    /// </para>
    /// <para>
    /// <b>本仓判的是全表，上游判的是它自己列的 30 个名字。</b> 那份清单**漏了
    /// <c>TOOL_COMPUTER_USE</c> 与 <c>MCP_SERVERS</c>** 两项——两个都在上游表里，却没人判过它们
    /// 有没有撞号。判全表既包含了那 30 个，也补上了这两格；顺带把"表里多了一项而清单没跟"
    /// 这件事变成会红的东西。
    /// </para>
    /// </remarks>
    [Fact]
    public void KeepsSectionPlacementsUniqueIntegralAndTenApart()
    {
        var orders = PromptOrders.SectionNames
            .Select(name => PromptOrders.SectionOrder(name))
            .ToList();

        Assert.All(orders, order => Assert.True(
            double.IsFinite(order) && order == Math.Floor(order),
            $"prompt section placement {order} is not an integer"));
        Assert.Equal(orders.Count, orders.Distinct().Count());

        var sorted = orders.OrderBy(order => order).ToList();
        for (var index = 1; index < sorted.Count; index++)
        {
            Assert.True(
                sorted[index] - sorted[index - 1] >= 10,
                $"prompt section placements {sorted[index - 1]} and {sorted[index]} are less than ten apart");
        }
    }

    /// <summary>上下文位置表：全是整数、互不相同。</summary>
    /// <remarks>
    /// <b>这里<b>没有</b>"至少差 10"。</b> 上游原文就只判整数与唯一——
    /// 因为 110 与 115（沙箱策略／审批策略）**本来就要挨着**，它们是同一段话的两半。
    /// 把分区表那条纪律硬套过来，会逼着作者把一对该相邻的条目拉开。
    /// </remarks>
    [Fact]
    public void KeepsContextPlacementsUniqueAndIntegral()
    {
        var orders = PromptOrders.ContextNames
            .Select(name => PromptOrders.ContextOrder(name))
            .ToList();

        Assert.All(orders, order => Assert.True(
            double.IsFinite(order) && order == Math.Floor(order),
            $"prompt context placement {order} is not an integer"));
        Assert.Equal(orders.Count, orders.Distinct().Count());
    }

    /// <summary>
    /// 字面量贡献在"连起来的快照"与"归因分节"两处都原样保留，插值的两处都展开。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 这是上游 <c>preserves literal context in both the joined snapshot and attributed sections</c>
    /// 的**渲染那一半**（另半是注册三条上下文并调 <c>assemble()</c>，属 `B3.4b`）。
    /// </para>
    /// <para>
    /// <b>那个字面量是故意写成三条错误的：</b> <c>{{unregistered}}</c> 未注册、<c>{{malformed-name}}</c>
    /// 名字带连字符、再外面套一层 <c>{{project}}</c>。只要 <c>interpolate: false</c> 漏判一次，
    /// 这段就会抛——而它同时是"三条渲染出来一模一样"的那一半。
    /// </para>
    /// </remarks>
    [Fact]
    public void RendersContextSectionsWithLiteralAndInterpolatedContributions()
    {
        const string Literal = "/workspace/{{project}}/{{unregistered}}/{{malformed-name}}";
        var variables = new OrderedDictionary<string, string?> { ["project"] = "expanded" };
        var assembly = Assembly(
            contexts:
            [
                Context("literal", Literal, interpolate: false),
                Context("template", "{{project}}", interpolate: true),
                Context("default", "{{project}}"),
            ],
            variables: variables);

        var sections = PromptRender.RenderContextSections(assembly);

        Assert.Equal(["literal", "template", "default"], sections.Select(section => section.Name));
        Assert.Equal([Literal, "expanded", "expanded"], sections.Select(section => section.Text));
        Assert.Equal(
            "Current runtime context. This snapshot supersedes earlier runtime-context snapshots.\n\n"
                + $"{Literal}\n\nexpanded\n\nexpanded",
            PromptRender.RenderContextSnapshot(assembly));
    }

    // ---- 本仓自补 9 条 -------------------------------------------------------

    /// <summary>分区写 <c>interpolate: false</c> 时原样保留，一个变量都不解析。</summary>
    /// <remarks>
    /// <b>上游这条分支只被 <c>assemble()</c> 那 4 条 <c>it.each</c> 判过</b>（属 `B3.4b`），
    /// 渲染层自己一条都没有——而这是**另一个函数**：<c>RenderPrompt</c> 里的
    /// <c>Interpolate == false</c> 与 <c>RenderContextSections</c> 里的那一处是两个独立的判断，
    /// 判了上下文那处不等于判了分区这处。
    /// </remarks>
    [Fact]
    public void KeepsALiteralSectionUninterpolated()
    {
        var variables = new OrderedDictionary<string, string?> { ["project"] = "expanded" };
        var assembly = Assembly(
            [
                Section("literal", "{{project}} {{unregistered}}", interpolate: false),
                Section("default", "{{project}}"),
            ],
            variables: variables);

        Assert.Equal("{{project}} {{unregistered}}\n\nexpanded", PromptRender.RenderPrompt(assembly));
    }

    /// <summary>名字末尾的换行也**必须**被拒——<c>\A…\z</c> 而不是 <c>^…$</c>。</summary>
    /// <remarks>
    /// <para>
    /// <b>上游没有这条，因为它不会犯这个错。</b> JS 的 <c>$</c> 只匹配输入末尾；.NET 的 <c>$</c>
    /// 还匹配**末尾换行之前**的位置。照抄 <c>^[a-z][a-z0-9_]*$</c> 的实现在 <c>{{a\n}}</c> 上会让
    /// 名字通过语法检查、落进"未注册变量"那条，文案第一个词从 <c>malformed</c> 变成 <c>unknown</c>，
    /// 而两条路都抛——所以**没有任何上游用例会红**。
    /// </para>
    /// <para>
    /// 判据钉在"第一个词是 malformed"上，而不是"抛了"：只要它还在抛，写成哪条都算通过。
    /// </para>
    /// </remarks>
    [Fact]
    public void RejectsANameThatEndsWithANewline()
    {
        var assembly = Assembly([Section("s", "on {{a\n}}")]);

        var error = Assert.Throws<InvalidOperationException>(
            () => PromptRender.RenderPrompt(assembly));

        Assert.StartsWith("malformed prompt variable reference", error.Message, StringComparison.Ordinal);
    }

    /// <summary>两个紧挨着的引用都要被替换（后一个不能留成字面量）。</summary>
    /// <remarks>
    /// <para>
    /// <b>上游没有这条</b>，它所有的多引用用例中间都隔着普通文字。
    /// 扫描指针在一次成功替换之后要前进**整组**的长度；写成"前进两位"（也就是只越过
    /// <c>{{</c> 那两个字符）在**单引用**的输入上结果**完全一样**——
    /// 上游那 12 条里没有一条能分开这两种写法。
    /// </para>
    /// <para>
    /// 写成"前进两位"之后，<c>{{a}}{{b}}</c> 会输出 <c>1{{b}}</c>：第二个引用被当字面量留着，
    /// 而这正好是插值器最该拒绝的那种"静默留下花括号"。
    /// </para>
    /// </remarks>
    [Fact]
    public void SubstitutesAdjacentReferences()
    {
        var variables = new OrderedDictionary<string, string?> { ["a"] = "1", ["b"] = "2" };
        var assembly = Assembly([Section("s", "{{a}}{{b}}")], variables: variables);

        Assert.Equal("12", PromptRender.RenderPrompt(assembly));
    }

    /// <summary>替换之后原文继续往下扫（"值不再扫"不等于"后面不扫"）。</summary>
    /// <remarks>
    /// <b>上游有"值不再扫"（<c>NeverReScansSubstitutedValues</c>），但没有它的正对照。</b>
    /// 一个把替换结果整段当结尾的实现同样让那条用例通过，却会丢掉后面所有的引用。
    /// </remarks>
    [Fact]
    public void KeepsScanningTheLiteralAfterASubstitution()
    {
        var variables = new OrderedDictionary<string, string?> { ["a"] = "1", ["b"] = "2" };
        var assembly = Assembly([Section("s", "{{a}} and {{b}}")], variables: variables);

        Assert.Equal("1 and 2", PromptRender.RenderPrompt(assembly));
    }

    /// <summary>丢掉空分区之后不留多余的分隔符；全空时结果是空串。</summary>
    /// <remarks>
    /// <b>上游只判了"一条空、一条非空"。</b> 三种空位摆在一起时，"先连接再丢空"的实现会留下
    /// 四连换行，而它在单空位输入上与正确实现**结果一样**。全空那条另外钉住
    /// <c>''</c> 而不是 <c>'\n\n'</c>——这个值会被 <c>agent.ts</c> 拿去判断"这次到底有没有系统提示词"。
    /// </remarks>
    [Fact]
    public void DropsEmptySectionsWithoutLeavingExtraSeparators()
    {
        var middle = Assembly([Section("one", "one"), Section("empty", string.Empty), Section("two", "two")]);
        Assert.Equal("one\n\ntwo", PromptRender.RenderPrompt(middle));

        var all = Assembly([Section("a", string.Empty), Section("b", string.Empty)]);
        Assert.Equal(string.Empty, PromptRender.RenderPrompt(all));
    }

    /// <summary>一格外都没有渲染出正文时，连那句开场白也不给。</summary>
    /// <remarks>
    /// <b>上游只在 <c>renderContextSnapshot</c> 上判过</b>（走的是"过滤器先丢掉空正文"那条路），
    /// 而 <c>joinContextSections</c> 是**另一个公开函数**：直接喂它一条空正文，
    /// 它必须自己判出"没有正文 ⇒ 空串"。一个依赖调用方先过滤的实现会在这里吐出
    /// 一段只有开场白、没有内容的快照——模型读到的是一句"以下是当前上下文"后面什么都没有。
    /// </remarks>
    [Fact]
    public void JoinsNoContextIntoAnEmptyString()
    {
        Assert.Equal(string.Empty, PromptRender.JoinContextSections([]));
        Assert.Equal(string.Empty, PromptRender.JoinContextSections([new ContextSnapshotSection("a", string.Empty)]));
    }

    /// <summary>人格前缀在最前、人格后缀在最后，正文被夹在中间。</summary>
    /// <remarks>
    /// <b>上游没有任何一条用例判"人格把正文夹住"</b>——它只判了"整数、唯一、差 10"，
    /// 而这三条对"人格后缀被挪到正文中间"这种改法全都不敏感。
    /// 这一条的期望值是两个具体位置，不是从表里算出来的：<c>-1000</c>（身份在人格之前）
    /// 与"后缀是最大值"（人格收尾）。
    /// </remarks>
    [Fact]
    public void KeepsThePersonaAroundTheBody()
    {
        Assert.True(
            PromptOrders.SectionOrder("HARNESS_IDENTITY") < PromptOrders.SectionOrder("DEPLOYMENT_PERSONA_PREFIX"),
            "the harness identity must come before the deployment persona");
        Assert.Equal(0, PromptOrders.SectionOrder("DEPLOYMENT_PERSONA_PREFIX"));
        Assert.Equal(
            PromptOrders.SectionNames.Max(name => PromptOrders.SectionOrder(name)),
            PromptOrders.SectionOrder("DEPLOYMENT_PERSONA_SUFFIX"));
    }

    /// <summary>不存在的名字要抛，而不是悄悄给 0。</summary>
    /// <remarks>
    /// <b>这是载体差（`C243`）。</b> 上游靠 <c>keyof typeof SECTION_ORDERS</c> 在**编译期**挡住；
    /// 本仓的参数是字符串，只能在运行期抛。给 0 的后果不是崩，是这个分区悄悄挤到人格前缀那一格。
    /// </remarks>
    [Fact]
    public void RejectsAnUnknownPlacementName()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => PromptOrders.SectionOrder("NOT_A_PLACEMENT"));
        Assert.Throws<ArgumentOutOfRangeException>(() => PromptOrders.ContextOrder("NOT_A_PLACEMENT"));
    }

    /// <summary>那句文案里的人读语法必须就是行为的那一套。</summary>
    /// <remarks>
    /// <b>上游用 <c>String(VARIABLE_NAME)</c> 从正则本身印出来，两者不可能分叉；本仓是两份。</b>
    /// 这一条把文案钉住，<see cref="RejectsANameThatEndsWithANewline"/> 把行为钉住——
    /// 两条合起来才等于上游那一条的强度。少了这一条，改坏 <c>\A…\z</c> 的人只要顺手把文案也改了，
    /// 就什么都不红。
    /// </remarks>
    [Fact]
    public void PinsTheVariableNameSyntaxInTheMalformedMessage()
    {
        var assembly = Assembly([Section("s", "{{ model }}")]);

        var error = Assert.Throws<InvalidOperationException>(
            () => PromptRender.RenderPrompt(assembly));

        Assert.EndsWith("(variable names match /^[a-z][a-z0-9_]*$/)", error.Message, StringComparison.Ordinal);
    }

    // ---- 夹具 ---------------------------------------------------------------

    /// <summary>造一份只有分区（或只有上下文）的装配。</summary>
    /// <param name="sections">分区。</param>
    /// <param name="contexts">上下文。</param>
    /// <param name="variables">变量表。</param>
    /// <returns>四通道齐备的装配。</returns>
    private static PromptAssembly Assembly(
        IReadOnlyList<AssembledSection>? sections = null,
        IReadOnlyList<AssembledContext>? contexts = null,
        OrderedDictionary<string, string?>? variables = null) => new()
        {
            Sections = [.. sections ?? []],
            Contexts = [.. contexts ?? []],
            Tools = [],
            Variables = variables ?? [],
        };

    /// <summary>造一条已求值、未插值的分区。</summary>
    /// <param name="name">名字。</param>
    /// <param name="text">正文。</param>
    /// <param name="interpolate">是否插值；空表示注册时没写。</param>
    /// <returns>装配结果里的一条分区。</returns>
    private static AssembledSection Section(string name, string text, bool? interpolate = null) =>
        new() { Name = name, Text = text, Interpolate = interpolate };

    /// <summary>造一条已求值、未插值的上下文。</summary>
    /// <param name="name">名字。</param>
    /// <param name="text">正文。</param>
    /// <param name="interpolate">是否插值；空表示注册时没写。</param>
    /// <returns>装配结果里的一条上下文。</returns>
    private static AssembledContext Context(string name, string text, bool? interpolate = null) =>
        new() { Name = name, Text = text, Interpolate = interpolate };
}
