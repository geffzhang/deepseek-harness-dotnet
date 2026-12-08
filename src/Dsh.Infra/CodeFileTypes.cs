namespace Dsh.Infra;

/// <summary>文件图标的代码/配置分类与链接代码扩展名集合。</summary>
public static class CodeFileTypes
{
    private static readonly HashSet<string> Types = new(StringComparer.Ordinal)
    {
        "angular", "c", "clojure", "cmake", "cpp", "csharp", "css", "dart", "docker", "elixir",
        "env", "erlang", "flutter", "git", "go", "graphql", "haskell", "ini", "java", "javascript",
        "json", "kotlin", "lua", "makefile", "node", "objective-c", "perl", "php", "powershell",
        "protobuf", "python", "r", "react", "ruby", "rust", "scala", "shell", "solidity", "sql",
        "svelte", "swift", "toml", "typescript", "vue", "wasm", "xml", "yaml", "zig",
    };

    private static readonly Dictionary<string, string> FileNames = new(StringComparer.Ordinal)
    {
        [".bash_profile"] = "shell", [".bashrc"] = "shell", [".env"] = "env",
        [".gitattributes"] = "git", [".gitconfig"] = "git", [".gitignore"] = "git",
        [".gitmodules"] = "git", [".mailmap"] = "git", [".profile"] = "shell",
        [".zprofile"] = "shell", [".zshrc"] = "shell", ["bsdmakefile"] = "makefile",
        ["cmakelists.txt"] = "cmake", ["commit_editmsg"] = "git",
        ["compose.yaml"] = "docker", ["compose.yml"] = "docker",
        ["docker-compose.yaml"] = "docker", ["docker-compose.yml"] = "docker", ["dockerfile"] = "docker",
        ["gemfile"] = "ruby", ["gnumakefile"] = "makefile", ["guardfile"] = "ruby", ["makefile"] = "makefile",
        ["npm-shrinkwrap.json"] = "node", ["package-lock.json"] = "node", ["package.json"] = "node",
        ["podfile"] = "ruby", ["rakefile"] = "ruby",
    };

    private static readonly (string Prefix, string Type)[] FileNamePrefixes =
    [
        ("dockerfile.", "docker"),
        (".env.", "env"),
    ];

    private static readonly (string Suffix, string Type)[] FileNameSuffixes =
    [
        (".component.ts", "angular"), (".component.html", "angular"), (".directive.ts", "angular"),
        (".service.ts", "angular"), (".module.ts", "angular"), (".pipe.ts", "angular"),
        (".guard.ts", "angular"), (".interceptor.ts", "angular"), (".dockerfile", "docker"),
    ];

    private static readonly Dictionary<string, string> Extensions = new(StringComparer.Ordinal)
    {
        ["bash"] = "shell", ["c"] = "c", ["c++"] = "cpp", ["cc"] = "cpp", ["cfg"] = "ini",
        ["cjs"] = "javascript", ["clj"] = "clojure", ["cljc"] = "clojure", ["cljs"] = "clojure",
        ["cmake"] = "cmake", ["cpp"] = "cpp", ["cs"] = "csharp", ["csh"] = "shell", ["css"] = "css",
        ["csx"] = "csharp", ["cts"] = "typescript", ["cxx"] = "cpp", ["dart"] = "dart", ["dtd"] = "xml",
        ["edn"] = "clojure", ["env"] = "env", ["erl"] = "erlang", ["es6"] = "javascript",
        ["escript"] = "erlang", ["ex"] = "elixir", ["exs"] = "elixir", ["fish"] = "shell",
        ["gemspec"] = "ruby", ["go"] = "go", ["gql"] = "graphql", ["graphql"] = "graphql", ["h"] = "c",
        ["h++"] = "cpp", ["hh"] = "cpp", ["hpp"] = "cpp", ["hrl"] = "erlang", ["hs"] = "haskell",
        ["hxx"] = "cpp", ["ini"] = "ini", ["ipp"] = "cpp", ["java"] = "java", ["js"] = "javascript",
        ["json"] = "json", ["json5"] = "json", ["jsonc"] = "json", ["jsx"] = "react", ["ksh"] = "shell",
        ["kt"] = "kotlin", ["kts"] = "kotlin", ["lhs"] = "haskell", ["lua"] = "lua", ["m"] = "objective-c",
        ["mak"] = "makefile", ["mjs"] = "javascript", ["mk"] = "makefile", ["mm"] = "objective-c",
        ["mts"] = "typescript", ["node"] = "node", ["pch"] = "objective-c", ["php"] = "php",
        ["php3"] = "php", ["php4"] = "php", ["php5"] = "php", ["phps"] = "php", ["phtml"] = "php",
        ["pl"] = "perl", ["plist"] = "xml", ["pm"] = "perl", ["pod"] = "perl", ["proto"] = "protobuf",
        ["ps1"] = "powershell", ["psd1"] = "powershell", ["psm1"] = "powershell", ["py"] = "python",
        ["pyi"] = "python", ["pyw"] = "python", ["pyx"] = "python", ["r"] = "r", ["rake"] = "ruby",
        ["rb"] = "ruby", ["rmd"] = "r", ["rs"] = "rust", ["sc"] = "scala", ["scala"] = "scala",
        ["sh"] = "shell", ["sol"] = "solidity", ["sql"] = "sql", ["svelte"] = "svelte",
        ["swift"] = "swift", ["t"] = "perl", ["tcsh"] = "shell", ["toml"] = "toml", ["tpp"] = "cpp",
        ["ts"] = "typescript", ["tsx"] = "react", ["vue"] = "vue", ["wasm"] = "wasm", ["wast"] = "wasm",
        ["wat"] = "wasm", ["xml"] = "xml", ["xsd"] = "xml", ["xsl"] = "xml", ["xslt"] = "xml",
        ["yaml"] = "yaml", ["yml"] = "yaml", ["zig"] = "zig", ["zsh"] = "shell",
    };

    private static readonly HashSet<string> LinkExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        "ts", "tsx", "js", "jsx", "mjs", "cjs", "cts", "mts", "css", "scss", "sass", "less",
        "html", "htm", "vue", "svelte", "astro", "json", "jsonc", "json5", "yaml", "yml", "toml",
        "xml", "ini", "env", "sh", "bash", "zsh", "fish", "ps1", "bat", "cmd", "py", "pyi", "rb",
        "rs", "go", "java", "kt", "kts", "c", "cc", "cpp", "cxx", "h", "hh", "hpp", "cs", "php",
        "swift", "sql", "proto", "graphql", "gql", "lua", "r", "pl", "scala", "clj", "cljs", "ex",
        "exs", "erl", "hs", "dart",
    };

    /// <summary>解析出的类型是否属于详细代码图标集合。</summary>
    public static bool IsCodeFileType(string type) => Types.Contains(type);

    /// <summary>扩展名是否仍保留代码链接字形；大小写不敏感。</summary>
    public static bool IsLinkCodeExtension(string extension) => LinkExtensions.Contains(extension);

    /// <summary>按精确名 → 前缀 → 后缀 → Flutter 上下文 → 扩展名的顺序分类。</summary>
    public static string? Classify(string name, string extension, IReadOnlyDictionary<string, string?>? files = null)
    {
        if (FileNames.TryGetValue(name, out var exact)) return exact;
        foreach (var (prefix, type) in FileNamePrefixes)
        {
            if (name.StartsWith(prefix, StringComparison.Ordinal)) return type;
        }
        foreach (var (suffix, type) in FileNameSuffixes)
        {
            if (name.EndsWith(suffix, StringComparison.Ordinal)) return type;
        }
        if (extension == "dart" && files is not null)
        {
            foreach (var (path, content) in files)
            {
                var basename = path[(Math.Max(path.LastIndexOf('/'), path.LastIndexOf('\\')) + 1)..];
                if (basename.Equals("pubspec.yaml", StringComparison.OrdinalIgnoreCase)
                    && content?.Contains("flutter:", StringComparison.Ordinal) == true)
                    return "flutter";
            }
        }
        return Extensions.GetValueOrDefault(extension);
    }
}
