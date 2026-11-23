namespace Dsh.Lsp.Stdio.Tests;

using System.Text.Json;
using Dsh.Lsp.Stdio;

/// <summary>
/// 协议翻译的判据（上游 <c>lsp-stdio/src/translate.ts</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 这一层的输入是**不可信的线上数据**。</b> 服务端可以是任何实现、任何版本。
/// 所以每个函数都必须"要么给出合法结果，要么明确报畸形"——**不能对形状做乐观假设**。
/// </para>
/// </remarks>
public sealed class LspTranslateTests
{
    private static JsonElement Json(string text)
    {
        using var document = JsonDocument.Parse(text);
        return document.RootElement.Clone();
    }

    // ---- 请求方法名 ----

    [Fact]
    public void MapsEveryOperationToItsProtocolMethod()
    {
        // ⚠️ 名字必须与 LSP 规范逐字一致。拼错一个字母不会报错——
        //    服务端回 "method not found"，而那只像"不支持这个能力"。
        Assert.Equal("textDocument/definition", LspTranslate.RequestMethod(LspOperation.GoToDefinition));
        Assert.Equal("textDocument/references", LspTranslate.RequestMethod(LspOperation.FindReferences));
        Assert.Equal("textDocument/implementation", LspTranslate.RequestMethod(LspOperation.GoToImplementation));
        Assert.Equal("textDocument/hover", LspTranslate.RequestMethod(LspOperation.Hover));
    }

    // ---- 能力判定 ----

    [Fact]
    public void ATripleTrueCapabilityIsSupported()
    {
        Assert.True(LspTranslate.SupportsOperation(
            Json("""{"definitionProvider":true}"""), LspOperation.GoToDefinition));
    }

    [Fact]
    public void AnOptionsObjectCapabilityIsAlsoSupported()
    {
        // ⚠️ 本组最容易写错的一格：很多服务端写 `{workDoneProgress: true}` 而不是裸 true。
        //    把它当成"不认识的值 ⇒ 不支持"会让能力被静默关掉。
        Assert.True(LspTranslate.SupportsOperation(
            Json("""{"hoverProvider":{"workDoneProgress":true}}"""), LspOperation.Hover));
    }

    [Fact]
    public void AFalseCapabilityIsNotSupported()
    {
        Assert.False(LspTranslate.SupportsOperation(
            Json("""{"referencesProvider":false}"""), LspOperation.FindReferences));
    }

    [Fact]
    public void AnAbsentCapabilityIsNotSupported()
    {
        Assert.False(LspTranslate.SupportsOperation(
            Json("""{}"""), LspOperation.GoToImplementation));
    }

    [Fact]
    public void ANullCapabilityIsNotSupported()
    {
        // JSON 里显式写 null 等于"没声明"。
        Assert.False(LspTranslate.SupportsOperation(
            Json("""{"definitionProvider":null}"""), LspOperation.GoToDefinition));
    }

    [Fact]
    public void EachOperationReadsItsOwnCapabilityField()
    {
        // ⚠️ 交叉验证：只声明 definition 时，其余三个都不该被判成支持。
        var capabilities = Json("""{"definitionProvider":true}""");

        Assert.True(LspTranslate.SupportsOperation(capabilities, LspOperation.GoToDefinition));
        Assert.False(LspTranslate.SupportsOperation(capabilities, LspOperation.FindReferences));
        Assert.False(LspTranslate.SupportsOperation(capabilities, LspOperation.GoToImplementation));
        Assert.False(LspTranslate.SupportsOperation(capabilities, LspOperation.Hover));
    }

    // ---- textDocumentSync ----

    [Fact]
    public void TheLegacyFullKindImpliesTransientOpen()
    {
        Assert.True(LspTranslate.SupportsTransientOpen(Json("1")));
        Assert.True(LspTranslate.SupportsTransientOpen(Json("2")));
    }

    [Fact]
    public void TheLegacyNoneKindDoesNot()
    {
        Assert.False(LspTranslate.SupportsTransientOpen(Json("0")));
    }

    [Fact]
    public void TheOptionsFormRequiresAnExplicitOpenClose()
    {
        // ⚠️ 规范明确规定：省略 openClose 时**默认 false**。
        //    那里不能"宽松一点当成支持"——服务端可能真的不接受 didOpen。
        Assert.True(LspTranslate.SupportsTransientOpen(Json("""{"openClose":true}""")));
        Assert.False(LspTranslate.SupportsTransientOpen(Json("""{"openClose":false}""")));
        Assert.False(LspTranslate.SupportsTransientOpen(Json("""{"change":1}""")));
    }

    [Fact]
    public void AnAbsentSyncDoesNotSupportTransientOpen()
    {
        Assert.False(LspTranslate.SupportsTransientOpen(Json("null")));
    }

    [Fact]
    public void AnOptionsFormWithOpenCloseButNoChangeStillSupportsOpen()
    {
        // 与上一格互补：openClose 是独立的，不看 change。
        Assert.True(LspTranslate.SupportsTransientOpen(Json("""{"openClose":true,"change":2}""")));
    }

    // ---- 位置编码 ----

    [Fact]
    public void AnAbsentEncodingDefaultsToUtf16()
    {
        Assert.Equal("utf-16", LspTranslate.NegotiatePositionEncoding(null));
        Assert.Equal("utf-16", LspTranslate.NegotiatePositionEncoding("utf-16"));
    }

    [Fact]
    public void AnUnsupportedEncodingThrows()
    {
        // ⚠️ 不能悄悄按 utf-16 继续：若服务端按 utf-8 算偏移而我们按 utf-16 算，
        //    每一个非 ASCII 字符都会让位置偏移一格——症状是"跳转位置差几个字符"。
        var error = Assert.Throws<LspError>(() => LspTranslate.NegotiatePositionEncoding("utf-8"));

        Assert.Equal(LspErrorCode.MalformedResponse, error.Code);
        Assert.Contains("utf-8", error.Message, StringComparison.Ordinal);
    }

    // ---- 导航结果 ----

    [Fact]
    public void NormalizesASingleLocation()
    {
        var payload = Json("""
            {"uri":"file:///a.cs","range":{"start":{"line":1,"character":2},"end":{"line":3,"character":4}}}
            """);

        var locations = LspTranslate.NormalizeLocations(payload);

        var only = Assert.Single(locations);
        Assert.Equal("file:///a.cs", only.Uri);
        Assert.Equal(new LspPosition(1, 2), only.Range.Start);
        Assert.Equal(new LspPosition(3, 4), only.Range.End);
    }

    [Fact]
    public void NormalizesALocationLinkUsingItsSelectionRange()
    {
        // ⚠️ 取 targetSelectionRange，不是 targetRange——前者是"跳过去选中哪一段"。
        var payload = Json("""
            {"targetUri":"file:///b.cs",
             "targetRange":{"start":{"line":10,"character":0},"end":{"line":12,"character":0}},
             "targetSelectionRange":{"start":{"line":11,"character":4},"end":{"line":11,"character":9}}}
            """);

        var only = Assert.Single(LspTranslate.NormalizeLocations(payload));

        Assert.Equal("file:///b.cs", only.Uri);
        Assert.Equal(new LspPosition(11, 4), only.Range.Start);
        Assert.Equal(new LspPosition(11, 9), only.Range.End);
    }

    [Fact]
    public void NormalizesAnArrayOfMixedShapes()
    {
        var payload = Json("""
            [{"uri":"file:///a.cs","range":{"start":{"line":1,"character":0},"end":{"line":1,"character":1}}},
             {"targetUri":"file:///b.cs",
              "targetSelectionRange":{"start":{"line":2,"character":0},"end":{"line":2,"character":1}}}]
            """);

        var locations = LspTranslate.NormalizeLocations(payload);

        Assert.Equal(2, locations.Count);
        Assert.Equal("file:///a.cs", locations[0].Uri);
        Assert.Equal("file:///b.cs", locations[1].Uri);
    }

    [Fact]
    public void ANullNavigationResultIsEmptyNotAnError()
    {
        // ⚠️ null = "没找到"（合法）。这与"响应缺字段"必须分开。
        Assert.Empty(LspTranslate.NormalizeLocations(Json("null")));
    }

    [Fact]
    public void AMissingNavigationResultThrows()
    {
        // ⚠️ Undefined = 响应里缺字段（畸形）。上游刻意与 null 区分。
        Assert.Throws<LspError>(() => LspTranslate.NormalizeLocations(default));
    }

    [Fact]
    public void RejectsAnEntryThatIsNeitherShape()
    {
        Assert.Throws<LspError>(
            () => LspTranslate.NormalizeLocations(Json("""{"something":"else"}""")));
    }

    [Fact]
    public void RejectsANonObjectEntry()
    {
        Assert.Throws<LspError>(() => LspTranslate.NormalizeLocations(Json("[1,2,3]")));
    }

    [Fact]
    public void RejectsANegativeCoordinate()
    {
        // ⚠️ 负坐标会让后续的字符串切片算出越界。
        var payload = Json("""
            {"uri":"file:///a.cs","range":{"start":{"line":-1,"character":0},"end":{"line":1,"character":1}}}
            """);

        Assert.Throws<LspError>(() => LspTranslate.NormalizeLocations(payload));
    }

    [Fact]
    public void RejectsAFractionalCoordinate()
    {
        // ⚠️ 半格偏移。`7.0` 应被接受（数值上是整数），`1.5` 不是。
        var fractional = Json("""
            {"uri":"file:///a.cs","range":{"start":{"line":1.5,"character":0},"end":{"line":1,"character":1}}}
            """);
        var whole = Json("""
            {"uri":"file:///a.cs","range":{"start":{"line":7.0,"character":0},"end":{"line":7,"character":1}}}
            """);

        Assert.Throws<LspError>(() => LspTranslate.NormalizeLocations(fractional));
        Assert.Single(LspTranslate.NormalizeLocations(whole));
    }

    [Fact]
    public void AcceptsAZeroCoordinate()
    {
        var payload = Json("""
            {"uri":"file:///a.cs","range":{"start":{"line":0,"character":0},"end":{"line":0,"character":0}}}
            """);

        Assert.Single(LspTranslate.NormalizeLocations(payload));
    }

    // ---- 悬停 ----

    [Fact]
    public void NormalizesAPlainStringHover()
    {
        var hover = LspTranslate.NormalizeHover(Json("""{"contents":"hello"}"""));

        Assert.NotNull(hover);
        Assert.Equal("hello", hover!.Contents);
        Assert.Null(hover.Range);
    }

    [Fact]
    public void NormalizesAMarkupContentHover()
    {
        var hover = LspTranslate.NormalizeHover(
            Json("""{"contents":{"kind":"markdown","value":"**bold**"}}"""));

        Assert.Equal("**bold**", hover!.Contents);
    }

    [Fact]
    public void RendersALanguageTaggedMarkedStringAsAFencedBlock()
    {
        // ⚠️ 结尾的换行不能省，否则多段拼接时最后一行会与下一个围栏粘在一起。
        var hover = LspTranslate.NormalizeHover(
            Json("""{"contents":{"language":"csharp","value":"var x = 1;"}}"""));

        Assert.Equal("```csharp\nvar x = 1;\n```", hover!.Contents);
    }

    [Fact]
    public void JoinsAnArrayOfMarkedStringsWithABlankLine()
    {
        // ⚠️ 用**空行**连接（上游是 join('\n\n')），不是单个换行。
        var hover = LspTranslate.NormalizeHover(
            Json("""{"contents":["first",{"language":"csharp","value":"code"}]}"""));

        Assert.Equal("first\n\n```csharp\ncode\n```", hover!.Contents);
    }

    [Fact]
    public void RejectsAMarkupContentInsideAnArray()
    {
        // ⚠️ 与上一格互补：数组里只能放 `MarkedString` 的两种形态（字符串或 {language,value}）。
        //    MarkupContent（{kind,value}）**不在数组元素的合法形状里** —— 它是 `contents`
        //    本身的形态之一，不是元素形态。混为一谈会让一个畸形响应被"宽容地"解析成半截内容。
        Assert.Throws<LspError>(() => LspTranslate.NormalizeHover(
            Json("""{"contents":[{"kind":"plaintext","value":"x"}]}""")));
    }

    [Fact]
    public void KeepsARangeWhenTheServerSuppliesOne()
    {
        var hover = LspTranslate.NormalizeHover(Json("""
            {"contents":"x","range":{"start":{"line":1,"character":2},"end":{"line":3,"character":4}}}
            """));

        Assert.NotNull(hover!.Range);
        Assert.Equal(new LspPosition(1, 2), hover.Range!.Value.Start);
    }

    [Fact]
    public void AnEmptyContentsYieldsNullNotAnEmptyString()
    {
        // ⚠️ 空串会被下游当成"有一块空白的悬停"，UI 会显示一个空气泡。
        //    null 才是"没有悬停"。
        Assert.Null(LspTranslate.NormalizeHover(Json("""{"contents":""}""")));
    }

    [Fact]
    public void ANullHoverIsNull()
    {
        Assert.Null(LspTranslate.NormalizeHover(Json("null")));
    }

    [Fact]
    public void AMissingHoverThrows()
    {
        Assert.Throws<LspError>(() => LspTranslate.NormalizeHover(default));
    }

    [Fact]
    public void ANonObjectHoverThrows()
    {
        Assert.Throws<LspError>(() => LspTranslate.NormalizeHover(Json("\"just a string\"")));
    }

    [Fact]
    public void AHoverWithoutContentsThrows()
    {
        Assert.Throws<LspError>(() => LspTranslate.NormalizeHover(Json("""{"range":null}""")));
    }

    [Fact]
    public void AMalformedHoverRangeThrows()
    {
        Assert.Throws<LspError>(
            () => LspTranslate.NormalizeHover(Json("""{"contents":"x","range":{"start":1,"end":2}}""")));
    }

    [Fact]
    public void AMalformedMarkupContentValueThrows()
    {
        Assert.Throws<LspError>(
            () => LspTranslate.NormalizeHover(Json("""{"contents":{"kind":"markdown","value":42}}""")));
    }
}
