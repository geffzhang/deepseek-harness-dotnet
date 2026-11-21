namespace Dsh.Config.Tests;

using System.Text;
using Dsh.Cosmokit;
using Dsh.Loader;

/// <summary>
/// `corpus/` 下 config-dump 类语料的回归校验：按同一输入重建，与参照实现录出的
/// `.expected.json` **逐字节**比较。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 语料不是断言，是参照实现录出的字节。</b> 本类只负责"把两边接上"：输入按
/// `corpus/&lt;case&gt;.input.json` 的 `payload` 重建，期望值读 `<case>.expected.json`。
/// 手工改期望值等于把它降级成断言（`corpus/README.md` 第 1 条），所以这里**只读不写**。
/// </para>
/// <para>
/// <b>⚠️ 覆盖范围刻意避开一处未移植的行为。</b> 上游的 <c>loadOverlayPatches</c>（补丁文件
/// 加载器）会把 <c>insert</c> 里的**相对**插件名转成 file URL；本仓尚未移植那一段
/// （见 <see cref="ConfigDumpTests"/> 的说明）。因此语料里只针对**已有 id** 打补丁，
/// 或用**绝对 file URL** 插入——两处都不依赖那个转换。
/// </para>
/// </remarks>
[Collection(DumpProcessCollection.Name)]
public sealed class ConfigDumpCorpusTests : IDisposable
{
    private readonly List<string> _roots = [];

    /// <inheritdoc />
    public void Dispose()
    {
        foreach (var root in _roots)
        {
            try
            {
                Directory.Delete(root, recursive: true);
            }
            catch (IOException)
            {
                // 临时目录清不掉不影响判据。
            }
        }
    }

    private string NewRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), "dsh-corpus-" + Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(root);
        _roots.Add(root);
        return root;
    }

    /// <summary>仓库根的 `corpus/` 目录。</summary>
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

    private static string ReadExpected(string caseName)
    {
        var path = Path.Combine(CorpusDirectory(), caseName + ".expected.json");
        Assert.True(File.Exists(path), $"语料缺失：{path}（先用 diff_corpus.py record 录制）");
        return File.ReadAllText(path, Encoding.UTF8);
    }

    [Fact]
    public void ConfigPatchPrecedenceMatchesTheRecordedBytes()
    {
        var root = NewRoot();
        var basePath = Path.Combine(root, "base.yml");
        File.WriteAllText(basePath, string.Join('\n',
            "- id: shared",
            "  name: ./noop.mjs",
            "  config:",
            "    value: base",
            "    key: !!js process.env.DSH_DUMP_SPEC",
            "- id: untouched",
            "  name: ./noop.mjs",
            ""));

        var layers = new List<ConfigDump.Layer>
        {
            // surface 改 shared 的两个字段（含 !!js 表达式，按 YamlConfig 读原文）
            new("surface.yml",
            [
                new PatchOptions
                {
                    Id = "shared",
                    Overrides = new EntryOptionsPatch
                    {
                        Config = Optional<object?>.Of(
                            YamlConfig.Load("value: surface\nkey: !!js process.env.DSH_DUMP_SPEC\n")),
                    },
                },
            ]),
            // user 改 untouched 的 value
            new("user.yml",
            [
                new PatchOptions
                {
                    Id = "untouched",
                    Overrides = new EntryOptionsPatch
                    {
                        Config = Optional<object?>.Of(YamlConfig.Load("value: user\n")),
                    },
                },
            ]),
        };

        var actual = ConfigDump.Render("dsh-corpus", basePath, layers, _ => { });
        Assert.Equal(ReadExpected("config-patch-precedence"), actual);
    }

    [Fact]
    public void ConfigDumpInsertAbsoluteMatchesTheRecordedBytes()
    {
        var root = NewRoot();
        var basePath = Path.Combine(root, "base.yml");
        File.WriteAllText(basePath, string.Join('\n',
            "- id: a",
            "  name: ./noop.mjs",
            ""));

        var layers = new List<ConfigDump.Layer>
        {
            new("added.yml",
            [
                new PatchOptions
                {
                    Insert =
                    [
                        new EntryOptions { Id = "added", Name = "file:///corpus/added.mjs" },
                    ],
                },
            ]),
        };

        var actual = ConfigDump.Render("dsh-corpus", basePath, layers, _ => { });
        Assert.Equal(ReadExpected("config-dump-insert-absolute"), actual);
    }
}
