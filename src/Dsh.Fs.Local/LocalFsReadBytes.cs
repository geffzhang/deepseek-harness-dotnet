namespace Dsh.Fs.Local;

/// <summary>
/// 原始字节读取（上游 <c>fsio.ts</c> 的 <c>readWholeBytes</c> 与 <c>readByteWindow</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>这两个函数是 §664 补的。</b> §470–§474 那一版只落了文本侧（<c>readWholeText</c>／
/// <c>streamWholeText</c>／<c>readTextForDiff</c>），字节侧一直缺——因为当时还没有消费者。
/// `LocalFileSystem` 的 <c>readBytes</c>／<c>readByteRange</c> 正是那两个消费者。
/// </para>
/// <para>
/// <b>两者的界不同，这是要点。</b> <c>readWholeBytes</c> 的界是**整个文件**（超了就
/// <c>FS_TOO_LARGE</c>，绝不截断）；<c>readByteWindow</c> 的界是**窗口**（文件更大也不管，
/// 至多传 <c>length</c> 字节）。把窗口实现成"先读全文件再切片"，在大文件上就变成
/// "一次窗口读把整个文件读进内存"——而调用方以为自己加了个小界。
/// </para>
/// </remarks>
public static class LocalFsReadBytes
{
    /// <summary>
    /// 把整个普通文件读成原始字节，不解码、不做二进制拒绝（上游 <c>readWholeBytes</c>）。
    /// </summary>
    /// <param name="target">要读的已解析文件。</param>
    /// <param name="signal">中止读取（<c>FS_ABORTED</c>）。</param>
    /// <param name="maxBytes">完整内容的**闭区间**字节上限。</param>
    /// <returns>完整原始内容，长度不超过 <paramref name="maxBytes"/>。</returns>
    /// <exception cref="FsError">
    /// 取消（<c>FS_ABORTED</c>）／缺失（<c>FS_NOT_FOUND</c>）／非普通文件（<c>FS_NOT_REGULAR_FILE</c>）／
    /// 超出上限（<c>FS_TOO_LARGE</c>，**不是**截断）。
    /// </exception>
    /// <remarks>
    /// <b>先按 stat 的尺寸判一次，再按实际读到的字节数判一次。</b> 只判前者会漏掉
    /// "stat 之后文件被外部追加"；只判后者要在读完之后才知道，那时内存已经吃掉了。
    /// 两道都留：前一道省一次无用的分配，后一道保证上限是真的。
    /// </remarks>
    public static async Task<byte[]> ReadWholeBytesAsync(
        LocalTarget target,
        CancellationToken signal,
        long maxBytes)
    {
        ArgumentNullException.ThrowIfNull(target);

        var info = LocalFsio.Probe(target.TargetKey.Value)
            ?? throw new FsError($"cannot read \"{target.DisplayPath}\": not found", "FS_NOT_FOUND");
        if (info.Type != FsEntryType.File)
        {
            throw new FsError($"cannot read \"{target.DisplayPath}\": not a regular file", "FS_NOT_REGULAR_FILE");
        }

        signal.ThrowIfCancellationRequested();
        if (info.Size > maxBytes)
        {
            throw new FsError(
                $"cannot read \"{target.DisplayPath}\": {info.Size} bytes exceeds the {maxBytes}-byte limit",
                "FS_TOO_LARGE");
        }

        var bytes = await File.ReadAllBytesAsync(target.TargetKey.Value, signal).ConfigureAwait(false);
        signal.ThrowIfCancellationRequested();

        return bytes.LongLength > maxBytes
            ? throw new FsError(
                $"cannot read \"{target.DisplayPath}\": content exceeds the {maxBytes}-byte limit",
                "FS_TOO_LARGE")
            : bytes;
    }

    /// <summary>
    /// 读普通文件 <c>[offset, offset + length)</c> 的字节窗口（上游 <c>readByteWindow</c>）。
    /// </summary>
    /// <param name="target">要读的已解析文件。</param>
    /// <param name="offset">从 0 起的第一个字节；非负。</param>
    /// <param name="length">最多取多少字节；非负。</param>
    /// <param name="signal">中止读取（<c>FS_ABORTED</c>）。</param>
    /// <returns>
    /// 窗口内的字节；文件在窗口内结束则更短，偏移落在末尾或之后则**为空**。
    /// </returns>
    /// <exception cref="FsError">
    /// 取消（<c>FS_ABORTED</c>）／缺失（<c>FS_NOT_FOUND</c>）／非普通文件（<c>FS_NOT_REGULAR_FILE</c>）。
    /// </exception>
    /// <remarks>
    /// <b>偏移超过文件末尾是"空窗口"，不是错误。</b> 调用方在读尾巴时天然会越界一次
    /// （不知道文件多长），把它当失败会让每次"读到尾"都变成一次异常。
    /// </remarks>
    public static async Task<byte[]> ReadByteWindowAsync(
        LocalTarget target,
        long offset,
        long length,
        CancellationToken signal)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        ArgumentOutOfRangeException.ThrowIfNegative(length);

        var info = LocalFsio.Probe(target.TargetKey.Value)
            ?? throw new FsError($"cannot read \"{target.DisplayPath}\": not found", "FS_NOT_FOUND");
        if (info.Type != FsEntryType.File)
        {
            throw new FsError($"cannot read \"{target.DisplayPath}\": not a regular file", "FS_NOT_REGULAR_FILE");
        }

        signal.ThrowIfCancellationRequested();
        if (length == 0 || offset >= info.Size)
        {
            return [];
        }

        // ⚠️ 只 buffered 窗口那一截：先 Seek 再读 length，绝不 ReadAllBytes 再切。
        await using var stream = new FileStream(
            target.TargetKey.Value,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite,
            bufferSize: 1,
            useAsync: true);

        _ = stream.Seek(offset, SeekOrigin.Begin);
        var wanted = (int)Math.Min(length, info.Size - offset);
        var buffer = new byte[wanted];
        var read = 0;
        while (read < wanted)
        {
            var got = await stream.ReadAsync(buffer.AsMemory(read, wanted - read), signal)
                .ConfigureAwait(false);
            if (got == 0)
            {
                break;
            }

            read += got;
        }

        signal.ThrowIfCancellationRequested();
        return read == wanted ? buffer : buffer[..read];
    }
}
