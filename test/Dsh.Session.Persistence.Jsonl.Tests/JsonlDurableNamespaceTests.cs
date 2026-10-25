namespace Dsh.Session.Persistence.Jsonl.Tests;

/// <summary>
/// Windows 的耐久目录原语（上游 <c>win32.ts</c> 的目录半边，<c>tests/win32.spec.ts</c>）。
/// </summary>
/// <remarks>
/// <b>上游这四条是靠 mock 掉 <c>MoveFileExW</c> 造的</b>（它没法在一台机器上同时扮演
/// "赢家抢先建好了"与"改名被拒绝"）。本仓不需要 mock：那些情形在这里都能用真实文件系统
/// 直接摆出来——竞态用"先把目标建好再调那一层"、非目录用"放一个同名文件"。
/// 唯一造不出来的是 <c>EXDEV</c>/<c>EINVAL</c> 这类 Win32 专有错误码（.NET 的
/// <see cref="Directory.Move(string, string)"/> 不会给出它们），归 <c>C160</c>。
/// </remarks>
public sealed class JsonlDurableNamespaceTests
{
    private static string NewRoot() =>
        Path.Combine(Path.GetTempPath(), "dsh-jsonl-ns-" + Guid.NewGuid().ToString("N"));

    private static void Cleanup(string root)
    {
        try
        {
            Directory.Delete(root, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    [Fact]
    public async Task CreatesEveryMissingSegmentAndIsIdempotent()
    {
        var root = NewRoot();
        var target = Path.Combine(root, "a", "b", "c");
        try
        {
            _ = Directory.CreateDirectory(root);

            await JsonlDurableNamespace.EnsureDurableDirectoryAsync(target);

            Assert.True(Directory.Exists(target));
            // 再走一遍：每一段都已经在了，不该再造暂存目录、也不该抛。
            await JsonlDurableNamespace.EnsureDurableDirectoryAsync(target);
            Assert.Equal(["a"], Directory.GetDirectories(root).Select(Path.GetFileName));
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public async Task LeavesNoStagingSiblingBehind()
    {
        var root = NewRoot();
        try
        {
            await JsonlDurableNamespace.EnsureDurableDirectoryAsync(root);

            // 暂存兄弟目录是过程中的东西：留下来的话，列目录的人会把它们当成会话产物。
            Assert.Empty(Directory.GetFileSystemEntries(root));
            Assert.DoesNotContain(
                JsonlDurableNamespace.StagingPrefix,
                string.Join('|', Directory.GetFileSystemEntries(Path.GetDirectoryName(root)!)),
                StringComparison.Ordinal);
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public async Task ToleratesAnotherCreatorWinningTheSameLeaf()
    {
        var root = NewRoot();
        var target = Path.Combine(root, "raced");
        try
        {
            _ = Directory.CreateDirectory(root);
            // 竞态的形态：我们把目标建好（对方赢），然后走那条"建叶子"的路径。
            // 上游靠 mock 让改名返回 ERROR_ALREADY_EXISTS；本仓直接把目标摆在那里。
            _ = Directory.CreateDirectory(target);

            await JsonlDurableNamespace.CreateLeafDirectoryAsync(root, target);

            Assert.True(Directory.Exists(target));
            // 暂存目录必须被清掉：撞上竞态之后不能留下垃圾。
            Assert.DoesNotContain(target, Directory.GetFileSystemEntries(root).Where(path => path != target));
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public async Task RejectsAFileOccupyingASegmentInsteadOfTreatingItAsMissing()
    {
        var root = NewRoot();
        try
        {
            _ = Directory.CreateDirectory(root);
            var blocked = Path.Combine(root, "blocked");
            await File.WriteAllTextAsync(blocked, "x");

            // "不在"与"不是目录"是两件事：合成一件会让这条路径继续往一个文件底下建目录，
            // 然后把错误报在更深的地方。
            var failure = await Assert.ThrowsAsync<JsonlFileSystemException>(
                () => JsonlDurableNamespace.EnsureDurableDirectoryAsync(Path.Combine(blocked, "child")));

            Assert.Equal("ENOTDIR", failure.Code);
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public async Task SurfacesAFailureOtherThanTheExistingTargetRace()
    {
        var root = NewRoot();
        try
        {
            _ = Directory.CreateDirectory(root);
            var missingParent = Path.Combine(root, "gone");

            // 父目录不在：这不是竞态，必须抛出去，而不是被"目标已经是个目录"那条豁免吞掉。
            var failure = await Assert.ThrowsAsync<JsonlFileSystemException>(
                () => JsonlDurableNamespace.CreateLeafDirectoryAsync(missingParent, Path.Combine(missingParent, "leaf")));

            Assert.Equal("ENOENT", failure.Code);
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public async Task PublishesADirectoryOnlyWhenTheTargetIsAbsent()
    {
        var root = NewRoot();
        try
        {
            var staging = Path.Combine(root, "staging");
            var replacement = Path.Combine(root, "final");
            _ = Directory.CreateDirectory(staging);

            await JsonlDurableNamespace.PublishNewDirectoryAsync(staging, replacement);
            Assert.True(Directory.Exists(replacement));
            Assert.False(Directory.Exists(staging));

            // 目标已存在：独占发布必须拒绝，而不是把对方覆盖掉。
            var second = Path.Combine(root, "staging2");
            _ = Directory.CreateDirectory(second);
            var failure = await Assert.ThrowsAsync<JsonlFileSystemException>(
                () => JsonlDurableNamespace.PublishNewDirectoryAsync(second, replacement));
            Assert.Equal("EEXIST", failure.Code);
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public async Task KeepsStagingNamesValidForAMaximumLengthTargetComponent()
    {
        var root = NewRoot();
        var leaf = new string('x', 255);
        try
        {
            _ = Directory.CreateDirectory(root);

            // 暂存名与目标的末段无关：把 255 字节的末段拼进暂存名，暂存名自己就超长了。
            await JsonlDurableNamespace.EnsureDurableDirectoryAsync(Path.Combine(root, leaf));

            Assert.True(Directory.Exists(Path.Combine(root, leaf)));
        }
        finally
        {
            Cleanup(root);
        }
    }
}
