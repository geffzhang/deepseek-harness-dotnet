namespace Dsh.AtomicWrite.Tests;

/// <summary>
/// <see cref="AtomicFile.WriteFileAtomicAsync"/>：上游 <c>describe('writeFileAtomic')</c> 的 8 条 <c>it</c>。
/// </summary>
/// <remarks>
/// <b>这 8 条里有 3 条在 Windows 上判不到它们最想判的那件事</b>——权限位。上游用
/// <c>if (process.platform !== 'win32')</c> 把它们跳过去；本仓照做，但**不假装那一半也绿了**：
/// 权限相关的那两行断言在 Windows 上不执行，符号链接那条整条跳过（本机没有
/// `SeCreateSymbolicLinkPrivilege`）。
/// </remarks>
public sealed class WriteFileAtomicTests : TempRoots
{
    private static readonly UnixFileMode OwnerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    private static readonly UnixFileMode OwnerOnlyDirectory =
        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    [Fact]
    public async Task PreservesNonUtf8BinaryContent()
    {
        // 上游这一条盯的是"别把它当文本过一次编码"。字节里 0x00 与 0xff 都在，任何一次
        // UTF-8 往返都会坏掉；而这条通道最常写的东西之一恰恰是可执行的原生小帮工。
        var path = Path.Join(NewRoot(), "native-helper");
        byte[] bytes = [0x00, 0xff, 0x80, 0xcf, 0xfa, 0xed, 0xfe];

        await AtomicFile.WriteFileAtomicAsync(path, bytes, new WriteFileOptions { Mode = OwnerOnlyDirectory });

        Assert.Equal(bytes, await File.ReadAllBytesAsync(path));
    }

    [Fact]
    public async Task CreatesTheFileAndItsParentsWithTheStatedMode()
    {
        var root = NewRoot();
        var target = Path.Join(root, "nested", "deep", "doc.yaml");

        await AtomicFile.WriteFileAtomicAsync(
            target,
            "a: 1\n",
            new WriteFileOptions { DirMode = OwnerOnlyDirectory, Mode = OwnerOnly });

        Assert.Equal("a: 1\n", await File.ReadAllTextAsync(target));

        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(OwnerOnlyDirectory, File.GetUnixFileMode(Path.GetDirectoryName(target)!));
            Assert.Equal(OwnerOnly, File.GetUnixFileMode(target));
        }
    }

    [Fact]
    public async Task ReplacesExistingContentAndNarrowsAWiderPermissionFile()
    {
        // **权限位的判据只在 Unix 上成立**（Windows 上 `UnixFileMode` 没有对应物）。上游同样
        // 把这半段跳过；这里保留同一条用例是因为"内容被整份换掉"那一半两边都能判。
        var root = NewRoot();
        var target = Path.Join(root, "doc.yaml");
        await File.WriteAllTextAsync(target, "old");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(target, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
        }

        await AtomicFile.WriteFileAtomicAsync(target, "new", new WriteFileOptions { Mode = OwnerOnly });

        Assert.Equal("new", await File.ReadAllTextAsync(target));
        if (!OperatingSystem.IsWindows()) Assert.Equal(OwnerOnly, File.GetUnixFileMode(target));
    }

    [Fact]
    public async Task ReplacesASymlinkedTargetItselfWithoutWritingThrough()
    {
        if (OperatingSystem.IsWindows())
        {
            // 本机没有 `SeCreateSymbolicLinkPrivilege`，建不出链接 ⇒ 这条通道在这里**无法判定**。
            // 写成"跳过"而不是"改成不建链接也能过"：后者会让判据变成恒真。
            Assert.Skip("需要符号链接创建权限（Windows 上默认没有）");
        }

        var root = NewRoot();
        var victim = Path.Join(root, "victim");
        await File.WriteAllTextAsync(victim, "victim-content");
        var target = Path.Join(root, "doc.yaml");
        File.CreateSymbolicLink(target, victim);

        await AtomicFile.WriteFileAtomicAsync(target, "replaced", new WriteFileOptions { Mode = OwnerOnly });

        // 三条一起断：链接本身被换成普通文件、目标内容是新内容、被指向的那个文件**没被动**。
        // 少最后一条，"写穿到被指向的文件"这条错法也能让前两条绿（`File.WriteAllText` 就会那样）。
        Assert.Null(new FileInfo(target).LinkTarget);
        Assert.Equal("replaced", await File.ReadAllTextAsync(target));
        Assert.Equal("victim-content", await File.ReadAllTextAsync(victim));
    }

    [Fact]
    public async Task RetriesTransientWindowsRenameInterference()
    {
        var fileSystem = new FaultyFileSystem { Windows = true };
        fileSystem.RenameFailures.Enqueue(AtomicFileErrorCode.Access);
        fileSystem.RenameFailures.Enqueue(AtomicFileErrorCode.Busy);
        fileSystem.RenameFailures.Enqueue(AtomicFileErrorCode.Permission);

        var root = NewRoot();
        var target = Path.Join(root, "document");
        await File.WriteAllTextAsync(target, "old");

        await AtomicFile.WriteFileAtomicAsync(
            target, "new", new WriteFileOptions { Mode = OwnerOnly }, fileSystem);

        // 三次瞬时失败 + 一次成功 ⇒ 四次尝试，退避 20/40/80。
        Assert.Equal(4, fileSystem.RenameAttempts);
        Assert.Equal(
            [TimeSpan.FromMilliseconds(20), TimeSpan.FromMilliseconds(40), TimeSpan.FromMilliseconds(80)],
            fileSystem.Backoffs);
        Assert.Equal("new", await File.ReadAllTextAsync(target));
        Assert.Empty(Directory.GetFiles(root, "*.tmp"));
    }

    [Fact]
    public async Task LeavesNoTempSiblingAfterBoundedWindowsRetriesExpire()
    {
        var fileSystem = new FaultyFileSystem { Windows = true };
        for (var attempt = 0; attempt < 9; attempt++)
        {
            fileSystem.RenameFailures.Enqueue(AtomicFileErrorCode.Permission);
        }

        var root = NewRoot();
        var target = Path.Join(root, "document");
        await File.WriteAllTextAsync(target, "old");

        var error = await Assert.ThrowsAsync<AtomicFileSystemException>(
            () => AtomicFile.WriteFileAtomicAsync(target, "new", new WriteFileOptions { Mode = OwnerOnly }, fileSystem));

        // **九次尝试、八次等待**：`retries` 从 0 起、`>= 8` 才放弃。差一在这里就是"少试一次"。
        Assert.Equal(AtomicFileErrorCode.Permission, error.Code);
        Assert.Equal(9, fileSystem.RenameAttempts);
        Assert.Equal(8, fileSystem.Backoffs.Count);
        Assert.Equal(
            [
                TimeSpan.FromMilliseconds(20), TimeSpan.FromMilliseconds(40), TimeSpan.FromMilliseconds(80),
                TimeSpan.FromMilliseconds(160), TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(200),
                TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(200),
            ],
            fileSystem.Backoffs);

        // 旧内容还在（改名没成功，绝不能出现"半份新文件"），临时文件也不许留。
        Assert.Equal("old", await File.ReadAllTextAsync(target));
        Assert.Empty(Directory.GetFiles(root, "*.tmp"));
    }

    [Fact]
    public async Task DoesNotRetryAWindowsRenameFailureWithoutATransientCode()
    {
        var fileSystem = new FaultyFileSystem { Windows = true };
        fileSystem.RenameFailures.Enqueue(null);

        var root = NewRoot();
        var target = Path.Join(root, "document");

        var error = await Assert.ThrowsAsync<IOException>(
            () => AtomicFile.WriteFileAtomicAsync(target, "new", new WriteFileOptions { Mode = OwnerOnly }, fileSystem));

        Assert.Contains("without a code", error.Message, StringComparison.Ordinal);
        Assert.Equal(1, fileSystem.RenameAttempts);
        Assert.Empty(Directory.GetFiles(root, "*.tmp"));
    }

    [Fact]
    public async Task DoesNotRetryRenamePermissionFailuresOutsideWindows()
    {
        // **这条与上一条成对。** 只写"Windows 上重试三次"的话，一个"无条件重试"的实现照样全绿；
        // 非 Windows 侧一个都不许重试，才把 `IsWindows` 这个条件钉住。
        var fileSystem = new FaultyFileSystem { Windows = false };
        fileSystem.RenameFailures.Enqueue(AtomicFileErrorCode.Permission);

        var target = Path.Join(NewRoot(), "document");

        var error = await Assert.ThrowsAsync<AtomicFileSystemException>(
            () => AtomicFile.WriteFileAtomicAsync(target, "new", new WriteFileOptions { Mode = OwnerOnly }, fileSystem));

        Assert.Equal(AtomicFileErrorCode.Permission, error.Code);
        Assert.Equal(1, fileSystem.RenameAttempts);
        Assert.Empty(fileSystem.Backoffs);
    }
}
