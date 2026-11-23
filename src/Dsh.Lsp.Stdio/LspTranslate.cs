namespace Dsh.Lsp.Stdio;

using System.Text.Json;

/// <summary>
/// 协议翻译的纯变换（上游 <c>lsp-stdio/src/translate.ts</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 上游把这一层的性质写得很明确：</b> *"Pure protocol translation … No I/O or process state —
/// every function here is a pure transform, which the fake-stdio tests pin exactly."*
/// </para>
/// <para>
/// <b>⚠️ 它的输入是**不可信的线上数据**。</b> 服务端可以是任何实现、任何版本，
/// 也可能被中间人改写。所以每个函数都要"要么给出合法结果，要么明确报畸形"，
/// **不能对形状做乐观假设**——一次 null 解引用会让整个语言服务能力失效。
/// </para>
/// </remarks>
public static class LspTranslate
{
    /// <summary>每个操作对应的 <c>textDocument/*</c> 请求方法名。</summary>
    /// <param name="operation">操作。</param>
    /// <returns>请求方法名。</returns>
    /// <remarks>
    /// <b>⚠️ 名字必须与 LSP 规范逐字一致。</b> 拼错一个字母不会报错——服务端会回
    /// "method not found"，而那看起来像"服务端不支持这个能力"。
    /// </remarks>
    public static string RequestMethod(LspOperation operation) => operation switch
    {
        LspOperation.GoToDefinition => "textDocument/definition",
        LspOperation.FindReferences => "textDocument/references",
        LspOperation.GoToImplementation => "textDocument/implementation",
        LspOperation.Hover => "textDocument/hover",
        _ => throw new InvalidOperationException($"unreachable LSP operation {operation}"),
    };

    /// <summary>
    /// 服务端是否声明支持某个操作。
    /// </summary>
    /// <param name="capabilities">服务端 <c>initialize</c> 返回的能力。</param>
    /// <param name="operation">要检查的操作。</param>
    /// <returns>声明支持时为 <see langword="true"/>。</returns>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 判定规则是"不是 <c>false</c> 也不是缺失"。</b> 上游：
    /// *"A provider capability is present when the server sent <c>true</c> or an options object
    /// (not <c>false</c>/absent)."*
    /// </para>
    /// <para>
    /// <b>⚠️ 一个对象值是"支持"。</b> 很多服务端把能力写成
    /// <c>{"workDoneProgress": true}</c> 这种选项对象，而不是裸 <c>true</c>。
    /// 把它当成"不认识的值 ⇒ 不支持"会让**规范允许的写法被判成不支持**，
    /// 于是能力被静默关掉——用户只会发现"跳转定义怎么不work了"。
    /// </para>
    /// </remarks>
    public static bool SupportsOperation(JsonElement capabilities, LspOperation operation)
    {
        var value = CapabilityValue(capabilities, operation);
        return SupportsCapability(value);
    }

    /// <summary>
    /// 服务端的 <c>textDocumentSync</c> 是否允许临时的 <c>didOpen</c>／<c>didClose</c>。
    /// </summary>
    /// <param name="sync">服务端声明的 <c>textDocumentSync</c>。</param>
    /// <returns>支持时为 <see langword="true"/>。</returns>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 两种形态的语义不同，这是本片最容易写错的一格：</b>
    /// </para>
    /// <list type="bullet">
    /// <item><b>旧式枚举</b>（数字）：<c>Full</c>(1) 与 <c>Incremental</c>(2) **蕴含**支持开/关；
    /// <c>None</c>(0) 不支持。</item>
    /// <item><b>选项对象</b>：必须**显式**写 <c>openClose: true</c>。
    /// 上游注释：*"because the protocol defaults an omitted <c>openClose</c> to false"*。</item>
    /// </list>
    /// <para>
    /// 把两者混成一个判断会让其中一种误判。**选项对象缺省时默认 false 是规范的明确规定**——
    /// 那里不能"宽松一点当成支持"，因为服务端可能真的不接受 didOpen。
    /// </para>
    /// </remarks>
    public static bool SupportsTransientOpen(JsonElement sync)
    {
        if (sync.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null) return false;

        if (sync.ValueKind == JsonValueKind.Number)
        {
            // 旧式枚举：1 = Full、2 = Incremental，都蕴含 open/close。
            return sync.TryGetInt32(out var kind) && kind is 1 or 2;
        }

        if (sync.ValueKind == JsonValueKind.Object)
        {
            return sync.TryGetProperty("openClose", out var openClose)
                && openClose.ValueKind == JsonValueKind.True;
        }

        return false;
    }

    /// <summary>
    /// 协商位置编码：未声明默认 <c>utf-16</c>，其他值一律不支持。
    /// </summary>
    /// <param name="encoding">服务端声明的 <c>positionEncoding</c>（可能为 <see langword="null"/>）。</param>
    /// <returns>恒为 <c>"utf-16"</c>。</returns>
    /// <exception cref="LspError">当编码不是 <c>utf-16</c>。</exception>
    /// <remarks>
    /// <b>⚠️ 不支持的编码要**抛**，不能悄悄按 utf-16 继续。</b> 若服务端按 <c>utf-8</c> 算偏移
    /// 而我们按 utf-16 算，**每一个非 ASCII 字符都会让位置偏移一格**——症状是"跳转位置差几个字符"，
    /// 而那看起来像服务端实现有 bug。
    /// </remarks>
    public static string NegotiatePositionEncoding(string? encoding)
    {
        if (encoding is null || encoding == "utf-16") return "utf-16";

        throw new LspError(
            $"server negotiated unsupported position encoding \"{encoding}\"; this host requires utf-16",
            LspErrorCode.MalformedResponse);
    }

    /// <summary>
    /// 把导航结果（<c>Location</c>／<c>Location[]</c>／<c>LocationLink[]</c>／<c>null</c>）规范成位置列表。
    /// </summary>
    /// <param name="payload">原始的 <c>textDocument/definition|references|implementation</c> 结果。</param>
    /// <returns>规范化后的位置（<c>null</c>／空数组给出空列表）。</returns>
    /// <exception cref="LspError">当某个元素既不是 <c>Location</c> 也不是 <c>LocationLink</c>。</exception>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 两种形状要能同时处理：</b>
    /// </para>
    /// <list type="bullet">
    /// <item><b><c>Location</c></b>：<c>uri</c> + <c>range</c>；</item>
    /// <item><b><c>LocationLink</c></b>：<c>targetUri</c> + <c>targetSelectionRange</c>
    /// （还有 <c>targetRange</c>，但**取 <c>targetSelectionRange</c>**——那是"跳过去选中哪一段"）。</item>
    /// </list>
    /// <para>
    /// <b>⚠️ 判形状的顺序是先 <c>LocationLink</c> 后 <c>Location</c>。</b> 反了不会出错（两者字段不重叠），
    /// 但如果将来 <c>Location</c> 也带上 <c>targetUri</c>，顺序就决定了行为——
    /// 先判更专的那个形状是稳妥的默认。
    /// </para>
    /// <para>
    /// <b>⚠️ <c>undefined</c> 要抛、<c>null</c> 返回空。</b> 这个区别是上游刻意做的：
    /// <c>null</c> 是"没有结果"（合法的"没找到"），<c>undefined</c> 是"响应里没这个字段"
    /// （说明服务端回了个不完整的响应）。
    /// </para>
    /// </remarks>
    public static IReadOnlyList<LspLocation> NormalizeLocations(JsonElement payload)
    {
        // ⚠️ null = "没找到"（合法）；Undefined = 响应里缺字段（畸形）。
        if (payload.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            if (payload.ValueKind == JsonValueKind.Undefined)
            {
                throw Malformed("LSP navigation result was missing");
            }

            return [];
        }

        var elements = payload.ValueKind == JsonValueKind.Array
            ? payload.EnumerateArray().ToArray()
            : [payload];

        var locations = new List<LspLocation>(elements.Length);
        foreach (var element in elements)
        {
            if (element.ValueKind != JsonValueKind.Object)
            {
                throw Malformed("LSP navigation result contained a non-object entry");
            }

            if (TryReadLocationLink(element, out var link))
            {
                locations.Add(link);
            }
            else if (TryReadLocation(element, out var location))
            {
                locations.Add(location);
            }
            else
            {
                throw Malformed("LSP navigation result contained neither a Location nor a LocationLink");
            }
        }

        return locations;
    }

    /// <summary>
    /// 把 <c>Hover</c>（或 <c>null</c>）规范成本仓的悬停结果。
    /// </summary>
    /// <param name="payload">原始的 <c>textDocument/hover</c> 结果。</param>
    /// <returns>规范化后的悬停；无内容时为 <see langword="null"/>。</returns>
    /// <exception cref="LspError">当载荷结构不合法。</exception>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 三种 <c>contents</c> 编码都要认：</b>
    /// </para>
    /// <list type="bullet">
    /// <item><b><c>MarkupContent</c></b>：<c>{kind: 'markdown'|'plaintext', value: string}</c> ⇒ 取 <c>value</c>；</item>
    /// <item><b><c>MarkedString</c> 的字符串形态</b> ⇒ 原样；</item>
    /// <item><b><c>MarkedString</c> 的对象形态</b>：<c>{language, value}</c> ⇒ 渲染成围栏代码块；</item>
    /// <item><b>数组</b> ⇒ 逐项渲染后**用空行连接**。</item>
    /// </list>
    /// <para>
    /// <b>⚠️ 空内容返回 <see langword="null"/> 而不是空字符串。</b> 上游：*"or <c>null</c> when there is
    /// no content"*。空串会被下游当成"有一块空白的悬停"，而 <c>null</c> 是"没有悬停"——
    /// 前者会让 UI 显示一个空气泡。
    /// </para>
    /// </remarks>
    public static LspHover? NormalizeHover(JsonElement payload)
    {
        if (payload.ValueKind == JsonValueKind.Null) return null;
        if (payload.ValueKind == JsonValueKind.Undefined)
        {
            throw Malformed("LSP hover result was missing");
        }

        if (payload.ValueKind != JsonValueKind.Object)
        {
            throw Malformed("LSP hover result was not an object");
        }

        var contents = RenderHoverContents(payload);
        if (contents.Length == 0) return null;

        if (!payload.TryGetProperty("range", out var range) || range.ValueKind == JsonValueKind.Null)
        {
            return new LspHover(contents);
        }

        if (!TryReadRange(range, out var parsed))
        {
            throw Malformed("LSP hover result contained a malformed range");
        }

        return new LspHover(contents, parsed);
    }

    /// <summary>取一个操作对应的能力字段。</summary>
    /// <param name="capabilities">能力对象。</param>
    /// <param name="operation">操作。</param>
    /// <returns>该字段的 JSON 值；缺失时返回 <see cref="JsonValueKind.Undefined"/> 的元素。</returns>
    private static JsonElement CapabilityValue(JsonElement capabilities, LspOperation operation)
    {
        var name = operation switch
        {
            LspOperation.GoToDefinition => "definitionProvider",
            LspOperation.FindReferences => "referencesProvider",
            LspOperation.GoToImplementation => "implementationProvider",
            LspOperation.Hover => "hoverProvider",
            _ => throw new InvalidOperationException($"unreachable LSP operation {operation}"),
        };

        return capabilities.ValueKind == JsonValueKind.Object
            && capabilities.TryGetProperty(name, out var value)
                ? value
                : default;
    }

    /// <summary>一个能力字段是否表示"支持"。</summary>
    /// <param name="value">字段值。</param>
    /// <returns>支持时为 <see langword="true"/>。</returns>
    /// <remarks>
    /// <b>⚠️ 规则是"存在且不是 <c>false</c>"。</b> 上游：present when <c>true</c> or an options object。
    /// **<c>null</c> 也不支持**（JSON 里显式写 <c>null</c> 等于"没声明"）。
    /// </remarks>
    private static bool SupportsCapability(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.True => true,
        // ⚠️ 选项对象也算支持——很多服务端用 `{workDoneProgress: true}` 而不是裸 true。
        JsonValueKind.Object => true,
        _ => false,
    };

    /// <summary>尝试按 <c>LocationLink</c> 读取。</summary>
    /// <param name="element">候选对象。</param>
    /// <param name="location">读出的位置。</param>
    /// <returns>成功时为 <see langword="true"/>。</returns>
    private static bool TryReadLocationLink(JsonElement element, out LspLocation location)
    {
        location = null!;
        if (!element.TryGetProperty("targetUri", out var uri)
            || uri.ValueKind != JsonValueKind.String
            || !element.TryGetProperty("targetSelectionRange", out var selection)
            || !TryReadRange(selection, out var range))
        {
            return false;
        }

        location = new LspLocation(uri.GetString()!, range);
        return true;
    }

    /// <summary>尝试按 <c>Location</c> 读取。</summary>
    /// <param name="element">候选对象。</param>
    /// <param name="location">读出的位置。</param>
    /// <returns>成功时为 <see langword="true"/>。</returns>
    private static bool TryReadLocation(JsonElement element, out LspLocation location)
    {
        location = null!;
        if (!element.TryGetProperty("uri", out var uri)
            || uri.ValueKind != JsonValueKind.String
            || !element.TryGetProperty("range", out var rangeElement)
            || !TryReadRange(rangeElement, out var range))
        {
            return false;
        }

        location = new LspLocation(uri.GetString()!, range);
        return true;
    }

    /// <summary>尝试读取一个区间。</summary>
    /// <param name="element">候选对象。</param>
    /// <param name="range">读出的区间。</param>
    /// <returns>成功时为 <see langword="true"/>。</returns>
    private static bool TryReadRange(JsonElement element, out LspRange range)
    {
        range = default;
        if (element.ValueKind != JsonValueKind.Object
            || !element.TryGetProperty("start", out var startElement)
            || !element.TryGetProperty("end", out var endElement)
            || !TryReadPosition(startElement, out var start)
            || !TryReadPosition(endElement, out var end))
        {
            return false;
        }

        range = new LspRange(start, end);
        return true;
    }

    /// <summary>尝试读取一个位置。</summary>
    /// <param name="element">候选对象。</param>
    /// <param name="position">读出的位置。</param>
    /// <returns>成功时为 <see langword="true"/>。</returns>
    /// <remarks>
    /// <b>⚠️ 坐标必须是**非负整数**。</b> 上游的 <c>isProtocolCoordinate</c> 判
    /// <c>Number.isInteger(value) &amp;&amp; value &gt;= 0</c>。
    /// 负坐标与小数都会被拒——**它们会让后续的字符串切片算出越界或半格偏移**。
    /// </remarks>
    private static bool TryReadPosition(JsonElement element, out LspPosition position)
    {
        position = default;
        if (element.ValueKind != JsonValueKind.Object
            || !element.TryGetProperty("line", out var line)
            || !element.TryGetProperty("character", out var character)
            || !IsProtocolCoordinate(line, out var lineValue)
            || !IsProtocolCoordinate(character, out var characterValue))
        {
            return false;
        }

        position = new LspPosition(lineValue, characterValue);
        return true;
    }

    /// <summary>一个 JSON 值是否是非负整数坐标。</summary>
    /// <param name="element">候选值。</param>
    /// <param name="value">读出的值。</param>
    /// <returns>合法时为 <see langword="true"/>。</returns>
    private static bool IsProtocolCoordinate(JsonElement element, out int value)
    {
        value = 0;
        if (element.ValueKind != JsonValueKind.Number) return false;

        // ⚠️ **不能只用 `TryGetInt32`（§601 修正）。**
        //    上游判的是 JS 的 `Number.isInteger(value) && value >= 0`，而在 JS 里
        //    `7.0` **就是**整数（JS 没有整数/浮点之分，`7.0 === 7`）。
        //    但 .NET 的 `JsonElement.TryGetInt32` 对 JSON 字面量 `7.0` 返回 **false**——
        //    它要求文本形态也是整数。于是同一个合法响应在两边行为不同。
        //
        //    这里先尝试 `double` 再判"是否为整数值"，与 JS 语义对齐；
        //    用 `Math.Floor` 比较而不是 `% 1` 比较，避免 `-0.0` 与浮点噪声。
        if (element.TryGetInt32(out var exact))
        {
            if (exact < 0) return false;
            value = exact;
            return true;
        }

        if (!element.TryGetDouble(out var numeric)) return false;
        if (numeric < 0) return false;
        if (numeric != Math.Floor(numeric)) return false;
        // 超出 int 范围的值算畸形（协议坐标不会那么大，而截断会静默错位）。
        if (numeric > int.MaxValue) return false;

        value = (int)numeric;
        return true;
    }

    /// <summary>渲染 <c>Hover.contents</c> 的三种编码。</summary>
    /// <param name="hover">悬停对象。</param>
    /// <returns>渲染后的文本。</returns>
    /// <exception cref="LspError">当结构不合法。</exception>
    private static string RenderHoverContents(JsonElement hover)
    {
        if (!hover.TryGetProperty("contents", out var contents)
            || contents.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            throw Malformed("LSP hover result had no contents");
        }

        if (contents.ValueKind == JsonValueKind.String) return contents.GetString()!;

        if (contents.ValueKind == JsonValueKind.Array)
        {
            var rendered = new List<string>(contents.GetArrayLength());
            foreach (var value in contents.EnumerateArray())
            {
                if (!TryRenderMarkedString(value, out var part))
                {
                    throw Malformed("LSP hover contents contained a malformed MarkedString");
                }

                rendered.Add(part);
            }

            // ⚠️ 用**空行**连接（上游是 join('\n\n')）。
            return string.Join("\n\n", rendered);
        }

        if (contents.ValueKind != JsonValueKind.Object)
        {
            throw Malformed("LSP hover contents were not MarkupContent, MarkedString, or an array");
        }

        // MarkupContent：{kind, value}
        if (contents.TryGetProperty("kind", out var kind)
            && kind.ValueKind == JsonValueKind.String
            && kind.GetString() is "markdown" or "plaintext")
        {
            if (!contents.TryGetProperty("value", out var value)
                || value.ValueKind != JsonValueKind.String)
            {
                throw Malformed("LSP hover MarkupContent value was not a string");
            }

            return value.GetString()!;
        }

        // 对象形态的 MarkedString：{language, value}
        if (TryRenderMarkedString(contents, out var marked)) return marked;

        throw Malformed("LSP hover contents were not MarkupContent, MarkedString, or an array");
    }

    /// <summary>渲染一个 <c>MarkedString</c>。</summary>
    /// <param name="value">候选值。</param>
    /// <param name="rendered">渲染结果。</param>
    /// <returns>成功时为 <see langword="true"/>。</returns>
    /// <remarks>
    /// <b>⚠️ 对象形态渲染成围栏代码块，格式是 <c>```lang\nvalue\n```</c>。</b>
    /// 上游的模板逐字是 <c>`\`\`\`${language}\n${value}\n\`\`\``</c>——
    /// 结尾的换行不能省，否则多段拼接时最后一行会与下一个围栏粘在一起。
    /// </remarks>
    private static bool TryRenderMarkedString(JsonElement value, out string rendered)
    {
        rendered = string.Empty;

        if (value.ValueKind == JsonValueKind.String)
        {
            rendered = value.GetString()!;
            return true;
        }

        if (value.ValueKind != JsonValueKind.Object) return false;

        if (!value.TryGetProperty("language", out var language)
            || language.ValueKind != JsonValueKind.String
            || !value.TryGetProperty("value", out var body)
            || body.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        rendered = $"```{language.GetString()}\n{body.GetString()}\n```";
        return true;
    }

    /// <summary>构造一条"服务端返回畸形"的失败。</summary>
    /// <param name="message">说明。</param>
    /// <returns>异常。</returns>
    private static LspError Malformed(string message) =>
        new(message, LspErrorCode.MalformedResponse);
}
