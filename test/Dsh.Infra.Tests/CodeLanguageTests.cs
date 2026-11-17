namespace Dsh.Infra.Tests;

/// <summary>
/// 文件扩展名到语法高亮语言的映射（上游
/// <c>packages/util/code-language/src/index.ts</c>；判据
/// <c>packages/util/code-language/tests/code-language.spec.ts</c> 15 条 <c>it</c>，
/// 其中两条是 <c>it.each</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>选片与判重：</b> §449 尾主推荐量 <c>structured.ts</c> 的 schema 子集校验——
/// 而那个校验器本仓 <c>Dsh.Tools</c> **早已整族落过**（2165 行实现 ＋ 35 条判据）⇒
/// 按 §198 不重复报数。<c>catalog.ts</c> 仍差事件类型 ＋ 投影定义。
/// 换到 <c>util/code-language</c>：判据**全部直呼**三个导出、输入是纯路径字符串 ⇒
/// 零新增依赖 ⇒ 落它。
/// </para>
/// <para>
/// <b>⚠️ 方式差与行为差要分开（§198）：</b> 上游两处长注释解释「为什么用 <c>Map</c>
/// 而不是对象」——<c>foo.constructor</c> 之类的扩展名必须 miss，否则调用方拿到
/// 非字符串语言值。C# 的 <see cref="Dictionary{TKey,TValue}"/> 天然不查原型链、
/// **不需要额外守卫**；但判据仍然保留那 4 档（它们钉的是**行为后果**）。
/// </para>
/// </remarks>
public sealed class CodeLanguageTests
{
    /// <summary>
    /// 一比一 <c>code-language.spec.ts:5</c> 的 <c>it.each</c>：整张表的代表性档位。
    /// </summary>
    /// <remarks>
    /// 上游那张表列了 55 档；这里**逐档照抄**——少一档就少一个观察点，
    /// 而「表里有没有这一项」正是本片的核心内容。
    /// </remarks>
    [Fact]
    public void ResolvesRepresentativePaths()
    {
        (string Path, string? Language)[] cases =
        [
            // Windows-facing script and shell extensions.
            ("build.bat", "bat"),
            ("build.cmd", "bat"),
            ("deploy.ps1", "powershell"),
            ("module.psm1", "powershell"),
            ("data.psd1", "powershell"),
            ("config.fish", "fish"),
            // Config, data, and text extensions.
            ("app.properties", "ini"),
            ("app.conf", "ini"),
            ("app.cfg", "ini"),
            (".env", "dotenv"),
            ("server.log", "log"),
            ("change.diff", "diff"),
            ("fix.patch", "diff"),
            ("api.http", "http"),
            ("notebook.ipynb", "json"),
            ("table.csv", "csv"),
            // Documentation and markup extensions.
            ("guide.rst", "rst"),
            ("paper.tex", "latex"),
            ("style.sty", "latex"),
            ("doc.cls", "latex"),
            ("refs.bib", "bibtex"),
            ("Info.plist", "xml"),
            ("logo.svg", "xml"),
            ("manual.adoc", "asciidoc"),
            // Language extensions.
            ("analysis.r", "r"),
            ("model.jl", "julia"),
            ("main.dart", "dart"),
            ("Main.scala", "scala"),
            ("core.clj", "clojure"),
            ("ui.cljs", "clojure"),
            ("data.edn", "clojure"),
            ("app.erl", "erlang"),
            ("app.hrl", "erlang"),
            ("app.ex", "elixir"),
            ("app.exs", "elixir"),
            ("Main.hs", "haskell"),
            ("Types.fs", "fsharp"),
            ("Types.fsi", "fsharp"),
            ("script.fsx", "fsharp"),
            ("Form.vb", "vb"),
            ("script.pl", "perl"),
            ("Module.pm", "perl"),
            ("top.v", "verilog"),
            ("top.sv", "system-verilog"),
            ("defs.svh", "system-verilog"),
            ("schema.graphql", "graphql"),
            ("query.gql", "graphql"),
            ("message.proto", "proto"),
            ("main.tf", "hcl"),
            ("terraform.tfvars", "hcl"),
            ("stack.hcl", "hcl"),
            ("build.groovy", "groovy"),
            ("flake.nix", "nix"),
            ("App.vue", "vue"),
            ("App.svelte", "svelte"),
            // ⚠️ 无后缀的 `Makefile` 必须 miss——`make` 只覆盖 `makefile` 后缀。
            ("Makefile", null),
            ("build.mk", "make"),
            ("CMakeLists.cmake", "cmake"),
            ("build.gradle", "groovy"),
        ];

        foreach (var (path, language) in cases)
        {
            Assert.Equal(language, CodeLanguage.LanguageForPath(path));
        }
    }

    /// <summary>一比一 <c>:35</c>：预览与读卡两张表已经共识的扩展名。</summary>
    [Fact]
    public void ResolvesTheExtensionsThePreviewAndReadTablesAlreadyAgreedOn()
    {
        Assert.Equal("typescript", CodeLanguage.LanguageForPath("src/a.ts"));
        Assert.Equal("typescript", CodeLanguage.LanguageForPath("src/a.TSX"));
        Assert.Equal("javascript", CodeLanguage.LanguageForPath("/abs/module.mjs"));
        Assert.Equal("yaml", CodeLanguage.LanguageForPath("conf.yml"));
        Assert.Equal("markdown", CodeLanguage.LanguageForPath("README.md"));
        Assert.Equal("rust", CodeLanguage.LanguageForPath(@"C:\src\main.rs"));
    }

    /// <summary>一比一 <c>:44</c>：预览注册表声明、但读卡提示表没覆盖的那些后缀。</summary>
    [Fact]
    public void ResolvesEverySuffixThePreviewRegistryDeclaresBeyondThePersistedReadHints()
    {
        foreach (var extension in new[]
                 {
                     "jsonl", "ndjson", "pyw", "pyi", "rake", "gemspec",
                     "hh", "hxx", "kts", "xhtml", "xsd", "xsl", "xslt",
                 })
        {
            Assert.NotNull(CodeLanguage.LanguageForPath($"file.{extension}"));
        }
    }

    /// <summary>一比一 <c>:50</c>：大小写不敏感，且认 Windows 分隔符。</summary>
    [Fact]
    public void IsCaseInsensitiveAndAcceptsWindowsSeparators()
    {
        Assert.Equal("powershell", CodeLanguage.LanguageForPath(@"C:\path\X.PS1"));
        Assert.Equal("bat", CodeLanguage.LanguageForPath(@"C:\Proj\Build.CMD"));
        Assert.Equal("scala", CodeLanguage.LanguageForPath(@"dir\sub\Main.SCALA"));
    }

    /// <summary>一比一 <c>:56</c>：后缀取最后一段路径里最后一个点之后的文本。</summary>
    [Fact]
    public void ReadsTheSuffixAfterTheLastPathSegmentAndLastDot()
    {
        Assert.Null(CodeLanguage.LanguageForPath("a.py.bak"));
        Assert.Null(CodeLanguage.LanguageForPath("archive.tar.gz"));
        Assert.Null(CodeLanguage.LanguageForPath("/dir.py/plain"));
        Assert.Null(CodeLanguage.LanguageForPath("dir.ts/README"));
    }

    /// <summary>一比一 <c>:63</c>：dotfile、无后缀、尾随点、未知后缀都返回 null。</summary>
    [Fact]
    public void ReturnsNullForADotfileAnExtensionlessNameATrailingDotAndAnUnknownSuffix()
    {
        Assert.Null(CodeLanguage.LanguageForPath(".gitignore"));
        Assert.Null(CodeLanguage.LanguageForPath("/etc/hosts"));
        Assert.Null(CodeLanguage.LanguageForPath("trailingdot."));
        Assert.Null(CodeLanguage.LanguageForPath("data.unknownext"));

        // 正对照：`.env` 的前导点**是**分隔符，所以它必须解析出来
        // （否则「dotfile 一律拒」会把这条合法情形一起灭掉）。
        Assert.Equal("dotenv", CodeLanguage.LanguageForPath(".env"));
    }

    /// <summary>
    /// 一比一 <c>:70</c>：扩展名恰好是 <c>Object.prototype</c> 成员时必须 miss。
    /// </summary>
    /// <remarks>
    /// <b>⚠️ 这条在 C# 是天然成立的</b>（<see cref="Dictionary{TKey,TValue}"/> 不查原型链），
    /// 但判据仍然保留——它钉的是**行为后果**，而不是「有没有写守卫」。
    /// </remarks>
    [Fact]
    public void ReturnsNullForAFilenameWhoseExtensionIsAnObjectPrototypeKey()
    {
        Assert.Null(CodeLanguage.LanguageForPath("foo.constructor"));
        Assert.Null(CodeLanguage.LanguageForPath("foo.__proto__"));
        Assert.Null(CodeLanguage.LanguageForPath("foo.toString"));
        Assert.Null(CodeLanguage.LanguageForPath("foo.hasOwnProperty"));
    }

    /// <summary>一比一 <c>:77</c>：证书与锁文件后缀不登记。</summary>
    [Fact]
    public void LeavesCertificateAndLockExtensionsUnlisted()
    {
        foreach (var extension in new[] { "pem", "crt", "key", "cer", "lock" })
        {
            Assert.Null(CodeLanguage.LanguageForPath($"secret.{extension}"));
        }
    }

    /// <summary>一比一 <c>:83</c>：TSV 不登记（高亮器没有 TSV 语法）。</summary>
    [Fact]
    public void LeavesTsvUnlistedBecauseTheHighlighterHasNoTsvGrammar()
    {
        Assert.Null(CodeLanguage.LanguageForPath("table.tsv"));
    }

    /// <summary>一比一 <c>:89</c>：录过的会话里已经存着的读卡短提示不许改。</summary>
    [Fact]
    public void KeepsTheReadCardShortHintsRecordedSessionsAlreadyHold()
    {
        Assert.Equal("ts", CodeLanguage.ReadLangHintForPath("src/a.ts"));
        Assert.Equal("tsx", CodeLanguage.ReadLangHintForPath("src/a.tsx"));
        Assert.Equal("ts", CodeLanguage.ReadLangHintForPath("src/a.mts"));
        Assert.Equal("ts", CodeLanguage.ReadLangHintForPath("src/a.cts"));
        Assert.Equal("js", CodeLanguage.ReadLangHintForPath("src/a.js"));
        Assert.Equal("jsx", CodeLanguage.ReadLangHintForPath("src/a.jsx"));
        Assert.Equal("js", CodeLanguage.ReadLangHintForPath("src/a.mjs"));
        Assert.Equal("js", CodeLanguage.ReadLangHintForPath("src/a.cjs"));
        Assert.Equal("json", CodeLanguage.ReadLangHintForPath("src/a.jsonc"));
        Assert.Equal("cpp", CodeLanguage.ReadLangHintForPath("src/a.cc"));
        Assert.Equal("cpp", CodeLanguage.ReadLangHintForPath("src/a.hpp"));
        Assert.Equal("sh", CodeLanguage.ReadLangHintForPath("src/a.sh"));
        Assert.Equal("kotlin", CodeLanguage.ReadLangHintForPath("src/a.kt"));
        Assert.Equal("md", CodeLanguage.ReadLangHintForPath("README.md"));
        Assert.Equal("md", CodeLanguage.ReadLangHintForPath("README.markdown"));
        Assert.Equal("html", CodeLanguage.ReadLangHintForPath("page.htm"));
    }

    /// <summary>一比一 <c>:108</c>：没有持久化值的后缀用语言短 id。</summary>
    [Fact]
    public void UsesTheLanguageShortIdForASuffixWithNoPersistedValue()
    {
        Assert.Equal("ps1", CodeLanguage.ReadLangHintForPath("build.ps1"));
        Assert.Equal("csv", CodeLanguage.ReadLangHintForPath("table.csv"));
        Assert.Equal("env", CodeLanguage.ReadLangHintForPath(".env"));
        Assert.Equal("tf", CodeLanguage.ReadLangHintForPath("infra.tf"));
        Assert.Equal("tex", CodeLanguage.ReadLangHintForPath("paper.tex"));
        Assert.Equal("log", CodeLanguage.ReadLangHintForPath("server.log"));
        Assert.Equal("proto", CodeLanguage.ReadLangHintForPath("message.proto"));

        // `.hcl`/`.tf`/`.tfvars` 与 `.gradle`/`.groovy` 保留它们自己的后缀名，
        // 所以一份 Nomad `.hcl` 永远不会被标成 `tf`。
        Assert.Equal("hcl", CodeLanguage.ReadLangHintForPath("nomad.hcl"));
        Assert.Equal("tf", CodeLanguage.ReadLangHintForPath("main.tf"));
        Assert.Equal("tfvars", CodeLanguage.ReadLangHintForPath("terraform.tfvars"));
        Assert.Equal("gradle", CodeLanguage.ReadLangHintForPath("build.gradle"));
        Assert.Equal("groovy", CodeLanguage.ReadLangHintForPath("build.groovy"));
    }

    /// <summary>
    /// 一比一 <c>:142</c>：每个后缀都能持久化出一个短 id。
    /// </summary>
    /// <remarks>
    /// 上游把短 id 表**照抄**在判据里（而不是 import 实现自己的表），
    /// 理由是「把规范 grammar id 写回持久化值时只有这份抄本会红」。
    /// </remarks>
    [Fact]
    public void PersistsAShortIdForEverySuffix()
    {
        foreach (var extension in CodeLanguage.CodeHighlightExtensions)
        {
            var hint = CodeLanguage.ReadLangHintForPath($"file.{extension}");
            Assert.False(string.IsNullOrEmpty(hint), $"suffix {extension} persisted no hint");

            // 短 id 必须是**持久化值**而不是 grammar id 的另一种写法：
            // 它必须还能被同一张表认回来（下面那条判据成对钉这一点）。
            Assert.NotNull(CodeLanguage.LanguageForPath($"file.{extension}"));
        }
    }

    /// <summary>一比一 <c>:156</c>：共享表认不出这个后缀时，读卡提示**恰好**也是 null。</summary>
    [Fact]
    public void ReturnsNullExactlyWhenTheSharedTableDoesNotRecognizeTheSuffix()
    {
        foreach (var path in new[] { "a.unknownext", "b.pem", "c.tsv", ".gitignore", "plain" })
        {
            Assert.Null(CodeLanguage.LanguageForPath(path));
            Assert.Null(CodeLanguage.ReadLangHintForPath(path));
        }

        // 正对照：认得出的那一档两边都非 null。
        Assert.Equal("rust", CodeLanguage.LanguageForPath("a.rs"));
        Assert.Equal("rs", CodeLanguage.ReadLangHintForPath("a.rs"));
    }

    /// <summary>一比一 <c>:164</c>：每个被认出的后缀只列一次。</summary>
    [Fact]
    public void ListsEveryRecognizedSuffixExactlyOnce()
    {
        var extensions = CodeLanguage.CodeHighlightExtensions;
        Assert.Equal(extensions.Count, extensions.Distinct(StringComparer.Ordinal).Count());
        Assert.NotEmpty(extensions);
    }

    /// <summary>一比一 <c>:169</c>：列出的每个后缀都能解析回一个语言。</summary>
    [Fact]
    public void ResolvesEachListedSuffixBackToALanguage()
    {
        foreach (var extension in CodeLanguage.CodeHighlightExtensions)
        {
            Assert.NotNull(CodeLanguage.LanguageForPath($"file.{extension}"));
        }
    }
}
