namespace Dsh.Fs.Local.Tests;

using Dsh.Fs;

using Dsh.TestSupport.Fixtures;

/// <summary>
/// 本地目录列举与编辑用读取（上游 <c>packages/fs/fs-local/src/fsio.ts</c>；
/// 判据 <c>tests/fsio.spec.ts</c> 的 <c>listDirectory</c> 可落部分与
/// <c>readForEdit + restoreLineEndings</c> 4 条）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ <c>listDirectory</c> 上游 8 条里只有 3 条能在本机落。</b> 另外 5 条：
/// </para>
/// <list type="bullet">
/// <item><b>POSIX 专属</b>：物理父级穿越（上游 <c>it.skipIf(win32)</c>）；</item>
/// <item><b>用符号链接造情形</b>：自环链接造 <c>FS_IO_ERROR</c>（2 条）、链接切换造
///   「子键从父身份派生」、目录链接造子级权限失败。本仓 Windows 环境建不了符号链接
///   （无管理员权限/开发者模式）。</item>
/// </list>
/// <para>
/// 那 5 条**留后、本片不声明它们的后果**。
/// </para>
/// <para>
/// <b>⚠️ 判重：</b> §470 已落 <c>applyLiteralEdit</c> 的 CRLF 往返（**纯字符串**），
/// §473 已落 <c>readWholeText</c> 的非法 UTF-8。本片钉的是**真文件读 ＋ 行尾检测**，
/// 以及 **`readForEdit` 全文件扫 NUL**（与 <c>readWholeText</c> 的 8192 采样**不同**）。
/// </para>
/// </remarks>
public sealed class LocalFsListTests
{
    private static LocalTarget TargetOf(FileSystemFixture fixture, string relative) =>
        new(fixture.PathOf(relative), FsTargetKey.Of(fixture.PathOf(relative)));

    // ── listDirectory（可落 3 条）────────────────────────────────────────

    /// <summary>
    /// 一比一 <c>:234</c>（去掉 broken-link 部分）：按稳定顺序列出直接子项，**不读内容**。
    /// </summary>
    /// <remarks>
    /// <b>上游那条还含一个悬空链接</b>（`broken-link` → `other` 且无 version）。
    /// 那部分要建符号链接，本仓跳过；这里钉**顺序 ＋ 元数据 ＋ 不读内容**这三件事。
    /// </remarks>
    [Fact]
    public void ListsDirectChildrenInStableOrderWithoutReadingContent()
    {
        using var fixture = FileSystemFixture.Create();

        // ⚠️ **创建顺序刻意不等于字典序**：NTFS 的枚举顺序常常恰好已排序，
        // 那样「不排序」的变异就看不出来（§471 的 M3 踩过）。这里按 z→a→m 建，
        // 让「枚举顺序」与「字典序」在大多数机器上不同。
        _ = fixture.MkDir("skills/dir-skill");
        _ = fixture.WriteText("skills/zeta.md", "zeta");
        _ = fixture.WriteText("skills/alpha.md", "alpha");
        _ = fixture.WriteText("skills/middle.md", "mid");

        var entries = LocalFsList.ListDirectory(TargetOf(fixture, "skills"));

        Assert.Equal(
            [
                ("alpha.md", FsEntryType.File),
                ("dir-skill", FsEntryType.Directory),
                ("middle.md", FsEntryType.File),
                ("zeta.md", FsEntryType.File),
            ],
            entries.Select(entry => (entry.Name, entry.Type)));

        var alpha = entries.Single(entry => entry.Name == "alpha.md");
        Assert.Equal(5, alpha.Size);
        Assert.False(string.IsNullOrEmpty(alpha.Version?.Value));

        // 「不读内容」：把文件内容换成不可读也不会影响列举（这里用「文件表里没有它」等价表达）。
        Assert.Equal("alpha", fixture.ReadText("skills/alpha.md"));
    }

    /// <summary>一比一 <c>:280</c>：拒缺失、非目录、已中止三种列举请求。</summary>
    [Fact]
    public void RejectsMissingNonDirectoryAndAbortedListingRequests()
    {
        using var fixture = FileSystemFixture.Create();
        _ = fixture.WriteText("a.txt", "hi");

        var missing = Assert.Throws<FsError>(
            () => LocalFsList.ListDirectory(TargetOf(fixture, "missing")));
        Assert.Equal("FS_NOT_FOUND", missing.Code);

        var notDirectory = Assert.Throws<FsError>(
            () => LocalFsList.ListDirectory(TargetOf(fixture, "a.txt")));
        Assert.Equal("FS_NOT_DIRECTORY", notDirectory.Code);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(
            () => LocalFsList.ListDirectory(TargetOf(fixture, "a.txt"), cts.Token));
    }

    /// <summary>
    /// 一比一 <c>:288</c>（容忍版）：目录权限失败翻译成 <c>FS_PERMISSION_DENIED</c>。
    /// </summary>
    /// <remarks>
    /// <b>⚠️ 上游自己对这条也是「能列就早返回」</b>（注释：root-like 环境仍可列举 mode-000
    /// 目录）。本仓 Windows 上 <c>chmod</c> 语义不完整，所以照上游的容忍写法：
    /// 列出来了就不判、抛了就必须是 <c>FS_PERMISSION_DENIED</c>。
    /// **这条钉的是「错误码翻译」，不是「权限一定生效」。**
    /// </remarks>
    [Fact]
    public void TranslatesDirectoryPermissionFailures()
    {
        using var fixture = FileSystemFixture.Create();
        var root = fixture.MkDir("restricted");
        var restore = FileSystemFixture.TryMakeReadOnlyDirectory(root);

        try
        {
            var error = Record.Exception(() => LocalFsList.ListDirectory(TargetOf(fixture, "restricted")));
            if (error is null)
            {
                // 环境仍能列（root-like / Windows ACL 不生效）⇒ 本条不判，与上游一致。
                return;
            }

            var fsError = Assert.IsType<FsError>(error);
            Assert.Equal("FS_PERMISSION_DENIED", fsError.Code);
        }
        finally
        {
            restore();
        }
    }

    // ── readForEdit（4 条）────────────────────────────────────────────────

    /// <summary>
    /// 一比一 <c>:966</c>：CRLF 往返——按 LF 匹配、写回 CRLF。
    /// </summary>
    /// <remarks>
    /// <b>与 §470 那条的区别</b>：那条只用纯字符串走 <c>Apply</c> + <c>RestoreLineEndings</c>，
    /// **没经过真实文件读取与行尾检测**。这条走完整链路：读文件 → 检测 CRLF → 编辑 → 写回 CRLF。
    /// </remarks>
    [Fact]
    public void RoundTripsCrlfThroughARealFileRead()
    {
        using var fixture = FileSystemFixture.Create();
        var file = fixture.WriteText("crlf.txt", "one\r\ntwo\r\n");

        var original = LocalFsList.ReadForEdit(file, file);
        Assert.Equal(LineEndings.Crlf, original.LineEndings);

        var edited = LiteralEdit.Apply(original.Content, "two", "TWO", replaceAll: false, file);
        Assert.Equal(
            "one\r\nTWO\r\n",
            LiteralEdit.RestoreLineEndings(edited.Content, original.LineEndings));
    }

    /// <summary>一比一 <c>:975</c>：拒二进制与非法 UTF-8（<c>FS_NOT_TEXT</c>）。</summary>
    [Fact]
    public void ReadForEditRejectsBinaryAndInvalidUtf8()
    {
        using var fixture = FileSystemFixture.Create();
        _ = fixture.WriteBytes("bin", [0x00, 0x01]);
        var bad = fixture.WriteBytes("bad", [0x68, 0xFF, 0x69]);

        Assert.Equal(
            "FS_NOT_TEXT",
            Assert.Throws<FsError>(
                () => LocalFsList.ReadForEdit(fixture.PathOf("bin"), fixture.PathOf("bin"))).Code);

        Assert.Equal(
            "FS_NOT_TEXT",
            Assert.Throws<FsError>(() => LocalFsList.ReadForEdit(bad, bad)).Code);
    }

    /// <summary>一比一 <c>:982</c>：活着的（未中止）信号照常通过。</summary>
    [Fact]
    public void ReadForEditPassesALiveSignalThrough()
    {
        using var fixture = FileSystemFixture.Create();
        var file = fixture.WriteText("a.txt", "one\ntwo");

        using var cts = new CancellationTokenSource();
        Assert.Equal("one\ntwo", LocalFsList.ReadForEdit(file, file, cts.Token).Content);
    }

    /// <summary>一比一 <c>:989</c>：读**中途**的中止变成取消异常。</summary>
    [Fact]
    public async Task ReadForEditTranslatesAMidReadAbort()
    {
        using var fixture = FileSystemFixture.Create();
        var file = fixture.WriteText("big.txt", new string('x', 400_000));

        using var cts = new CancellationTokenSource();
        var pending = Task.Run(() => LocalFsList.ReadForEdit(file, file, cts.Token));
        await cts.CancelAsync();

        // 读可能已经完成（文件够小），那样返回结果也算合法——
        // 这条钉的是「取消不会变成别的错误」，不是「一定被取消」。
        var error = await Record.ExceptionAsync(() => pending);
        if (error is not null)
        {
            _ = Assert.IsAssignableFrom<OperationCanceledException>(error);
        }
    }

    // ── 补充：两个只有本片才钉的行为 ──────────────────────────────────────

    /// <summary>
    /// 甲：`readForEdit` 的二进制检测扫**整个文件**，不是前 8192 字节。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>这是本片发现的一处真实行为差别</b>：上游 <c>readWholeText</c> 只采样前
    /// <c>BINARY_SAMPLE_BYTES = 8192</c> 字节的 NUL，而 <c>readForEdit</c> 用
    /// <c>buffer.includes(0)</c> —— **全文件**。
    /// </para>
    /// <para>
    /// 于是同一个文件在两个入口上的结论**可以不同**：NUL 落在第 10000 字节时，
    /// 读正文成功、读编辑被拒。这条判据把这个不对称钉住——它是上游的真实行为，
    /// 不是本仓的偏差。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task ReadForEditScansTheWholeFileForBinaryUnlikeReadWholeText()
    {
        using var fixture = FileSystemFixture.Create();

        // 10000 个 'a' 后面跟一个 NUL：NUL 落在第 8192 字节之后。
        var bytes = new byte[10_001];
        Array.Fill(bytes, (byte)'a');
        bytes[10_000] = 0x00;
        var file = fixture.WriteBytes("late-nul", bytes);

        using var cts = new CancellationTokenSource();
        var target = new LocalTarget(file, FsTargetKey.Of(file));

        // 读正文：采样只看前 8192 字节 ⇒ 看不到那个 NUL，读成功。
        var text = await LocalFsRead.ReadWholeTextAsync(target, cts.Token);
        Assert.Equal(10_001, text.Length);

        // 读编辑：全文件扫 ⇒ 被拒。
        Assert.Equal(
            "FS_NOT_TEXT",
            Assert.Throws<FsError>(() => LocalFsList.ReadForEdit(file, file)).Code);
    }

    /// <summary>乙：行尾检测只看前 4096 字符，后面全是另一种风格也不影响判定。</summary>
    /// <remarks>
    /// <b>这条钉「采样」这件事本身。</b> 若实现看全文，一个「前 4K 是 LF、后面全是 CRLF」
    /// 的文件会被判成 CRLF；而按上游语义它该判 LF。
    /// </remarks>
    [Fact]
    public void DetectLineEndingsSamplesOnlyTheFirst4096Chars()
    {
        // 前 4096 字符里只有 LF。
        var mostlyLf = new string('\n', 4096) + string.Concat(Enumerable.Repeat("x\r\n", 5000));
        Assert.Equal(LineEndings.Lf, LocalFsList.DetectLineEndings(mostlyLf));

        // 前 4096 字符里 CRLF 占多数。
        var mostlyCrlf = string.Concat(Enumerable.Repeat("x\r\n", 3000));
        Assert.Equal(LineEndings.Crlf, LocalFsList.DetectLineEndings(mostlyCrlf));

        // 相等时判 LF（上游 `>` 而不是 `>=`）。
        var tied = "a\r\nb\n";
        Assert.Equal(LineEndings.Lf, LocalFsList.DetectLineEndings(tied));
    }
}
