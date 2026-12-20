namespace Dsh.Attachment.Local.Tests;

using System.Text;
using Dsh.Ai;

/// <summary>上游 <c>tests/file-store.spec.ts</c> 的逐字节文件存储判据。</summary>
public sealed class AttachmentFileStoreTests
{
    private static string NewRoot(out string temp)
    {
        temp = TestSupport.NewTempRoot();
        return Path.Join(temp, "attachments", "v1");
    }

    [Fact]
    public void FileLeafName_SanitizesPathsControlCharactersAndReservedNames()
    {
        Assert.Equal("notes.pdf", AttachmentFileStore.FileLeafName("notes.pdf"));
        Assert.Equal("data.csv", AttachmentFileStore.FileLeafName("/home/user/data.csv"));
        Assert.Equal("report.docx", AttachmentFileStore.FileLeafName("C:\\Users\\me\\report.docx"));
        Assert.Equal("ab.txt", AttachmentFileStore.FileLeafName("a\0b\u001f.txt"));
        Assert.Equal("a_b_c_d_e_f_g_h.txt", AttachmentFileStore.FileLeafName("a<b>c:d\"e|f?g*h.txt"));
        Assert.Equal(255, AttachmentFileStore.FileLeafName(new string('x', 300) + ".bin").Length);
        var multibyte = AttachmentFileStore.FileLeafName(new string('文', 100) + ".txt");
        Assert.True(Encoding.UTF8.GetByteCount(multibyte) <= 255);
        Assert.Equal("report", AttachmentFileStore.FileLeafName("report. "));
        Assert.Equal("_CON", AttachmentFileStore.FileLeafName("CON"));
        Assert.Equal("_com1.txt", AttachmentFileStore.FileLeafName("com1.txt"));
        Assert.Equal("_con .txt", AttachmentFileStore.FileLeafName("con .txt"));
        Assert.Equal("com10.txt", AttachmentFileStore.FileLeafName("com10.txt"));
        Assert.Equal("file", AttachmentFileStore.FileLeafName(null));
        Assert.Equal("file", AttachmentFileStore.FileLeafName(string.Empty));
        Assert.Equal("file", AttachmentFileStore.FileLeafName("   "));
        Assert.Equal("file", AttachmentFileStore.FileLeafName("."));
        Assert.Equal("file", AttachmentFileStore.FileLeafName(".."));
    }

    [Fact]
    public async Task SaveFileVerbatim_StoresSanitizedNamesAndRejectsConflictingAliasAndMissingSource()
    {
        var root = NewRoot(out var temp);
        try
        {
            var reserved = await AttachmentFileStore.SaveFileVerbatimAsync(
                root, new SaveFileAttachment([], "NUL.txt"));
            Assert.Equal("_NUL.txt", reserved.Name);
            Assert.Empty(await File.ReadAllBytesAsync(AttachmentFileStore.StoredFilePath(root, reserved)));

            var multibyte = await AttachmentFileStore.SaveFileVerbatimAsync(
                root, new SaveFileAttachment([1], new string('文', 100)));
            Assert.True(Encoding.UTF8.GetByteCount(multibyte.Name) <= 255);
            Assert.False(multibyte.Name.EndsWith('\uFFFD'));
            Assert.Equal([1], await File.ReadAllBytesAsync(AttachmentFileStore.StoredFilePath(root, multibyte)));

            var data = new byte[] { 1, 2, 3 };
            var reference = await AttachmentFileStore.SaveFileVerbatimAsync(
                root, new SaveFileAttachment(data, "alias.bin"));
            var alias = AttachmentFileStore.StoredFilePath(root, reference);
            TestSupport.ClearReadOnly(alias);
            await File.WriteAllBytesAsync(alias, [9, 9, 9]);
            var conflict = await Assert.ThrowsAsync<AttachmentException>(
                () => AttachmentFileStore.SaveFileVerbatimAsync(root, new SaveFileAttachment(data, "alias.bin")));
            TestSupport.AssertAttachmentError(
                conflict,
                AttachmentErrorCodes.AttachmentCorrupt,
                "Stored attachment failed integrity verification.");

            File.Delete(alias);
            await File.WriteAllBytesAsync(alias, [9, 9, 9]);
            var dangling = await Assert.ThrowsAsync<AttachmentException>(
                () => AttachmentFileStore.SaveFileVerbatimAsync(root, new SaveFileAttachment(data, "alias.bin")));
            TestSupport.AssertAttachmentError(dangling, AttachmentErrorCodes.AttachmentCorrupt);

            var missing = await Assert.ThrowsAsync<AttachmentException>(
                () => AttachmentImageStore.PublishImmutableAliasAsync(
                    root,
                    Path.Join(root, "missing-object"),
                    Path.Join(root, "files", "ff", "missing", "alias.bin"),
                    new string('f', 64)));
            TestSupport.AssertAttachmentError(
                missing, AttachmentErrorCodes.AttachmentWriteFailed, "Unable to persist attachment.");
            Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Join(root, "tmp")));
        }
        finally
        {
            TestSupport.ForceDelete(temp);
        }
    }

    [Fact]
    public async Task SaveFileStreamVerbatim_StoresOrderedChunksAndCleansUpOnCancellationAndSourceFailure()
    {
        var root = NewRoot(out var temp);
        try
        {
            byte[] expected = [0, 1, 2, 250, 251, 252];
            var reference = await AttachmentFileStore.SaveFileStreamVerbatimAsync(
                root,
                new SaveFileStreamAttachment(
                    Chunks([0, 1], [2, 250], [251, 252]),
                    Name: "large.bin"));
            Assert.Equal(new AttachmentId($"sha256:{TestSupport.Sha256Hex(expected)}"), reference.AttachmentId);
            Assert.Equal("large.bin", reference.Name);
            Assert.Equal(expected.LongLength, reference.Bytes);
            Assert.Equal(expected, await File.ReadAllBytesAsync(AttachmentFileStore.StoredFilePath(root, reference)));

            using var cancelled = new CancellationTokenSource();
            var cancelRoot = Path.Join(temp, "cancel");
            var cancelledError = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                AttachmentFileStore.SaveFileStreamVerbatimAsync(
                    cancelRoot,
                    new SaveFileStreamAttachment(
                        CancelAfterFirst(cancelled),
                        cancelled.Token,
                        "cancelled.bin")));
            Assert.Equal(cancelled.Token, cancelledError.CancellationToken);
            Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Join(cancelRoot, "tmp")));
            Assert.False(Directory.Exists(Path.Join(cancelRoot, "file-objects")));
            Assert.False(Directory.Exists(Path.Join(cancelRoot, "files")));

            var failed = await Assert.ThrowsAsync<AttachmentException>(() =>
                AttachmentFileStore.SaveFileStreamVerbatimAsync(
                    root,
                    new SaveFileStreamAttachment(
                        FailingSource(),
                        Name: "failed.bin")));
            TestSupport.AssertAttachmentError(
                failed, AttachmentErrorCodes.AttachmentWriteFailed, "Unable to persist attachment.");
            Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Join(root, "tmp")));
        }
        finally
        {
            TestSupport.ForceDelete(temp);
        }
    }

    [Fact]
    public async Task ReadFileStreamVerbatim_ReturnsBoundedChunksEmptyAndMapsStorageFailures()
    {
        var root = NewRoot(out var temp);
        try
        {
            var data = new byte[(1 << 16) + 3];
            for (var index = 0; index < data.Length; index += 1)
            {
                data[index] = (byte)(index % 251);
            }

            var reference = await AttachmentFileStore.SaveFileVerbatimAsync(
                root, new SaveFileAttachment(data, "large.bin"));
            var chunks = await ReadAllChunksAsync(AttachmentFileStore.ReadFileStreamVerbatimAsync(root, reference));
            Assert.Equal(2, chunks.Count);
            Assert.Equal(1 << 16, chunks[0].Length);
            Assert.Equal(3, chunks[1].Length);
            var joined = chunks.SelectMany(chunk => chunk).ToArray();
            Assert.Equal(data, joined);

            var empty = await AttachmentFileStore.SaveFileVerbatimAsync(
                root, new SaveFileAttachment([], "empty.bin"));
            Assert.Empty(await ReadAllChunksAsync(AttachmentFileStore.ReadFileStreamVerbatimAsync(root, empty)));

            var missingRef = new FileAttachmentRef(
                new AttachmentId($"sha256:{new string('c', 64)}"), "missing.bin", 1);
            var invalid = await Assert.ThrowsAsync<AttachmentException>(
                () => ReadAllChunksAsync(
                    AttachmentFileStore.ReadFileStreamVerbatimAsync(root, missingRef with { Name = "../escape" })));
            TestSupport.AssertAttachmentError(
                invalid, AttachmentErrorCodes.InvalidAttachmentRef, "File attachment reference is invalid.");

            var missing = await Assert.ThrowsAsync<AttachmentException>(
                () => ReadAllChunksAsync(AttachmentFileStore.ReadFileStreamVerbatimAsync(root, missingRef)));
            TestSupport.AssertAttachmentError(
                missing, AttachmentErrorCodes.AttachmentNotFound, "File attachment object is missing.");

            var saved = await AttachmentFileStore.SaveFileVerbatimAsync(
                root, new SaveFileAttachment([1], "unreadable.bin"));
            var path = AttachmentFileStore.StoredFilePath(root, saved);
            TestSupport.ClearReadOnly(path);
            File.Delete(path);
            Directory.CreateDirectory(path);
            var unreadable = await Assert.ThrowsAsync<AttachmentException>(
                () => ReadAllChunksAsync(AttachmentFileStore.ReadFileStreamVerbatimAsync(root, saved)));
            TestSupport.AssertAttachmentError(
                unreadable, AttachmentErrorCodes.AttachmentReadFailed, "Unable to read file attachment.");
        }
        finally
        {
            TestSupport.ForceDelete(temp);
        }
    }

    [Fact]
    public async Task ReadFileStreamVerbatim_DetectsChangedBytesAndRecordedLengthAndPreservesCancellation()
    {
        var root = NewRoot(out var temp);
        try
        {
            var reference = await AttachmentFileStore.SaveFileVerbatimAsync(
                root, new SaveFileAttachment([1, 2, 3], "data.bin"));
            var path = AttachmentFileStore.StoredFilePath(root, reference);
            TestSupport.ClearReadOnly(path);
            await File.WriteAllBytesAsync(path, [3, 2, 1]);
            var changed = await Assert.ThrowsAsync<AttachmentException>(
                () => ReadAllChunksAsync(AttachmentFileStore.ReadFileStreamVerbatimAsync(root, reference)));
            TestSupport.AssertAttachmentError(
                changed,
                AttachmentErrorCodes.AttachmentCorrupt,
                "Stored file attachment failed integrity verification.");

            await File.WriteAllBytesAsync(path, [1, 2, 3]);
            var lengthMismatch = await Assert.ThrowsAsync<AttachmentException>(
                () => ReadAllChunksAsync(
                    AttachmentFileStore.ReadFileStreamVerbatimAsync(root, reference with { Bytes = 4 })));
            TestSupport.AssertAttachmentError(lengthMismatch, AttachmentErrorCodes.AttachmentCorrupt);

            var data = new byte[1 << 17];
            Array.Fill(data, (byte)7);
            var cancellable = await AttachmentFileStore.SaveFileVerbatimAsync(
                root, new SaveFileAttachment(data, "cancel.bin"));
            using var before = new CancellationTokenSource();
            before.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => ReadAllChunksAsync(
                    AttachmentFileStore.ReadFileStreamVerbatimAsync(root, cancellable, before.Token)));

            using var during = new CancellationTokenSource();
            await using var enumerator = AttachmentFileStore
                .ReadFileStreamVerbatimAsync(root, cancellable, during.Token)
                .GetAsyncEnumerator();
            Assert.True(await enumerator.MoveNextAsync());
            during.Cancel();
            var cancelled = await Assert.ThrowsAnyAsync<OperationCanceledException>(
                async () => await enumerator.MoveNextAsync());
            Assert.Equal(during.Token, cancelled.CancellationToken);
        }
        finally
        {
            TestSupport.ForceDelete(temp);
        }
    }

    [Fact]
    public void StoredFilePath_RejectsMalformedDigestAndUnsanitizedNames()
    {
        var good = new FileAttachmentRef(
            new AttachmentId($"sha256:{new string('a', 64)}"), "ok.txt", 1);
        Assert.EndsWith(Path.Join(new string('a', 64), "ok.txt"), AttachmentFileStore.StoredFilePath("/root", good));

        var malformed = new FileAttachmentRef(new AttachmentId("sha256:short"), "ok.txt", 1);
        var shortError = Assert.Throws<AttachmentException>(
            () => AttachmentFileStore.StoredFilePath("/root", malformed));
        TestSupport.AssertAttachmentError(
            shortError, AttachmentErrorCodes.InvalidAttachmentRef, "File attachment reference is invalid.");

        foreach (var name in new[] { "../escape.txt", "nested/name.txt", "a\0b.txt", "CON" })
        {
            var error = Assert.Throws<AttachmentException>(
                () => AttachmentFileStore.StoredFilePath("/root", good with { Name = name }));
            TestSupport.AssertAttachmentError(error, AttachmentErrorCodes.InvalidAttachmentRef);
        }

        var uppercase = good with { AttachmentId = new AttachmentId($"sha256:{new string('A', 64)}") };
        TestSupport.AssertAttachmentError(
            Assert.Throws<AttachmentException>(() => AttachmentFileStore.StoredFilePath("/root", uppercase)),
            AttachmentErrorCodes.InvalidAttachmentRef);
    }

    private static async IAsyncEnumerable<byte[]> Chunks(params byte[][] chunks)
    {
        foreach (var chunk in chunks)
        {
            yield return chunk;
        }

        await Task.CompletedTask;
    }

    private static async IAsyncEnumerable<byte[]> CancelAfterFirst(CancellationTokenSource cancellation)
    {
        yield return [1, 2];
        cancellation.Cancel();
        yield return [3, 4];
    }

    private static async IAsyncEnumerable<byte[]> FailingSource()
    {
        yield return [1, 2];
        throw new InvalidOperationException("source failed");
    }

    private static async Task<List<byte[]>> ReadAllChunksAsync(IAsyncEnumerable<byte[]> stream)
    {
        var chunks = new List<byte[]>();
        await foreach (var chunk in stream)
        {
            chunks.Add(chunk);
        }

        return chunks;
    }

    [Fact]
    public async Task SaveFileVerbatim_StoresExactReadOnlyBytesZeroByteAndDeduplicates()
    {
        var root = NewRoot(out var temp);
        try
        {
            byte[] data = [0, 1, 2, 250, 251, 252];
            var sha = TestSupport.Sha256Hex(data);
            var reference = await AttachmentFileStore.SaveFileVerbatimAsync(
                root, new SaveFileAttachment(data, "blob.bin"));
            Assert.Equal(
                new FileAttachmentRef(new AttachmentId($"sha256:{sha}"), "blob.bin", data.LongLength),
                reference);
            var path = AttachmentFileStore.StoredFilePath(root, reference);
            Assert.EndsWith(Path.Join(sha, "blob.bin"), path);
            Assert.Equal(data, await File.ReadAllBytesAsync(path));
            Assert.True(File.GetAttributes(path).HasFlag(FileAttributes.ReadOnly));

            var empty = await AttachmentFileStore.SaveFileVerbatimAsync(
                root, new SaveFileAttachment([], "empty.txt"));
            Assert.Equal(0, empty.Bytes);
            Assert.Empty(await File.ReadAllBytesAsync(AttachmentFileStore.StoredFilePath(root, empty)));

            byte[] shared = [7, 7, 7];
            var first = await AttachmentFileStore.SaveFileVerbatimAsync(root, new SaveFileAttachment(shared, "a.txt"));
            var again = await AttachmentFileStore.SaveFileVerbatimAsync(root, new SaveFileAttachment(shared, "a.txt"));
            var renamed = await AttachmentFileStore.SaveFileVerbatimAsync(root, new SaveFileAttachment(shared, "b.txt"));
            Assert.Equal(first, again);
            Assert.Equal(first.AttachmentId, renamed.AttachmentId);
            var digestDir = Path.Join(root, "files", TestSupport.Sha256Hex(shared)[..2], TestSupport.Sha256Hex(shared));
            var names = Directory.EnumerateFileSystemEntries(digestDir).Select(p => Path.GetFileName(p)!).Order().ToArray();
            Assert.Equal(["a.txt", "b.txt"], names);
            Assert.True(File.Exists(AttachmentFileStore.StoredFileObjectPath(root, TestSupport.Sha256Hex(shared))));
        }
        finally
        {
            TestSupport.ForceDelete(temp);
        }
    }
}
