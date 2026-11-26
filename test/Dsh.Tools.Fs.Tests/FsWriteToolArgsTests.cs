namespace Dsh.Tools.Fs.Tests;

using Dsh.Tools;

using Dsh.Fs;

/// <summary>
/// `write` 的参数校验与回执（上游 <c>tool-fs/src/write.ts</c> 的两段纯函数）。
/// </summary>
/// <remarks>
/// <b>这两条判据钉的都是"schema 表达不了"的那部分。</b> 参数 schema 能说"这是字符串"，
/// 说不了"不能全是空白"；回执格式则完全没有 schema 可言，只有逐字比对。
/// </remarks>
public sealed class FsWriteToolArgsTests
{
    [Fact]
    public void T2333ABlankPathIsRejectedButAnEmptyContentIsLegitimate()
    {
        // 全空白 ⇒ 拒（上游那句 "file_path must be a non-empty string"）。
        var blank = Assert.Throws<ArgumentException>(() => FsWriteToolArgs.Parse("   ", "content"));
        Assert.Contains("file_path must be a non-empty string", blank.Message, StringComparison.Ordinal);

        // ⚠️ 空 content **合法**：它写的就是一个空文件。把空串当"没给内容"拒掉，
        //    "清空一个文件"这件事就没有工具能做了。
        var (path, content) = FsWriteToolArgs.Parse("a.txt", string.Empty);
        Assert.Equal("a.txt", path);
        Assert.Equal(string.Empty, content);
    }

    [Fact]
    public void T2334ThePathIsNotTrimmedAndTheContentPassesThroughUntouched()
    {
        // ⚠️ 带前后空格的路径在 POSIX 上是**另一个文件**：替模型修剪等于替它改目标。
        var (path, content) = FsWriteToolArgs.Parse(" a b.txt ", "line1\r\nline2\n");

        Assert.Equal(" a b.txt ", path);
        // 内容逐字透传（行尾也不归一——归一发生在后端，不在这里）。
        Assert.Equal("line1\r\nline2\n", content);
    }

    [Fact]
    public void T2335TheEnvelopeNamesThePathAndTheOperationButNeverEchoesContent()
    {
        const string path = "/ws/a.txt";

        Assert.Equal(
            "<path>/ws/a.txt</path>\n<type>file</type>\n<content>\nCreated file\n</content>",
            FsWriteToolArgs.FormatOutput(path, FsWriteOperation.Create));

        Assert.Equal(
            "<path>/ws/a.txt</path>\n<type>file</type>\n<content>\nUpdated file\n</content>",
            FsWriteToolArgs.FormatOutput(path, FsWriteOperation.Update));
    }
}
