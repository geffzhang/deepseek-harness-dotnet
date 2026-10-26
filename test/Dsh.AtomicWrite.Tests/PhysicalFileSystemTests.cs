namespace Dsh.AtomicWrite.Tests;

/// <summary>
/// <see cref="PhysicalFileSystem"/> 的 errno 翻译：**上游没有这一层**（Node 直接给 errno 字符串），
/// 所以这三条是本仓自己补的判据。
/// </summary>
/// <remarks>
/// <para>
/// 上游的用例靠 <c>vi.mock</c> 注入带 <c>code</c> 的异常，于是"独占创建撞车长什么样"这个问题
/// 在那边不存在。本仓必须自己把宿主异常翻译成协议分类，翻译错了的后果不是崩，是**静默把争用
/// 当成真错误抛出去**（八路抢一个死者的锁时必现）或者**把真错误当成争用等到超时**。
/// </para>
/// <para>
/// 这里全部走真磁盘、不注入，因为要判的正是"真的那个异常长什么样"。
/// </para>
/// </remarks>
public sealed class PhysicalFileSystemTests : TempRoots
{
    private static readonly UnixFileMode OwnerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    [Fact]
    public async Task ClassifiesARealExclusiveCreateCollisionAsContention()
    {
        // 判据的来源是**实测**：Windows 上 `FileMode.CreateNew` 撞到已存在的文件给 IOException ＋
        // HResult 0x80070050（ERROR_FILE_EXISTS），Unix 上是 EEXIST。两条分支的落点都必须是
        // AlreadyExists——分类落到 Other 会让上层把一次正常争用当真错误抛出去。
        var path = Path.Join(NewRoot(), "document.lock");
        await File.WriteAllTextAsync(path, "1\n");

        var error = await Assert.ThrowsAsync<AtomicFileSystemException>(
            () => PhysicalFileSystem.Instance.WriteNewAsync(path, "2\n"u8.ToArray(), OwnerOnly));

        Assert.Equal(AtomicFileErrorCode.AlreadyExists, error.Code);
    }

    [Fact]
    public async Task ClassifiesADirectoryInTheWayAsPermissionOnWindows()
    {
        // **Windows 上撞到同名目录给的不是"已存在"，是"拒绝访问"**（实测：UnauthorizedAccessException
        // ＋ HResult 0x80070005）。于是它走上层"权限错误 + 路径存在 ⇒ 争用"那条分支，仍然是争用，
        // 但分类不是 AlreadyExists。上游没有这一层，这条判据只钉住本机的测量结果。
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("Unix 上同名目录给的是 EISDIR，本机量不到（C185）。");
        }

        var path = Path.Join(NewRoot(), "occupied.lock");
        Directory.CreateDirectory(path);

        var error = await Assert.ThrowsAsync<AtomicFileSystemException>(
            () => PhysicalFileSystem.Instance.WriteNewAsync(path, "1\n"u8.ToArray(), OwnerOnly));

        Assert.Equal(AtomicFileErrorCode.Permission, error.Code);
    }

    [Fact]
    public async Task ClassifiesAMissingParentAsANonContentionFailure()
    {
        // 父目录不在时独占创建给 DirectoryNotFoundException。它**不能**被当成争用：当成争用就会
        // 一直等满两秒再报"超时"，而真正的原因（路径是错的）被那句超时盖掉。
        var path = Path.Join(NewRoot(), "absent", "document.lock");

        var error = await Assert.ThrowsAsync<AtomicFileSystemException>(
            () => PhysicalFileSystem.Instance.WriteNewAsync(path, "1\n"u8.ToArray(), OwnerOnly));

        Assert.Equal(AtomicFileErrorCode.NotFound, error.Code);
    }
}
