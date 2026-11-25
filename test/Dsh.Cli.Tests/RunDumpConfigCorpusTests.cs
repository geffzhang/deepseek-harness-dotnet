namespace Dsh.Cli.Tests;

using System.Text;
using Dsh.Boot.AppBoot;
using Dsh.HomePaths;

/// <summary>
/// `corpus/config-dump-profile` 的回归校验：按同一输入重建 profile，与参照实现录出的
/// `.expected.json` **逐字节**比较。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 语料不是断言，是参照实现录出的字节。</b> 本类只负责"把两边接上"。
/// 手工改期望值等于把它降级成断言（`corpus/README.md` 第 1 条），所以这里**只读不写**。
/// </para>
/// <para>
/// <b>它比 <c>Dsh.Config.Tests</c> 里那两条 config 语料多覆盖一层。</b> 那两条只走
/// <see cref="Dsh.Config.ConfigDump.Render"/>（纯函数：base + layers 直接传）；
/// 这条走**完整链路**——装载 profile（`ProfileBoot.PrepareProfile`）→ 收集带 label 的层
/// （<see cref="ConfigDumpLayers.Collect"/>）→ 渲染。三层各有一处会改输出：
/// 装载决定 profile 目录、收层决定 label 形状、渲染决定排版与键序。
/// </para>
/// <para>
/// <b>⚠️ profile 的 bundles 是空数组。</b> 语料不该依赖任何 `node_modules`——
/// 真实 `headless` profile 要解析 `@deepseek-ai/dsh-base`（529 行补丁）与
/// `dsh-headless`（43 行），那是上游安装目录里的东西。空 bundles + profile 自己的
/// 用户层补丁 ⇒ **完全自包含**，而 §629–§634 刚对齐的六件事全都还能覆盖到。
/// </para>
/// </remarks>
[Collection(ProcessStateCollection.Name)]
public sealed class RunDumpConfigCorpusTests : IDisposable
{
    private const string CaseName = "config-dump-profile";
    private const string TestBinName = "dsh";
    private const string RuntimeVersion = "0.2.1";

    private readonly List<string> _homes = [];

    /// <summary>删掉本次用过的全部临时 home。</summary>
    public void Dispose()
    {
        foreach (var home in _homes)
        {
            try
            {
                Directory.Delete(home, recursive: true);
            }
            catch (IOException)
            {
                // 删不掉不影响判据。
            }
            catch (UnauthorizedAccessException)
            {
                // 同上。
            }
        }

        _homes.Clear();
    }

    /// <summary>按语料输入重建 profile，输出与录制字节逐字节相同。</summary>
    /// <remarks>
    /// <b>期望值里的 <c>{{home}}</c> 要换成本次的临时目录。</b> 上游录的时候已经把
    /// 临时 home 归一化掉了（否则每次录出的字节都带不同绝对路径，语料不可复现）；
    /// 比对时反过来替换回来。
    /// </remarks>
    [Fact]
    public void ConfigDumpProfileMatchesTheRecordedBytes()
    {
        var payload = CorpusPayload(CaseName);
        var profile = payload.GetProperty("profile").GetString()!;
        var defaultOnly = payload.GetProperty("defaultOnly").GetBoolean();
        var patch = payload.GetProperty("patch").GetString()!;

        var home = NewHome();
        var profileDir = ProfileLayout.ResolveProfileDir(profile, home);
        ProfileLayout.InitProfile(profileDir, []);

        // 把 profile 用户层补丁写进去（bundles 空 ⇒ 装载时不会去解析任何包）。
        File.WriteAllText(Path.Join(profileDir, ProfileLayout.PatchFileName), patch);

        var output = new StringWriter();
        RunDumpConfig.Run(
            profile,
            defaultOnly,
            patches: [],
            fromDefaultProfile: null,
            // ⚠️ installAnchor 指向一个空的 package.json：bundles 是空的，
            // 所以不会有任何解析真的用到它，但 `PrepareProfile` 要求它是合法路径。
            installAnchor: NewInstallAnchor(home),
            runtimeVersion: RuntimeVersion,
            output: output,
            home: home,
            binName: TestBinName);

        // ⚠️ **归一化发生在**实际输出**上，不在期望值上。**
        // 语料录制时就把 home 归一化成了正斜杠（否则 `.expected.json` 带平台相关字节、
        // 换机器就红），所以期望值里是 `{{home}}/profiles/probe/cordis.patch.yml`。
        // 而本仓输出的 label 是**平台原生**路径（Windows 反斜杠）。
        //
        // 判据的正确做法：把**实际输出**里的 home 换成 `{{home}}`、路径分隔符折成正斜杠，
        // 然后与录制的字节比 —— 这样语料保持跨平台，而判据不依赖跑在哪个系统上。
        var actual = output.ToString();
        var slashedHome = home.Replace('\\', '/');
        actual = actual.Replace(home, "{{home}}", StringComparison.Ordinal)
            .Replace(slashedHome, "{{home}}", StringComparison.Ordinal);
        var actualLines = actual.Split('\n');
        for (var index = 0; index < actualLines.Length; index++)
        {
            if (actualLines[index].Contains("{{home}}", StringComparison.Ordinal))
            {
                // 只折这一行里 `{{home}}` 之后的分隔符（值里的反斜杠已被 YAML 转义成两个字符）。
                actualLines[index] = actualLines[index].Replace('\\', '/');
            }
        }

        Assert.Equal(CorpusExpected(CaseName), string.Join('\n', actualLines));
    }

    /// <summary>读语料输入的 `payload`。</summary>
    /// <param name="caseName">语料名。</param>
    /// <returns>payload 元素。</returns>
    private static System.Text.Json.JsonElement CorpusPayload(string caseName)
    {
        var path = Path.Combine(CorpusDirectory(), caseName + ".input.json");
        Assert.True(File.Exists(path), $"语料缺失：{path}");
        using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path, Encoding.UTF8));
        return document.RootElement.GetProperty("payload").Clone();
    }

    /// <summary>读语料期望值。</summary>
    /// <param name="caseName">语料名。</param>
    /// <returns>参照实现录出的字节。</returns>
    private static string CorpusExpected(string caseName)
    {
        var path = Path.Combine(CorpusDirectory(), caseName + ".expected.json");
        Assert.True(File.Exists(path), $"语料缺失：{path}（先用 diff_corpus.py record 录制）");
        return File.ReadAllText(path, Encoding.UTF8);
    }

    /// <summary>仓库根的 `corpus/` 目录。</summary>
    /// <returns>目录路径。</returns>
    private static string CorpusDirectory()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Dsh.slnx")))
        {
            dir = dir.Parent;
        }

        Assert.NotNull(dir);
        return Path.Combine(dir!.FullName, "corpus");
    }

    /// <summary>造一个临时 home（规范化过的绝对路径）。</summary>
    /// <returns>home 路径。</returns>
    private string NewHome()
    {
        var home = Path.GetFullPath(
            Path.Join(Path.GetTempPath(), "dsh-cli-corpus-" + Guid.NewGuid().ToString("n")));
        Directory.CreateDirectory(home);
        home = HomePath.CanonicalizeWatchPath(home);
        _homes.Add(home);
        return home;
    }

    /// <summary>造一个"安装锚点"：一个空的 <c>package.json</c>。</summary>
    /// <param name="home">临时 home。</param>
    /// <returns><c>package.json</c> 的绝对路径。</returns>
    private static string NewInstallAnchor(string home)
    {
        var dir = Path.Join(home, "install");
        Directory.CreateDirectory(dir);
        var anchor = Path.Join(dir, ProfileLayout.ManifestFileName);
        File.WriteAllText(anchor, "{}\n");
        return anchor;
    }
}
