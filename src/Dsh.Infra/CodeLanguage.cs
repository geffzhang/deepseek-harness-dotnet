namespace Dsh.Infra;

/// <summary>
/// 文件扩展名到语法高亮语言的**唯一**映射表（上游
/// <c>packages/util/code-language/src/index.ts</c>，233 行、2 个纯函数 ＋ 三张表；
/// 判据 <c>packages/util/code-language/tests/code-language.spec.ts</c> 15 条 <c>it</c>，
/// 其中两条是 <c>it.each</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 本片边界：</b> §449 尾主推荐量 <c>structured.ts</c> 的 schema 子集校验——
/// 那个校验器在 <c>packages/core/tools/src/json-schema.ts</c>，而本仓 <c>Dsh.Tools</c>
/// **早已整族落过**（<c>JsonSchemaGuard</c> 675 行／<c>JsonSchemaValueValidation</c> 590 行／
/// <c>JsonSchemaError</c>／<c>JsonSchemaNode</c>／<c>AuthorSchema</c> 721 行，共 2165 行实现
/// ＋ 35 条判据）⇒ 按 §198 不重复报数。<c>catalog.ts</c> 仍差事件类型 ＋ 投影定义。
/// 换到 <c>util/code-language</c>：判据**全部直呼**三个导出、输入是纯路径字符串 ⇒
/// 零新增依赖 ⇒ 落它。高亮渲染器本身（Shiki）与预览注册表**不提供方法、不假装成功**。
/// </para>
/// <para>
/// <b>⚠️ 判重：</b> 全仓 <c>src/</c>／<c>test/</c> 里 <c>LanguageForPath</c>／
/// <c>ReadLangHintForPath</c>／<c>CodeHighlightExtensions</c>／<c>LangHint</c> 零引用。
/// </para>
/// <para>
/// <b>⚠️ 形状差按 §198 改钉等价后果、不新增号：</b>
/// </para>
/// <list type="number">
/// <item>
/// 上游三张表是 <c>Readonly&lt;Record&lt;string, readonly string[]&gt;&gt;</c> 与
/// <c>Map</c>；本仓用 <see cref="IReadOnlyDictionary{TKey,TValue}"/> 与
/// <see cref="Dictionary{TKey,TValue}"/> ＋ <c>StringComparer.Ordinal</c>。
/// </item>
/// <item>
/// <b>「用 Map 而不是对象」那条纪律在 C# 是天然满足的</b>——<see cref="Dictionary{TKey,TValue}"/>
/// 不查原型链，`foo.constructor` 与 `foo.__proto__` 天然 miss。上游为这件事写了两处
/// 长注释并有两档判据（`unknown suffix` 与 `extension is an Object.prototype key`）；
/// 本仓**保留这两档判据**（它们钉的是行为后果，即「那些名字必须 miss」），
/// 但在注释里写明「C# 侧不需要额外守卫」——这正是载体差与行为差的分别。
/// </item>
/// <item>
/// 上游 <c>extensionForPath</c> 是模块私有函数；本仓同样收成私有
/// <c>ExtensionForPath</c>，只通过两个公开函数观察。
/// </item>
/// <item>
/// 上游返回 <c>undefined</c> 表示「认不出」；本仓返回 <see langword="null"/>
/// （判据断言 <c>null</c>）。
/// </item>
/// </list>
/// </remarks>
public static class CodeLanguage
{
    /// <summary>
    /// 每个规范语言 id 下被认出的扩展名（小写、不含点）。
    /// </summary>
    /// <remarks>
    /// <b>顺序不影响语义，但 <c>CodeHighlightExtensions</c> 的枚举顺序依赖它</b>——
    /// 上游 <c>[...LANGUAGES.keys()]</c> 的展开顺序就是「表里首次出现的顺序」。
    /// </remarks>
    private static readonly (string Language, string[] Extensions)[] LanguageExtensions =
    [
        ("typescript", ["ts", "tsx", "mts", "cts"]),
        ("javascript", ["js", "jsx", "mjs", "cjs"]),
        ("shellscript", ["sh", "bash", "zsh"]),
        ("fish", ["fish"]),
        ("json", ["json", "jsonc", "jsonl", "ndjson", "ipynb"]),
        ("csv", ["csv"]),
        ("python", ["py", "pyw", "pyi"]),
        ("ruby", ["rb", "rake", "gemspec"]),
        ("go", ["go"]),
        ("rust", ["rs"]),
        ("java", ["java"]),
        ("c", ["c", "h"]),
        ("cpp", ["cc", "cpp", "cxx", "hh", "hpp", "hxx"]),
        ("csharp", ["cs"]),
        ("kotlin", ["kt", "kts"]),
        ("swift", ["swift"]),
        ("php", ["php"]),
        ("yaml", ["yaml", "yml"]),
        ("toml", ["toml"]),
        ("ini", ["ini", "conf", "cfg", "properties"]),
        ("dotenv", ["env"]),
        ("log", ["log"]),
        ("diff", ["diff", "patch"]),
        ("http", ["http"]),
        ("markdown", ["md", "markdown"]),
        ("mdx", ["mdx"]),
        ("rst", ["rst"]),
        ("latex", ["tex", "sty", "cls"]),
        ("bibtex", ["bib"]),
        ("asciidoc", ["adoc"]),
        ("html", ["html", "htm", "xhtml"]),
        ("css", ["css"]),
        ("scss", ["scss"]),
        ("less", ["less"]),
        ("sql", ["sql"]),
        ("xml", ["xml", "xsd", "xsl", "xslt", "plist", "svg"]),
        ("lua", ["lua"]),
        ("bat", ["bat", "cmd"]),
        ("powershell", ["ps1", "psm1", "psd1"]),
        ("r", ["r"]),
        ("julia", ["jl"]),
        ("dart", ["dart"]),
        ("scala", ["scala"]),
        ("clojure", ["clj", "cljs", "edn"]),
        ("erlang", ["erl", "hrl"]),
        ("elixir", ["ex", "exs"]),
        ("haskell", ["hs"]),
        ("fsharp", ["fs", "fsi", "fsx"]),
        ("vb", ["vb"]),
        ("perl", ["pl", "pm"]),
        ("verilog", ["v"]),
        ("system-verilog", ["sv", "svh"]),
        ("graphql", ["graphql", "gql"]),
        ("proto", ["proto"]),
        ("hcl", ["tf", "tfvars", "hcl"]),
        ("nix", ["nix"]),
        ("vue", ["vue"]),
        ("svelte", ["svelte"]),
        ("make", ["makefile", "mk"]),
        ("cmake", ["cmake"]),
        ("groovy", ["gradle", "groovy"]),
    ];

    /// <summary>小写扩展名 → 规范语言 id。</summary>
    /// <remarks>
    /// <b>必须是 <see cref="Dictionary{TKey,TValue}"/>，不能是「先查对象再查原型」那种形状。</b>
    /// 上游为此特意用 <c>Map</c>：一个扩展名恰好是 <c>Object.prototype</c> 成员的路径
    /// （<c>foo.constructor</c>、<c>foo.__proto__</c>）必须 <b>miss</b>，
    /// 否则调用方会拿到一个非字符串的语言值。C# 的字典天然不查原型链，
    /// 但判据仍然保留这两档——它们钉的是**行为后果**。
    /// </remarks>
    private static readonly Dictionary<string, string> Languages = BuildLanguages();

    /// <summary>每个规范语言 id 对应的短 id（读卡持久化的 <c>lang</c> 值）。</summary>
    /// <remarks>
    /// 键是**规范 id**，不是不可信的扩展名 ⇒ 对象查找不可能命中原型成员。
    /// 少数「后缀比自己语言名更好」的例外在 <see cref="ReadLangByExtension"/> 里覆盖。
    /// </remarks>
    private static readonly Dictionary<string, string> ShortByLanguage = new(StringComparer.Ordinal)
    {
        ["typescript"] = "ts",
        ["javascript"] = "js",
        ["shellscript"] = "sh",
        ["fish"] = "fish",
        ["json"] = "json",
        ["csv"] = "csv",
        ["python"] = "py",
        ["ruby"] = "rb",
        ["go"] = "go",
        ["rust"] = "rs",
        ["java"] = "java",
        ["c"] = "c",
        ["cpp"] = "cpp",
        ["csharp"] = "cs",
        ["kotlin"] = "kotlin",
        ["swift"] = "swift",
        ["php"] = "php",
        ["yaml"] = "yaml",
        ["toml"] = "toml",
        ["ini"] = "ini",
        ["dotenv"] = "env",
        ["log"] = "log",
        ["diff"] = "diff",
        ["http"] = "http",
        ["markdown"] = "md",
        ["mdx"] = "mdx",
        ["rst"] = "rst",
        ["latex"] = "tex",
        ["bibtex"] = "bib",
        ["asciidoc"] = "adoc",
        ["html"] = "html",
        ["css"] = "css",
        ["scss"] = "scss",
        ["less"] = "less",
        ["sql"] = "sql",
        ["xml"] = "xml",
        ["lua"] = "lua",
        ["bat"] = "bat",
        ["powershell"] = "ps1",
        ["r"] = "r",
        ["julia"] = "jl",
        ["dart"] = "dart",
        ["scala"] = "scala",
        ["clojure"] = "clj",
        ["erlang"] = "erl",
        ["elixir"] = "ex",
        ["haskell"] = "hs",
        ["fsharp"] = "fs",
        ["vb"] = "vb",
        ["perl"] = "pl",
        ["verilog"] = "v",
        ["system-verilog"] = "sv",
        ["graphql"] = "graphql",
        ["proto"] = "proto",
        ["hcl"] = "hcl",
        ["nix"] = "nix",
        ["vue"] = "vue",
        ["svelte"] = "svelte",
        ["make"] = "make",
        ["cmake"] = "cmake",
        ["groovy"] = "groovy",
    };

    /// <summary>
    /// 「后缀名自己比语言名更好」的那几个例外（键是扩展名，值是已持久化的字面量）。
    /// </summary>
    /// <remarks>
    /// <b>这些值已经在录过的会话里，不许改。</b> 两个 JSX 变体保留自己的后缀；
    /// <c>tf</c> 比 <c>hcl</c> 好、<c>gradle</c> 比 <c>groovy</c> 好。
    /// </remarks>
    private static readonly Dictionary<string, string> ReadLangByExtension = new(StringComparer.Ordinal)
    {
        ["tsx"] = "tsx",
        ["jsx"] = "jsx",
        ["tf"] = "tf",
        ["tfvars"] = "tfvars",
        ["gradle"] = "gradle",
    };

    /// <summary>所有被认出的文件后缀，每个一条（上游 <c>CODE_HIGHLIGHT_EXTENSIONS</c>）。</summary>
    /// <remarks>
    /// 文档预览注册表用它认领「由 Code 渲染的正文」。
    /// <b>顺序是「表里首次出现的顺序」</b>——上游是 <c>[...LANGUAGES.keys()]</c>。
    /// </remarks>
    public static IReadOnlyList<string> CodeHighlightExtensions { get; } =
        [.. Languages.Keys];

    /// <summary>
    /// 从文件名或路径推出语法高亮语言，大小写不敏感（上游 <c>languageForPath</c>）。
    /// </summary>
    /// <param name="path">已解码的文件名或路径。</param>
    /// <returns>规范语言 id；后缀认不出或没有后缀时为 <see langword="null"/>。</returns>
    /// <remarks>
    /// <b>扩展名是最后一段路径里最后一个点之后的文本。</b> 前导点也算分隔符，
    /// 所以 <c>.env</c> 解析成 <c>dotenv</c>，而一个未登记的 dotfile（<c>.gitignore</c>）
    /// 与没有后缀的名字都返回 <see langword="null"/>。两种路径分隔符都认，
    /// 所以 <c>C:\dir\main.PS1</c> 与 <c>dir/main.ps1</c> 解析相同。
    /// </remarks>
    public static string? LanguageForPath(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        var extension = ExtensionForPath(path);
        return extension is null ? null : Languages.GetValueOrDefault(extension);
    }

    /// <summary>
    /// 从读取路径的扩展名推出 Host 读卡持久化的 <c>lang</c> 提示
    /// （上游 <c>readLangHintForPath</c>）。
    /// </summary>
    /// <param name="path">读取上报的、面向模型的路径。</param>
    /// <returns>持久化的语言提示；扩展名不映射到任何语言时为 <see langword="null"/>。</returns>
    /// <remarks>
    /// <b>三档优先级，顺序是契约。</b> 先查 <see cref="ReadLangByExtension"/>
    /// （「后缀自己更好」的例外），再落到 <see cref="ShortByLanguage"/> 的短 id。
    /// 反过来写会让 <c>tsx</c> 被映射成 <c>ts</c>，而录过的会话里存的是 <c>tsx</c>。
    /// </remarks>
    public static string? ReadLangHintForPath(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        var extension = ExtensionForPath(path);
        if (extension is null)
        {
            return null;
        }

        var canonical = Languages.GetValueOrDefault(extension);
        if (canonical is null)
        {
            return null;
        }

        return ReadLangByExtension.TryGetValue(extension, out var overrideValue)
            ? overrideValue
            : ShortByLanguage.GetValueOrDefault(canonical);
    }

    /// <summary>取最后一段路径里最后一个点之后的文本，小写；没有点时返回 <see langword="null"/>。</summary>
    /// <param name="path">文件名或路径。</param>
    /// <returns>小写扩展名，或 <see langword="null"/>。</returns>
    /// <remarks>
    /// <b>先在整条路径里找最后一个分隔符、再在那一段里找点。</b> 顺序反过来会让
    /// <c>dir.with.dots/file</c> 把 <c>dots/file</c> 当成扩展名。
    /// </remarks>
    private static string? ExtensionForPath(string path)
    {
        var slash = Math.Max(path.LastIndexOf('/'), path.LastIndexOf('\\'));
        var basename = path[(slash + 1)..];
        var dot = basename.LastIndexOf('.');
        return dot < 0 ? null : basename[(dot + 1)..].ToLowerInvariant();
    }

    private static Dictionary<string, string> BuildLanguages()
    {
        var languages = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (language, extensions) in LanguageExtensions)
        {
            foreach (var extension in extensions)
            {
                // ⚠️ 同一扩展名只能归属一个语言（判据「lists every recognized suffix
                // exactly once」＋「resolves each listed suffix back to a language」钉这一点）。
                // 重复就是表写错了，宁可在构造期炸。
                if (!languages.TryAdd(extension, language))
                {
                    throw new InvalidOperationException(
                        $"code-language: extension \"{extension}\" is declared twice");
                }
            }
        }

        return languages;
    }
}
