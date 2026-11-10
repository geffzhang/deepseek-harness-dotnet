namespace Dsh.Cli.Tests;

using System.Text;
using System.Text.RegularExpressions;

/// <summary>
/// §348 —— <c>T003</c>：控制台编码（无 BOM UTF-8）三条判据。
/// </summary>
/// <remarks>
/// <para>
/// ⚠️ **判重**：全仓 <c>src/</c> 此前一处 <c>Console.OutputEncoding</c>／
/// <c>Console.InputEncoding</c> 都没有；`tests/Dsh.Cli.Tests/EncodingTests.cs`
/// 也不存在。本片第一次落码。既有 <c>ProfileBootTests</c>／<c>RunProfileTests</c>
/// 判的是启动／关闭序列，不碰编码。
/// </para>
/// <para>
/// ⚠️ **三条按观察点拆开**：T1 只钉编码形状（无 BOM）、T2 只钉设置点唯一性、
/// T3 只钉启动入口恰好接线一次；每条配正对照，
/// 扫描器都用合成源码证明「不是恒返回通过值」。
/// </para>
/// <para>
/// ⚠️ **不真调 <c>Apply()</c>**：它会在终端上改进程全局 Console 编码；
/// 判据扫源码形状与接线位置，纯函数 <c>CreateEncoding()</c> 才真跑。
/// <c>Apply()</c> 在输出重定向时 no-op，所以既有启动序列判据不受影响。
/// </para>
/// </remarks>
public sealed class ConsoleEncodingTests
{
    private static readonly Regex SetterRegex =
        new(@"Console\.(OutputEncoding|InputEncoding)\s*=", RegexOptions.Compiled);

    private static readonly Regex ApplyRegex =
        new(@"ConsoleEncoding\.Apply\(\)", RegexOptions.Compiled);

    private const string EntrySignature =
        "public static async Task<RunProfileResult> RunProfileAsync";

    [Fact]
    public void TheEncodingIsUTF8WithoutAByteOrderMark()
    {
        var encoding = ConsoleEncoding.CreateEncoding();

        // 本条**只钉编码形状**：WebName 逐字、无 BOM 前导。
        Assert.Equal("utf-8", encoding.WebName);
        Assert.Empty(encoding.GetPreamble());

        // 正对照：标准 Encoding.UTF8 确实带 3 字节 BOM，
        // 所以「GetPreamble 为空」不是随便一个编码都能蒙混过关的死断言。
        Assert.Equal(3, Encoding.UTF8.GetPreamble().Length);
        Assert.Equal("🌤", Encoding.UTF8.GetString(encoding.GetBytes("🌤")));
    }

    [Fact]
    public void OnlyOnePlaceSetsConsoleEncodings()
    {
        var files = SourceFiles();
        Assert.True(files.Count >= 30, $"扫描面只有 {files.Count} 个文件 —— 护栏看不见东西。");

        // 本条**只钉设置点唯一性**：全仓 src 里输出/输入各恰好一处，且都在同一文件。
        var hits = files
            .SelectMany(path => CountSetters(File.ReadAllText(path))
                .Select(kind => (File: Path.GetFileName(path), Kind: kind)))
            .ToArray();

        Assert.Single(hits, hit => hit.Kind == "OutputEncoding");
        Assert.Single(hits, hit => hit.Kind == "InputEncoding");
        Assert.All(hits, hit => Assert.Equal("ConsoleEncoding.cs", hit.File));

        // 正对照：同一台扫描器喂合成源码能数出两处，
        // 不是「永远返回一处」的假绿。
        var synthetic = CountSetters(
            "Console.OutputEncoding = a;\nConsole.OutputEncoding = b;\nConsole.InputEncoding = c;");
        Assert.Equal(new[] { "OutputEncoding", "OutputEncoding", "InputEncoding" }, synthetic);
        Assert.Empty(CountSetters("var builder = new StringBuilder();"));
    }

    [Fact]
    public void TheStartupEntryAppliesTheEncodingExactlyOnce()
    {
        var root = Root();
        var runProfile = File.ReadAllText(Path.Combine(root, "src", "Dsh.Cli", "RunProfile.cs"));

        // 本条**只钉启动接线**：RunProfileAsync 入口之后恰好一次 Apply。
        Assert.Equal(1, CountAppliesInEntry(runProfile));

        // 正对照①：没有入口的源码会被认出来（返回 -1，不是 0）。
        Assert.Equal(-1, CountAppliesInEntry("class X { }"));
        // 正对照②：同一段源码里放两处 Apply，扫描器数得出 2。
        var doubled = runProfile.Replace(
            "ConsoleEncoding.Apply();",
            "ConsoleEncoding.Apply();\n        ConsoleEncoding.Apply();",
            StringComparison.Ordinal);
        Assert.Equal(2, CountAppliesInEntry(doubled));
    }

    private static IReadOnlyList<string> CountSetters(string source) =>
        SetterRegex.Matches(source)
            .Cast<Match>()
            .Select(match => match.Groups[1].Value)
            .ToArray();

    private static int CountAppliesInEntry(string source)
    {
        var start = source.IndexOf(EntrySignature, StringComparison.Ordinal);
        if (start < 0)
        {
            return -1;
        }

        return ApplyRegex.Matches(source[start..]).Count;
    }

    private static string Root()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory);
             directory is not null;
             directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Dsh.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException(
            $"从 {AppContext.BaseDirectory} 往上没有任何一层含 Dsh.slnx —— 护栏必须在仓库树内跑。");
    }

    private static IReadOnlyList<string> SourceFiles()
    {
        var skipped = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "bin", "obj", ".git", ".vs", "TestResults", "node_modules", ".workbuddy",
        };
        var result = new List<string>();
        var stack = new Stack<string>();
        stack.Push(Path.Combine(Root(), "src"));
        while (stack.Count > 0)
        {
            var directory = stack.Pop();
            foreach (var file in Directory.GetFiles(directory, "*.cs"))
            {
                result.Add(file);
            }

            foreach (var child in Directory.GetDirectories(directory))
            {
                if (!skipped.Contains(Path.GetFileName(child)))
                {
                    stack.Push(child);
                }
            }
        }

        return result;
    }
}
