using System.Globalization;
using Dsh.Config;
using Dsh.Schema;

namespace Dsh.Boot.AppBoot;

/// <summary>一个被发现的条目在文档里的状态（上游 <c>'schema' | 'partial' | 'absent' | 'unsupported' | 'error'</c>）。</summary>
/// <remarks>
/// <b>它是 <c>x-cordis.complete</c> 的三个条件之一</b>：<see cref="Partial"/>、<see cref="Unsupported"/>、
/// <see cref="Error"/> 任意一个出现，整份文档就不完整。<see cref="Absent"/> 不影响它——"这个插件没声明 Config"
/// 是正常情形，不是缺陷。
/// </remarks>
public enum ConfigSchemaEntryStatus
{
    /// <summary>拿到了原生 schema 并投影成功，且没有 limitation。</summary>
    Schema,

    /// <summary>投影成功但带 limitation（有些语义只能靠原生校验兜）。</summary>
    Partial,

    /// <summary>这个插件没有声明 Config。</summary>
    Absent,

    /// <summary>声明了 Config，但不是原生 Schemastery 节点。</summary>
    Unsupported,

    /// <summary>读声明或投影时失败。</summary>
    Error,
}

/// <summary>原生 Loader 容器（上游 <c>'group' | 'include'</c>）。</summary>
/// <remarks>
/// <b>容器的 <c>config</c> 不是普通插件配置</b>：它是子条目列表或 include 描述，所以文档给它挂
/// <c>entryList</c> / <c>includeConfig</c> 而不是投影出来的 <c>configN</c>。
/// </remarks>
public enum ConfigSchemaTree
{
    /// <summary><c>cordis:group</c>。</summary>
    Group,

    /// <summary><c>cordis:include</c>。</summary>
    Include,
}

/// <summary>一条诊断的级别。</summary>
public enum ConfigSchemaDiagnosticLevel
{
    /// <summary>不拦生成，只说明"这份 schema 覆盖不到"。</summary>
    Warning,

    /// <summary>让 <c>x-cordis.complete</c> 变成 <see langword="false"/>。</summary>
    Error,
}

/// <summary>一条发现/投影期的诊断（上游 <c>ConfigSchemaDiagnostic</c>）。</summary>
/// <param name="Level">级别。</param>
/// <param name="Message">给用户看的那句话。</param>
/// <remarks>
/// <b><see cref="Path"/> 是可选的，而它是排序键。</b> 生成末尾按条目在文档里的位置重排诊断，
/// 没有 path 的排在最前面（上游拿 <c>-1</c> 当他们位置）。
/// </remarks>
public sealed record ConfigSchemaDiagnostic(ConfigSchemaDiagnosticLevel Level, string Message)
{
    /// <summary>发现树里的结构位置（<c>/0/include/1</c> 这种）。</summary>
    public string? Path { get; init; }
}

/// <summary>一个被发现的条目（上游 <c>CollectedConfigEntry</c>）。</summary>
/// <remarks>
/// <para>
/// <b>它是 <see langword="class"/> 而不是 <see langword="record"/> 是有理由的。</b> 上游用
/// <c>Map&lt;CollectedConfigEntry, ConfigSchemaEntry&gt;</c> 把"输入条目"对到"输出条目"，
/// 而 <c>targets</c> 里放的是<b>同一批对象</b>（补丁目标索引指回复合出来的那一行）。
/// 换成值相等就会在"两行结构一样"时把补丁约束挂错行——上游靠的是引用。
/// </para>
/// <para>
/// <b><see cref="Native"/> 不进文档。</b> 上游 <c>const { native, ...output } = entry</c> 把它剥掉，
/// 因为原生 schema 是 Schemastery 节点，序列化出来是垃圾。
/// </para>
/// </remarks>
public sealed class ConfigSchemaEntry
{
    /// <summary>发现树里的结构位置。</summary>
    public required string Path { get; init; }

    /// <summary>字面 id（行里没写就没有）。</summary>
    public string? Id { get; init; }

    /// <summary>字面的插件名；畸形行可能没有。</summary>
    public string? Name { get; init; }

    /// <summary>收集期给出的状态；投影成功后由文档覆盖。</summary>
    public ConfigSchemaEntryStatus Status { get; init; }

    /// <summary>原生 Loader 容器身份。</summary>
    public ConfigSchemaTree? Tree { get; init; }

    /// <summary>指向 <c>$defs</c> 里的一条（文档生成时填）。</summary>
    public string? ConfigRef { get; init; }

    /// <summary>原生 schema 节点；只用于投影，不进文档。</summary>
    public SchemaNode? Native { get; init; }
}

/// <summary>一次生成的结果（上游 <c>ConfigSchemaDump</c>）。</summary>
/// <param name="Document">整份 JSON Schema 文档，可以直接交给 <see cref="JsonConfig.Dump(object?)"/>。</param>
/// <param name="Profile">生成它时用的 profile 名。</param>
/// <param name="Complete">三个条件都成立时为 <see langword="true"/>。</param>
/// <param name="Entries">条目表（与 <paramref name="Document"/> 里那份是同一批值的两种形态）。</param>
/// <param name="Diagnostics">已按条目位置重排过的诊断。</param>
/// <remarks>
/// <b><paramref name="Entries"/> 不是另一份数据。</b> 文档里的 <c>x-cordis.entries</c> 就是拿这一批
/// 即时渲染出来的——两处只有一种真源，所以不会出现"改了这边没改那边"。
/// </remarks>
public sealed record ConfigSchemaDump(
    JsonMap Document,
    string Profile,
    bool Complete,
    IReadOnlyList<ConfigSchemaEntry> Entries,
    IReadOnlyList<ConfigSchemaDiagnostic> Diagnostics)
{
    /// <summary>文档里的 <c>$defs</c>（引用解析的目标表）。</summary>
    public JsonMap Definitions => (JsonMap)Document["$defs"]!;
}

/// <summary>把若干投影结果与条目拼成一份 JSON Schema 文档（上游 <c>document.ts</c>）。</summary>
/// <remarks>
/// <para>
/// <b>这一层的产物是"一份能读懂自己局限的 schema"</b>：未知插件名保持开放（只挂
/// <c>unknownConfig</c>），已知插件才加约束；投影覆盖不到的语义写进 <c>x-cordis.diagnostics</c>，
/// 并让该条变成 <c>partial</c>、让整份文档 <c>complete: false</c>。
/// </para>
/// <para>
/// <b>两个容易读错的规则。</b> ① <c>$defs.entry</c> 的每条规则都以插件名为前提（<c>if name == X</c>），
/// 同一个名字有多种解析时判据是 <b>union</b>，因为模块解析取决于它所在的树；② <c>$defs.patch</c>
/// 的约束只对<b>根树当前索引</b>里的 id 成立，include 里的 id 有自己的一份索引。
/// </para>
/// <para>
/// <b>上游这里 <c>await createConfigProjector()</c>，本仓不用。</b> 那边异步是因为要动态
/// <c>import('ajv')</c> 与动态加载正则检查；本仓两者都是同步构造，所以投影器由调用方传进来
/// （不给就用真的）。这是载体差，不是行为差。
/// </para>
/// </remarks>
public static class ConfigSchemaDocument
{
    private const string EntryListRef = "#/$defs/entryList";
    private const string IncludeConfigRef = "#/$defs/includeConfig";
    private const string UnknownConfigRef = "#/$defs/unknownConfig";
    private const string RefPrefix = "#/$defs/";

    private const string UnknownConfigComment =
        "No projected Config schema is available; this is unknown configuration, not a prohibition on fields.";

    private const string PatchStructureDescription =
        "An insert appends entries, optionally inside the group identified by id. Other patches replace supplied "
        + "fields; config is replaced wholesale, not deep-merged. A truthy name asserts the existing plugin name "
        + "rather than renaming it. Unknown targets and non-insert patches without a nonempty id are warned and skipped.";

    private const string IncludeConfigDescription =
        "Native Include configuration stays literal. initial is used only when the file is absent. "
        + "Included files have their own module-resolution base and patch target index.";

    private const string IncludePathDescription =
        "YAML/JSON filename resolved relative to the owning Loader tree. This field is literal, not a !!js expression.";

    private const string EntryDescription =
        "Loader entry. Unknown metadata and plugin names are accepted; plugin-specific validation is available only "
        + "for the names collected in this profile. Distinct resolutions of one name use a union of their schemas.";

    private const string DocumentDescription =
        "Describes the parsed entry-list YAML printed by --dump-config. Use $defs.patchList for a profile/home/CLI "
        + "overlay. Parse !!js with the Cordis entry-list YAML dialect. Expression results, service dependencies, "
        + "plugin startup checks, and sequence-dependent patch targets still require runtime validation.";

    private const string DocumentComment =
        "Bundle, profile, home, and CLI layers apply in that order. A patch config replaces the whole config. "
        + "JSON Schema defaults are annotations; Schemastery validates a fallback on null/omission unless required "
        + "rejects it first. Schemastery unions select the first successful branch. Root patch id constraints "
        + "describe the current index, not ids introduced or changed by earlier patches. Include-local patches have "
        + "a separate index. Relative plugin insertions require their source patch directory; this document does not "
        + "infer future overlay locations.";

    /// <summary>生成整份文档。</summary>
    /// <param name="profile">选中的 profile 名。</param>
    /// <param name="collected">已经发现出来的条目（含 include 的后代），顺序即文档顺序。</param>
    /// <param name="targets">根树的补丁目标索引（<c>id → 条目</c>，后到覆盖先到），<b>不含</b> include 内部的 id。</param>
    /// <param name="initialDiagnostics">调用方在此之前攒下的诊断；会被复制，不会被改写。</param>
    /// <param name="projector">投影器；不给就现造一个（与上游一致：每次生成一份独立的投影状态）。</param>
    /// <returns>文档与它的两种视图。</returns>
    public static ConfigSchemaDump Build(
        string profile,
        IReadOnlyList<ConfigSchemaEntry> collected,
        IEnumerable<KeyValuePair<string, ConfigSchemaEntry>> targets,
        IReadOnlyList<ConfigSchemaDiagnostic> initialDiagnostics,
        SchemaProjector? projector = null)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(collected);
        ArgumentNullException.ThrowIfNull(targets);
        ArgumentNullException.ThrowIfNull(initialDiagnostics);

        projector ??= new SchemaProjector();

        var diagnostics = new List<ConfigSchemaDiagnostic>(initialDiagnostics);
        var definitions = new JsonMap();
        definitions.Set("loaderExpression", SchemaProjector.LoaderExpressionSchema);
        definitions.Set("entryMetadata", Map(("type", "object"), ("properties", Metadata())));
        definitions.Set("entryList", Map(("type", "array"), ("items", Ref("entry"))));
        definitions.Set("patchList", Map(("type", "array"), ("items", Ref("patch"))));
        definitions.Set("unknownConfig", Map(("$comment", UnknownConfigComment)));
        definitions.Set("includeConfig", IncludeConfig());
        definitions.Set("includePatch", PatchStructure());

        var entries = new List<ConfigSchemaEntry>();
        var outputByEntry = new Dictionary<ConfigSchemaEntry, ConfigSchemaEntry>(ReferenceEqualityComparer.Instance);
        var projections = new Dictionary<SchemaNode, ProjectionSlot>();
        var trees = new HashSet<string>(StringComparer.Ordinal) { EntryListRef, IncludeConfigRef };
        var requiredConfigs = new HashSet<string>(trees, StringComparer.Ordinal);
        var names = new ChoiceTable();
        names.Add("cordis:group", EntryListRef);
        names.Add("cordis:include", IncludeConfigRef);

        foreach (var entry in collected)
        {
            var status = entry.Status;
            string? configRef = null;
            if (entry.Tree is { } tree)
            {
                configRef = tree == ConfigSchemaTree.Group ? EntryListRef : IncludeConfigRef;
            }
            else if (entry.Native is { } native)
            {
                if (!projections.TryGetValue(native, out var slot))
                {
                    var name = "config" + projections.Count.ToString(CultureInfo.InvariantCulture);
                    try
                    {
                        var result = projector.Project(native, name);
                        definitions.Set(name, result.Schema);
                        foreach (var (key, value) in result.Definitions)
                        {
                            definitions.Set(key, value);
                        }

                        slot = new ProjectionSlot(
                            RefPrefix + name,
                            result.AcceptsMissing == MissingAcceptance.Rejects,
                            result.Limitations);
                        projections[native] = slot;
                    }
                    catch (Exception error)
                    {
                        // 上游是裸 catch：投影器的任何失败都变成一条 error 诊断，而不是让整份文档失败。
                        // 一条插件声明炸掉时，其余条目仍然应该出现在文档里。
                        status = ConfigSchemaEntryStatus.Error;
                        diagnostics.Add(new ConfigSchemaDiagnostic(ConfigSchemaDiagnosticLevel.Error, error.Message)
                        {
                            Path = entry.Path,
                        });
                    }
                }

                if (slot is not null)
                {
                    configRef = slot.Reference;
                    status = slot.Limitations.Count > 0 ? ConfigSchemaEntryStatus.Partial : ConfigSchemaEntryStatus.Schema;
                    if (slot.Required)
                    {
                        _ = requiredConfigs.Add(slot.Reference);
                    }

                    foreach (var message in slot.Limitations)
                    {
                        diagnostics.Add(new ConfigSchemaDiagnostic(ConfigSchemaDiagnosticLevel.Warning, message)
                        {
                            Path = entry.Path,
                        });
                    }
                }
            }

            configRef ??= UnknownConfigRef;
            var output = new ConfigSchemaEntry
            {
                Path = entry.Path,
                Id = entry.Id,
                Name = entry.Name,
                Status = status,
                Tree = entry.Tree,
                ConfigRef = configRef,
            };
            entries.Add(output);
            outputByEntry[entry] = output;
            if (entry.Name is not null)
            {
                names.Add(entry.Name, configRef);
            }
        }

        // Loader 不会初始化一条 disabled 的行（除非 group: true 强制它），所以那条的 config 可以缺席。
        var dormant = Map(
            ("properties", Map(
                ("disabled", Map(("anyOf", List(Map(("const", true)), Ref("loaderExpression"))))),
                ("group", Map(("not", Map(("const", true))))))),
            ("required", List("disabled")));

        var entryRules = new List<object?>();
        foreach (var (name, choices) in names.Entries)
        {
            // ⚠️ 这里是 { $ref: <完整引用> }，不是 Ref(<裸名字>)：choices 里存的是 '#/$defs/…'，
            // 两套表示混用会拼出 '#/$defs/#/$defs/entryList'（一条永远解析不到的悬空引用）。
            var validated = Map(("properties", Map(("config", Map(("anyOf", choices.Select(reference => (object?)Map(("$ref", reference))).ToList()))))));
            object? then = validated;
            if (choices.All(requiredConfigs.Contains))
            {
                var branch = Map(("if", dormant), ("else", WithRequired(validated, "config")));

                // 休眠的容器不会建出子节点，所以子节点的声明也不校验 —— 只有"非容器"才往回加那半条规则。
                if (!choices.All(trees.Contains))
                {
                    branch.Set("then", validated);
                }

                then = branch;
            }

            entryRules.Add(Map(
                ("if", Map(("properties", Map(("name", Map(("const", name))))), ("required", List("name")))),
                ("then", then)));

            if (choices.Count > 1)
            {
                diagnostics.Add(new ConfigSchemaDiagnostic(
                    ConfigSchemaDiagnosticLevel.Warning,
                    "Plugin " + JsJsonText.Quote(name)
                    + " has multiple collected schemas; entry validation accepts their union because module resolution depends on the owning tree."));
            }
        }

        definitions.Set("entry", Map(
            ("type", "object"),
            ("required", List("name")),
            ("allOf", WithPrefix(Ref("entryMetadata"), entryRules)),
            ("description", EntryDescription)));

        var patchRules = new List<object?>();
        foreach (var (id, target) in targets)
        {
            if (target.Name is null)
            {
                continue;
            }

            var configRef = outputByEntry.TryGetValue(target, out var output) ? output.ConfigRef! : UnknownConfigRef;
            patchRules.Add(Map(
                ("if", Map(
                    ("required", List("id")),
                    ("properties", Map(("id", Map(("const", id))))),
                    ("allOf", List(
                        Map(("not", Map(("required", List("insert"))))),
                        Map(("anyOf", List(
                            Map(("not", Map(("required", List("name"))))),
                            Map(("properties", Map(("name", Map(("enum", List(string.Empty, target.Name)))))))))))))),
                ("then", Map(("properties", Map(("config", Map(("$ref", configRef)))))))));
        }

        var patch = PatchStructure();
        patch.Set("allOf", WithPrefix(Ref("entryMetadata"), patchRules));
        definitions.Set("patch", patch);

        var positions = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var index = 0; index < entries.Count; index++)
        {
            positions[entries[index].Path] = index;
        }

        // 稳定排序：同位置的诊断保持发现顺序（上游 Array.prototype.sort 也是稳定的）。
        var ordered = diagnostics
            .OrderBy(item => item.Path is not null && positions.TryGetValue(item.Path, out var position) ? position : -1)
            .ToList();

        var complete = !ordered.Exists(item => item.Level == ConfigSchemaDiagnosticLevel.Error)
            && !entries.Exists(entry => entry.Status is ConfigSchemaEntryStatus.Partial
                or ConfigSchemaEntryStatus.Unsupported
                or ConfigSchemaEntryStatus.Error)
            && !names.Entries.Any(pair => pair.Choices.Count > 1);

        var document = new JsonMap();
        document.Set("$schema", "https://json-schema.org/draft/2020-12/schema");
        document.Set("title", "Cordis configuration for profile " + profile);
        document.Set("description", DocumentDescription);
        document.Set("$comment", DocumentComment);
        document.Set("type", "array");
        document.Set("items", Ref("entry"));
        document.Set("$defs", definitions);
        document.Set("x-cordis", Map(
            ("profile", profile),
            ("complete", complete),
            ("entries", entries.Select(entry => (object?)Render(entry)).ToList()),
            ("diagnostics", ordered.Select(item => (object?)Render(item)).ToList()),
            ("patchSchema", "#/$defs/patchList")));

        return new ConfigSchemaDump(document, profile, complete, entries, ordered);
    }

    /// <summary>把一条诊断渲染成文档里的形状。</summary>
    /// <param name="diagnostic">诊断。</param>
    /// <returns>有序对象：<c>level</c>、<c>path</c>（有才写）、<c>message</c>。</returns>
    private static JsonMap Render(ConfigSchemaDiagnostic diagnostic)
    {
        var map = new JsonMap();
        map.Set("level", diagnostic.Level == ConfigSchemaDiagnosticLevel.Error ? "error" : "warning");
        if (diagnostic.Path is not null)
        {
            map.Set("path", diagnostic.Path);
        }

        map.Set("message", diagnostic.Message);
        return map;
    }

    /// <summary>把一条条目渲染成文档里的形状（<c>native</c> 不进去）。</summary>
    /// <param name="entry">条目。</param>
    /// <returns>有序对象。</returns>
    /// <remarks>
    /// <b>键序是契约。</b> 上游是"先 <c>{ path, id?, name?, status }</c>，然后收集期补 <c>tree</c>，
    /// 最后文档补 <c>configRef</c>"，所以 <c>tree</c> 在 <c>configRef</c> <b>之前</b>；
    /// 这条顺序在 <c>--dump-config-schema</c> 的黄金输出里能逐字节看到。
    /// </remarks>
    private static JsonMap Render(ConfigSchemaEntry entry)
    {
        var map = new JsonMap();
        map.Set("path", entry.Path);
        if (entry.Id is not null)
        {
            map.Set("id", entry.Id);
        }

        if (entry.Name is not null)
        {
            map.Set("name", entry.Name);
        }

        map.Set("status", entry.Status switch
        {
            ConfigSchemaEntryStatus.Schema => "schema",
            ConfigSchemaEntryStatus.Partial => "partial",
            ConfigSchemaEntryStatus.Absent => "absent",
            ConfigSchemaEntryStatus.Unsupported => "unsupported",
            _ => "error",
        });
        if (entry.Tree is { } tree)
        {
            map.Set("tree", tree == ConfigSchemaTree.Group ? "group" : "include");
        }

        if (entry.ConfigRef is not null)
        {
            map.Set("configRef", entry.ConfigRef);
        }

        return map;
    }

    /// <summary>Loader 条目元数据的字段表（七项注解）。</summary>
    private static JsonMap Metadata() => Map(
        ("id", Map(
            ("type", "string"),
            ("description", "Entry id. Loader generates an id when an entry omits it; patches use the configured id."))),
        ("name", Map(
            ("type", "string"),
            ("description", "Plugin module specifier. Inserted relative plugin paths are anchored beside their patch file."))),
        ("config", new JsonMap()),
        ("group", Map(
            ("type", List("boolean", "null")),
            ("description", "Allows patch indexing and insertion into an entry-list config; does not select the plugin implementation."))),
        ("disabled", Map(
            ("anyOf", List(Map(("type", List("boolean", "null"))), Ref("loaderExpression"))),
            ("description", "Boolean or !!js expression. The Loader coerces other truthy values as disabled; this schema rejects them."))),
        ("inject", Map(("anyOf", List(
            Map(("type", "array"), ("items", Map(("type", "string")))),
            Map(("type", "object")),
            Map(("type", "null")))))),
        ("intercept", Map(("type", List("object", "null")))),
        ("isolate", Map(
            ("type", List("object", "null")),
            ("additionalProperties", Map(("anyOf", List(Map(("const", true)), Map(("type", "string")))))))));

    /// <summary>补丁的公共骨架（元数据 + 插入）。</summary>
    private static JsonMap PatchStructure() => Map(
        ("type", "object"),
        ("allOf", List(Ref("entryMetadata"))),
        ("properties", Map(("insert", Ref("entryList")))),
        ("description", PatchStructureDescription));

    /// <summary><c>cordis:include</c> 的配置形状。</summary>
    private static JsonMap IncludeConfig() => Map(
        ("type", "object"),
        ("required", List("path")),
        ("properties", Map(
            ("path", Map(("type", "string"), ("description", IncludePathDescription))),
            ("initial", Ref("entryList")),
            ("patches", Map(("type", "array"), ("items", Ref("includePatch")))),
            ("enableLogs", Map(("type", "boolean"))))),
        ("description", IncludeConfigDescription));

    /// <summary>浅拷贝并给对象加一条 <c>required</c>。</summary>
    private static JsonMap WithRequired(JsonMap source, string name)
    {
        var copy = source.Copy();
        copy.Set("required", List(name));
        return copy;
    }

    /// <summary>造一个以 <paramref name="first"/> 开头的列表。</summary>
    private static List<object?> WithPrefix(object? first, IEnumerable<object?> rest)
    {
        var list = new List<object?> { first };
        list.AddRange(rest);
        return list;
    }

    /// <summary><c>{ $ref: '#/$defs/…' }</c>。</summary>
    private static JsonMap Ref(string name) => Map(("$ref", RefPrefix + name));

    /// <summary>按给定顺序造一个 JSON 对象。</summary>
    private static JsonMap Map(params (string Key, object? Value)[] pairs)
    {
        var map = new JsonMap();
        foreach (var (key, value) in pairs)
        {
            map.Set(key, value);
        }

        return map;
    }

    /// <summary>造一个 JSON 数组。</summary>
    private static List<object?> List(params object?[] items) => [.. items];

    /// <summary>一次投影的结果（上游那个三元组）。</summary>
    private sealed record ProjectionSlot(string Reference, bool Required, IReadOnlyList<string> Limitations);

    /// <summary>按首次出现排好的"插件名 → 它可能解析到的 define 引用"。</summary>
    /// <remarks>
    /// <b>顺序是契约。</b> 规则表的先后决定了 <c>$defs.entry.allOf</c> 的先后；用
    /// <see cref="Dictionary{TKey,TValue}"/> 的遍历顺序只是"恰好"，所以另存一份 <see cref="List{T}"/>。
    /// </remarks>
    private sealed class ChoiceTable
    {
        private readonly List<string> _order = [];
        private readonly Dictionary<string, List<string>> _choices = new(StringComparer.Ordinal);

        public IReadOnlyList<(string Name, IReadOnlyList<string> Choices)> Entries
        {
            get
            {
                var entries = new List<(string, IReadOnlyList<string>)>(_order.Count);
                foreach (var name in _order)
                {
                    entries.Add((name, _choices[name]));
                }

                return entries;
            }
        }

        public void Add(string name, string reference)
        {
            if (!_choices.TryGetValue(name, out var choices))
            {
                choices = [];
                _choices[name] = choices;
                _order.Add(name);
            }

            if (!choices.Contains(reference, StringComparer.Ordinal))
            {
                choices.Add(reference);
            }
        }
    }
}
