namespace Dsh.Cmdline.Tests;

using System.Text.Json;

/// <summary>上游 `parseDshArgs` 的实测语料（`fixtures/args-oracle.jsonl`）的读入与执行。</summary>
/// <remarks>
/// <b>语料不是断言，是实测结果。</b> 它由上游真跑生成（见文件首行的 `_note`），
/// 所以本层只做一件事：把同一条 argv 喂给本仓实现，逐字节比 <c>stdout</c>/<c>stderr</c>/退出码/调用。
/// 断言写在测试里（<c>ArgsOracleTests</c>），不写在语料里——语料一旦被手改就不再是语料。
/// </remarks>
internal static class Oracle
{
    /// <summary>版本串：上游 spec 与生成脚本都用这一个。</summary>
    internal const string Version = "1.2.3";

    /// <summary>一条语料。</summary>
    /// <param name="Index">在语料文件里的行号（1 起，用于失败定位）。</param>
    /// <param name="Raw">原始 JSON 行。</param>
    /// <param name="Argv">参数数组。</param>
    /// <param name="Manage">上游的第三个实参 <c>manageDesktopProfile</c>。</param>
    /// <param name="IsPluginBranch">是否是 <c>plugin</c> 子命令用例（见 <c>C170</c>）。</param>
    internal sealed record Case(int Index, string Raw, string[] Argv, bool Manage, bool IsPluginBranch)
    {
        /// <summary>失败时用的一段可读标识。</summary>
        public string Describe() => $"line {Index}: dsh {string.Join(' ', Argv.Select(Quote))}";

        private static string Quote(string value) => value.Length == 0 ? "''" : value;
    }

    /// <summary>读入全部语料（跳过首行元数据）。</summary>
    /// <returns>语料。</returns>
    /// <exception cref="InvalidOperationException">语料文件缺失或首行不是元数据。</exception>
    internal static IReadOnlyList<Case> Load()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "fixtures", "args-oracle.jsonl");
        if (!File.Exists(path))
        {
            throw new InvalidOperationException(
                $"missing oracle corpus: {path}; it is a build item of this test project");
        }

        var lines = File.ReadAllLines(path);
        if (lines.Length == 0 || !lines[0].Contains("\"_note\"", StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"{path}: the first line must be the metadata row starting with _note");
        }

        var cases = new List<Case>(lines.Length - 1);
        for (var index = 1; index < lines.Length; index++)
        {
            var raw = lines[index];
            if (raw.Length == 0)
            {
                continue;
            }

            using var document = JsonDocument.Parse(raw);
            var argv = document.RootElement.GetProperty("argv")
                .EnumerateArray()
                .Select(static element => element.GetString()!)
                .ToArray();
            var manage = document.RootElement.TryGetProperty("manage", out var manageElement)
                && manageElement.GetBoolean();
            var isPlugin = argv.Length > 0 && string.Equals(argv[0], "plugin", StringComparison.Ordinal);
            cases.Add(new Case(index + 1, raw, argv, manage, isPlugin));
        }

        return cases;
    }

    /// <summary>把一条语料喂给本仓解析器。</summary>
    /// <param name="argv">参数数组。</param>
    /// <param name="manage">上游的第三个实参 <c>manageDesktopProfile</c>。</param>
    /// <returns>结局、stdout、stderr。</returns>
    internal static (DshParseResult Result, string Out, string Err) Run(
        IReadOnlyList<string> argv,
        bool manage = false)
    {
        var standard = new StringWriter();
        var error = new StringWriter();
        var result = DshArgs.Parse(argv, Version, new TextWriterDshOutput(standard, error), manage);
        return (result, standard.ToString(), error.ToString());
    }

    /// <summary>取可选的字符串属性（缺席与 <see langword="null"/> 都返回 <see langword="null"/>）。</summary>
    /// <param name="element">对象。</param>
    /// <param name="name">属性名。</param>
    /// <returns>值或 <see langword="null"/>。</returns>
    internal static string? OptionalString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    /// <summary>取字符串数组属性。</summary>
    /// <param name="element">对象。</param>
    /// <param name="name">属性名。</param>
    /// <returns>数组。</returns>
    internal static string[] Strings(JsonElement element, string name) =>
        [.. element.GetProperty(name).EnumerateArray().Select(static item => item.GetString()!)];
}
