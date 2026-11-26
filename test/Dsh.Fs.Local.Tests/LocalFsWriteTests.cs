using System.Runtime.Versioning;
using System.Security.AccessControl;
using Dsh.Ai;
using Dsh.TestSupport.Fixtures;
using Xunit;

namespace Dsh.Fs.Local.Tests;

using Dsh.Fs;

/// <summary>
/// <c>fs/fs-local/tests/fsio.spec.ts</c> 的 <c>writeFileAtomic — temp-file safety</c> 一族（17 条）。
/// </summary>
/// <remarks>
/// <para>
/// 这一族与 §473 的注入缺口**性质不同**：上游把平台边界与故障场景放在
/// <c>FsIoInternals</c> 这个**生产函数参数**里，本仓照搬同一组注入缝即可逐条落。
/// 只有 <c>creates new files owner-only by default</c> 那条是 POSIX 专属，本机跳过。
/// </para>
/// <para>
/// <b>取消形状差（§473 既定）：</b>上游报 <c>FsError('FS_ABORTED')</c>，本仓用 .NET 原生的
/// <see cref="OperationCanceledException"/>。判据钉「取消前后不留文件」，不钉异常类型。
/// </para>
/// </remarks>
public sealed class LocalFsWriteTests
{
    private static readonly FsCreateIfAbsent Guarded = new("display/a.txt");

    /// <summary>私有暂存目录与独占临时文件；提交后不残留 .tmp。</summary>
    [Fact]
    public async Task WritesThroughAPrivateStagingDirAndOwnerOnlyTempFile()
    {
        using var fixture = FileSystemFixture.Create();
        var file = fixture.WriteText("a.txt", "old");

        var inspected = false;
        var internals = new FsWriteInternals
        {
            InspectTemp = paths =>
            {
                inspected = true;
                Assert.True(Directory.Exists(paths.StagingDir));
                Assert.True(File.Exists(paths.TempPath));
                Assert.Equal("hello", ReadWhileWriteHandleOpen(paths.TempPath));
                return Task.CompletedTask;
            },
        };

        await LocalFsWrite.WriteAtomicAsync(file, "hello", Convert.ToInt32("640", 8), default, internals);

        Assert.True(inspected);
        Assert.Equal("hello", File.ReadAllText(file));
        Assert.DoesNotContain(
            Directory.GetFileSystemEntries(fixture.Root),
            n => n.Contains(".tmp", StringComparison.Ordinal));
    }

    /// <summary>
    /// Windows：暂存文件在承载内容之前就已带上目标的 DACL，替换后目标仍保留该策略。
    /// </summary>
    [Fact]
    public async Task ProtectsStagedContentWithTheTargetDaclAndPreservesIt()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "DACL semantics are Windows-only (upstream skips off win32)");
        // SkipWhen 之后这行是死代码，但给 CA1416 一个静态平台守卫。
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var fixture = FileSystemFixture.Create();
        var file = fixture.WriteText("protected.txt", "old");
        var expected = DaclOf(file);

        var tempPolicySeen = false;
        var internals = new FsWriteInternals
        {
            InspectTemp = paths =>
            {
                tempPolicySeen = true;
                if (OperatingSystem.IsWindows())
                {
                    Assert.Equal(expected, DaclOf(paths.TempPath));
                }

                return Task.CompletedTask;
            },
        };

        await LocalFsWrite.WriteAtomicAsync(file, "new", Convert.ToInt32("666", 8), default, internals);

        Assert.True(tempPolicySeen);
        Assert.Equal("new", File.ReadAllText(file));
        Assert.Equal(expected, DaclOf(file));
    }

    /// <summary>先复制 DACL、再写内容、最后走安全替换——调用顺序本身是判据。</summary>
    [Fact]
    public async Task CopiesDaclBeforeContentAndPublishesThroughSecureReplacement()
    {
        using var fixture = FileSystemFixture.Create();
        var file = fixture.WriteText("a.txt", "old");
        var calls = new List<string>();

        var internals = new FsWriteInternals
        {
            Platform = "win32",
            CopyFileDacl = (source, temp) =>
            {
                calls.Add($"copy:{source}");
                // ⚠️ 复制发生在写内容之前 ⇒ 此刻临时文件必须还是空的。
                Assert.Equal(string.Empty, ReadWhileWriteHandleOpen(temp));
                return Task.CompletedTask;
            },
            ReplaceFile = (target, temp) =>
            {
                calls.Add($"replace:{target}");
                File.Move(temp, target, overwrite: true);
                return Task.CompletedTask;
            },
        };

        await LocalFsWrite.WriteAtomicAsync(file, "new", Convert.ToInt32("666", 8), default, internals);

        Assert.Equal([$"copy:{file}", $"replace:{file}"], calls);
        Assert.Equal("new", File.ReadAllText(file));
    }

    /// <summary>新文件走目录继承，不触发 DACL 复制/安全替换。</summary>
    [Fact]
    public async Task CreatesNewWindowsFileWithoutReplacementCalls()
    {
        using var fixture = FileSystemFixture.Create();
        var file = fixture.PathOf("new.txt");

        static Task Unexpected(string _, string __)
            => throw new InvalidOperationException("unexpected native replacement call");

        var internals = new FsWriteInternals
        {
            Platform = "win32",
            CopyFileDacl = Unexpected,
            ReplaceFile = Unexpected,
        };

        await LocalFsWrite.WriteAtomicAsync(file, "new", null, default, internals);

        Assert.Equal("new", File.ReadAllText(file));
    }

    /// <summary>替换期间目标消失：已复制的 DACL 仍在临时文件上，直接改名重建。</summary>
    [Fact]
    public async Task RecreatesAVanishedWindowsTargetWithTheProtectedTemp()
    {
        using var fixture = FileSystemFixture.Create();
        var file = fixture.WriteText("a.txt", "old");

        var internals = new FsWriteInternals
        {
            Platform = "win32",
            CopyFileDacl = (_, _) => Task.CompletedTask,
            ReplaceFile = (_, _) => throw new FsIoException("ENOENT", "target vanished"),
        };

        await LocalFsWrite.WriteAtomicAsync(file, "new", Convert.ToInt32("666", 8), default, internals);

        Assert.Equal("new", File.ReadAllText(file));
    }

    /// <summary>安全替换失败原样抛出，旧内容保留，暂存目录被清理。</summary>
    [Fact]
    public async Task SurfacesAWindowsReplacementFailureAndCleansStaging()
    {
        using var fixture = FileSystemFixture.Create();
        var file = fixture.WriteText("a.txt", "old");
        var denied = new FsIoException("EACCES", "replace denied");

        var internals = new FsWriteInternals
        {
            Platform = "win32",
            CopyFileDacl = (_, _) => Task.CompletedTask,
            ReplaceFile = (_, _) => throw denied,
        };

        var caught = await Assert.ThrowsAsync<FsIoException>(
            () => LocalFsWrite.WriteAtomicAsync(file, "new", Convert.ToInt32("666", 8), default, internals));
        Assert.Same(denied, caught);

        Assert.Equal("old", File.ReadAllText(file));
        Assert.DoesNotContain(
            Directory.GetFileSystemEntries(fixture.Root),
            n => n.Contains(".tmp", StringComparison.Ordinal));
    }

    /// <summary>受保护创建的非冲突失败 → FS_IO_ERROR，cause 保留原始失败。</summary>
    [Fact]
    public async Task MapsANonCollisionGuardedCreateFailureAndCleansStaging()
    {
        using var fixture = FileSystemFixture.Create();
        var file = fixture.PathOf("a.txt");
        var denied = new FsIoException("EACCES", "link denied");

        var internals = new FsWriteInternals
        {
            LinkFile = (_, _) => throw denied,
        };

        var error = await Assert.ThrowsAsync<FsError>(
            () => LocalFsWrite.WriteAtomicAsync(file, "ours", null, default, internals, Guarded));
        Assert.Equal("FS_IO_ERROR", error.Code);
        Assert.Same(denied, error.InnerException);

        Assert.False(File.Exists(file));
        Assert.DoesNotContain(
            Directory.GetFileSystemEntries(fixture.Root),
            n => n.Contains(".tmp", StringComparison.Ordinal));
    }

    /// <summary>目标检查也失败时，报的是检查失败（不是 link 失败）。</summary>
    [Fact]
    public async Task MapsAGuardedCreateTargetInspectionFailureAndCleansStaging()
    {
        using var fixture = FileSystemFixture.Create();
        var file = fixture.PathOf("a.txt");
        var linkFailure = new FsIoException("EIO", "link failed");
        var inspectionFailure = new FsIoException("EACCES", "inspection denied");

        var internals = new FsWriteInternals
        {
            LinkFile = (_, _) => throw linkFailure,
            InspectPublicationTarget = _ => throw inspectionFailure,
        };

        var error = await Assert.ThrowsAsync<FsError>(
            () => LocalFsWrite.WriteAtomicAsync(file, "ours", null, default, internals, Guarded));
        Assert.Equal("FS_IO_ERROR", error.Code);
        Assert.Same(inspectionFailure, error.InnerException);

        Assert.False(File.Exists(file));
        Assert.DoesNotContain(
            Directory.GetFileSystemEntries(fixture.Root),
            n => n.Contains(".tmp", StringComparison.Ordinal));
    }

    /// <summary>EEXIST 即使目标在检查前消失，也仍报 FS_NOT_OBSERVED。</summary>
    [Fact]
    public async Task RejectsAGuardedCreateCollisionThatVanishesBeforeInspection()
    {
        using var fixture = FileSystemFixture.Create();
        var file = fixture.PathOf("a.txt");
        var collision = new FsIoException("EEXIST", "target existed");

        var internals = new FsWriteInternals
        {
            LinkFile = (_, _) => throw collision,
        };

        var error = await Assert.ThrowsAsync<FsError>(
            () => LocalFsWrite.WriteAtomicAsync(file, "ours", null, default, internals, new FsCreateIfAbsent(file)));
        Assert.Equal("FS_NOT_OBSERVED", error.Code);
        Assert.Equal($"cannot overwrite existing \"{file}\" without reading it first", error.Message);
        Assert.Same(collision, error.InnerException);

        Assert.False(File.Exists(file));
        Assert.DoesNotContain(
            Directory.GetFileSystemEntries(fixture.Root),
            n => n.Contains(".tmp", StringComparison.Ordinal));
    }

    /// <summary>并发创建者出现时，用**展示路径**与**目标类型**分类，且不覆盖对方。</summary>
    [Fact]
    public async Task UsesDisplayPathAndTargetTypeForAGuardedCompetitor()
    {
        using var fixture = FileSystemFixture.Create();
        var file = fixture.PathOf("a.txt");
        var display = fixture.PathOf("linked-workspace/a.txt");

        var competitorWroteFile = new FsWriteInternals
        {
            InspectTemp = _ =>
            {
                File.WriteAllText(file, "competitor");
                return Task.CompletedTask;
            },
        };
        var error = await Assert.ThrowsAsync<FsError>(
            () => LocalFsWrite.WriteAtomicAsync(file, "ours", null, default, competitorWroteFile, new FsCreateIfAbsent(display)));
        Assert.Equal("FS_NOT_OBSERVED", error.Code);
        Assert.Equal($"cannot overwrite existing \"{display}\" without reading it first", error.Message);
        Assert.Equal("competitor", File.ReadAllText(file));

        File.Delete(file);
        var competitorMadeDirectory = new FsWriteInternals
        {
            InspectTemp = _ =>
            {
                Directory.CreateDirectory(file);
                return Task.CompletedTask;
            },
        };
        error = await Assert.ThrowsAsync<FsError>(
            () => LocalFsWrite.WriteAtomicAsync(file, "ours", null, default, competitorMadeDirectory, new FsCreateIfAbsent(display)));
        Assert.Equal("FS_NOT_REGULAR_FILE", error.Code);
        Assert.Equal($"cannot write \"{display}\": not a regular file", error.Message);
        Assert.True(Directory.Exists(file));
    }

    /// <summary>提交**后**的暂存清理失败不把成功写入翻成失败。</summary>
    [Fact]
    public async Task DoesNotTurnPostCommitCleanupFailureIntoAFailedWrite()
    {
        using var fixture = FileSystemFixture.Create();
        var file = fixture.PathOf("a.txt");

        var internals = new FsWriteInternals
        {
            RemoveStagingDir = _ => throw new IOException("staging cleanup failed"),
        };

        await LocalFsWrite.WriteAtomicAsync(file, "ours", null, default, internals, Guarded);

        Assert.Equal("ours", File.ReadAllText(file));
    }

    /// <summary>POSIX 专属：新文件默认 owner-only（0600）。</summary>
    [Fact]
    public async Task CreatesNewFilesOwnerOnlyByDefault()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "POSIX mode bits are not observable on Windows (upstream skips too)");
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var fixture = FileSystemFixture.Create();
        var file = fixture.PathOf("a.txt");
        await LocalFsWrite.WriteAtomicAsync(file, "hello", null, default);

        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(file));
    }

    /// <summary>已存在的暂存路径绝不被覆盖：独占打开必须失败，且里面的东西原样保留。</summary>
    [Fact]
    public async Task OpensStagingPathsExclusively()
    {
        using var fixture = FileSystemFixture.Create();
        var file = fixture.PathOf("a.txt");
        const string tempDirName = ".fixed-temp.tmpdir";
        var precious = fixture.WriteText($"{tempDirName}/PRECIOUS", "keep");

        var internals = new FsWriteInternals
        {
            TempDirName = _ => tempDirName,
        };

        // 上游钉 errno EEXIST；本仓 IOException 没有 code 字段 ⇒ 钉等价后果：
        // 打开失败 + 已有内容不被覆盖 + 目标没建。
        await Assert.ThrowsAnyAsync<IOException>(
            () => LocalFsWrite.WriteAtomicAsync(file, "hello", null, default, internals));

        Assert.Equal("keep", File.ReadAllText(precious));
        Assert.False(File.Exists(file));
    }

    /// <summary>父目录不存在时按需创建。</summary>
    [Fact]
    public async Task CreatesParentDirectoriesAsNeeded()
    {
        using var fixture = FileSystemFixture.Create();
        var file = fixture.PathOf("nested/deep/a.txt");

        await LocalFsWrite.WriteAtomicAsync(file, "hi", null, default);

        Assert.Equal("hi", File.ReadAllText(file));
    }

    /// <summary>未中止的信号原样穿过写入。</summary>
    [Fact]
    public async Task PassesALiveSignalThroughTheWrite()
    {
        using var fixture = FileSystemFixture.Create();
        var file = fixture.PathOf("a.txt");

        await LocalFsWrite.WriteAtomicAsync(file, "hi", null, CancellationToken.None);

        Assert.Equal("hi", File.ReadAllText(file));
    }

    /// <summary>入口已中止：在任何文件操作之前抛，且不建目标。</summary>
    [Fact]
    public async Task AbortsBeforeWritingWhenTheSignalIsAlreadyAborted()
    {
        using var fixture = FileSystemFixture.Create();
        var file = fixture.PathOf("a.txt");
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => LocalFsWrite.WriteAtomicAsync(file, "hi", null, cts.Token));

        Assert.False(File.Exists(file));
    }

    /// <summary>
    /// 乙：**暂存完成、发布之前**到达的取消也照抛，且目标不被创建。
    /// </summary>
    /// <remarks>
    /// <b>⚠️ 这条补的是上游没有钉的窗口。</b> 上游只测「入口已中止」，
    /// 但 <c>throwIfAborted</c> 在发布前还写了一遍。用 <see cref="FsWriteInternals.InspectTemp"/>
    /// 在写完临时文件后取消，正好落在这个窗口里；没有这条，删掉那道门不会有任何判据变红
    /// （§475 的变异 M7 实测如此）。
    /// </remarks>
    [Fact]
    public async Task AbortsBetweenStagingAndPublication()
    {
        using var fixture = FileSystemFixture.Create();
        var file = fixture.PathOf("a.txt");
        using var cts = new CancellationTokenSource();

        var internals = new FsWriteInternals
        {
            InspectTemp = _ =>
            {
                cts.Cancel();
                return Task.CompletedTask;
            },
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => LocalFsWrite.WriteAtomicAsync(file, "hi", null, cts.Token, internals));

        Assert.False(File.Exists(file));
        Assert.DoesNotContain(
            Directory.GetFileSystemEntries(fixture.Root),
            n => n.Contains(".tmp", StringComparison.Ordinal));
    }

    /// <summary>最终发布失败（目标是目录）时，暂存文件不能残留。</summary>
    [Fact]
    public async Task CleansUpTheTempFileWhenTheFinalRenameFails()
    {
        using var fixture = FileSystemFixture.Create();
        var occupied = fixture.MkDir("occupied");

        await Assert.ThrowsAnyAsync<Exception>(
            () => LocalFsWrite.WriteAtomicAsync(occupied, "hi", null, default));

        Assert.DoesNotContain(
            Directory.GetFileSystemEntries(fixture.Root),
            n => n.Contains(".tmp", StringComparison.Ordinal));
    }

    /// <summary>
    /// 在写句柄仍打开时读临时文件。
    /// </summary>
    /// <remarks>
    /// <b>形状差：</b>上游 Node 的 <c>handle.writeFile</c> 不持有 OS 级锁，
    /// <c>readFile(tempPath)</c> 可直接读；本仓 <see cref="FileStream"/> 持有写句柄，
    /// 而 <see cref="File.ReadAllText(string)"/> 默认 <c>FileShare.Read</c> 不容忍它
    /// （Windows 共享检查是双向的）。显式用 <c>FileShare.ReadWrite</c> 打开即可。
    /// </remarks>
    private static string ReadWhileWriteHandleOpen(string path)
    {
        using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    [SupportedOSPlatform("windows")]
    private static string DaclOf(string path)
        => new FileInfo(path)
            .GetAccessControl(AccessControlSections.Access)
            .GetSecurityDescriptorSddlForm(AccessControlSections.Access);
}
