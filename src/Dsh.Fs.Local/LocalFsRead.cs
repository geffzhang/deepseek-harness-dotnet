namespace Dsh.Fs.Local;

using Dsh.Fs;

using System.Text;

/// <summary>
/// 本地文件系统的**读取**原语（上游 <c>packages/fs/fs-local/src/fsio.ts</c> 的
/// <c>readWholeText</c>／<c>streamWholeText</c>／<c>readTextForDiff</c>；
/// 判据 <c>tests/fsio.spec.ts</c> 的 <c>readWholeText</c> 6 条、<c>streamWholeText</c> 6 条、
/// <c>readTextForDiff</c> 可落的部分 4 条）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 本片边界：</b> <c>readTextForDiff</c> 上游共 10 条，其中 **6 条要用
/// <c>vi.doMock('node:fs/promises')</c> 注入故障**（描述符 stat 之后文件被缩短／增长、
/// 打开后不再是普通文件、非 errno 故障、逐块读的取消观察）。本仓没有该注入手段的等价物
/// ⇒ 那 6 条留后、本片**不声明它们的后果**。剩下 <c>listDirectory</c>（8）／
/// <c>readForEdit</c>（4）／<c>writeFileAtomic</c>（17）也留后。
/// </para>
/// <para>
/// <b>⚠️ 判重：</b> 全仓 <c>ReadWholeText</c>／<c>StreamWholeText</c>／<c>ReadTextForDiff</c>
/// 零引用（按功能也查过 <c>FS_NOT_TEXT</c>／<c>FS_NOT_REGULAR_FILE</c>，无同族）。
/// </para>
/// <para>
/// <b>⚠️ 四条核心语义（判据直接钉的）：</b>
/// </para>
/// <list type="number">
/// <item>
/// <b>读之前先 stat，且必须是普通文件。</b> 缺失报 <c>FS_NOT_FOUND</c>、目录报
/// <c>FS_NOT_REGULAR_FILE</c>——**两者是不同的码**，因为调用方对它们的处置不同
/// （前者可能是竞态、后者是明确的用错）。
/// </item>
/// <item>
/// <b>二进制检测只看前 8192 字节里的 NUL。</b> 上游 <c>BINARY_SAMPLE_BYTES = 8192</c>；
/// 全文件扫描会把大文件的成本翻倍，而「前 8K 里就有 NUL」已经足够判定。
/// </item>
/// <item>
/// <b>UTF-8 用 fatal 解码。</b> 非法字节序列报 <c>FS_NOT_TEXT</c>，**不是替换成 U+FFFD**——
/// 静默替换会让下游把「读坏了」当成「文件本来就这样」。
/// </item>
/// <item>
/// <b><c>readTextForDiff</c> 的失败一律降级成 <c>null</c>，只有取消例外。</b>
/// 上游注释写明理由：它读的是**展示用的 diff 基线**，「一次已经提交的写入不该因为
/// 这个前置读取失败而失败」。但取消是调用方的明确意图，必须照抛。
/// </item>
/// </list>
/// </remarks>
public static class LocalFsRead
{
    /// <summary>二进制采样的字节数（上游 <c>BINARY_SAMPLE_BYTES</c>）。</summary>
    private const int BinarySampleBytes = 8192;

    /// <summary>读 diff 基线时的块大小（上游 <c>DIFF_BASIS_READ_CHUNK_BYTES</c>）。</summary>
    private const int DiffBasisChunkBytes = 64 * 1024;

    /// <summary>
    /// 把整个普通 UTF-8 文本文件读成单个解码字符串；拒非普通文件、非法 UTF-8、NUL 二进制样本
    /// （上游 <c>readWholeText</c>）。
    /// </summary>
    /// <param name="target">要读的已解析文件。</param>
    /// <param name="signal">中止读取（<c>FS_ABORTED</c>）。</param>
    /// <returns>完整解码文本，**逐字节**（不做行尾规范化）。</returns>
    /// <exception cref="FsError">
    /// 取消（<c>FS_ABORTED</c>）／缺失（<c>FS_NOT_FOUND</c>）／
    /// 非普通文件（<c>FS_NOT_REGULAR_FILE</c>）／二进制或非法 UTF-8（<c>FS_NOT_TEXT</c>）。
    /// </exception>
    public static async Task<string> ReadWholeTextAsync(
        LocalTarget target,
        CancellationToken signal = default)
    {
        ArgumentNullException.ThrowIfNull(target);

        _ = StatRegularFile(target, signal);
        var raw = await ReadAllBytesAsync(target.TargetKey.Value, signal).ConfigureAwait(false);
        signal.ThrowIfCancellationRequested();

        if (ContainsNul(raw, BinarySampleBytes))
        {
            throw new FsError($"cannot read \"{target.DisplayPath}\": binary file", "FS_NOT_TEXT");
        }

        return DecodeUtf8(raw, target.DisplayPath);
    }

    /// <summary>
    /// 把整个普通 UTF-8 文本文件按解码后的文本块流式读出（上游 <c>streamWholeText</c>）。
    /// </summary>
    /// <param name="target">要流的已解析文件。</param>
    /// <param name="signal">中止流，**包括块与块之间**（<c>FS_ABORTED</c>）。</param>
    /// <returns>按文件顺序的解码文本块；**块边界没有语义**。</returns>
    /// <remarks>
    /// <b>语义与 <see cref="ReadWholeTextAsync"/> 相同</b>（普通文件检查、NUL 采样、
    /// 跨块 UTF-8），但不把整个文件读进内存。跨块的半个多字节序列由增量解码器接续。
    /// </remarks>
    public static async IAsyncEnumerable<string> StreamWholeTextAsync(
        LocalTarget target,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken signal = default)
    {
        ArgumentNullException.ThrowIfNull(target);

        _ = StatRegularFile(target, signal);

        var decoder = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
        var sampled = 0;
        var buffer = new byte[64 * 1024];
        var carry = new byte[0];

        await using var stream = new FileStream(
            target.TargetKey.Value,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite,
            bufferSize: 1,
            useAsync: true);

        while (true)
        {
            signal.ThrowIfCancellationRequested();

            var read = await stream.ReadAsync(buffer, signal).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            var chunk = buffer.AsSpan(0, read).ToArray();

            // 扫二进制样本（只扫前 8192 字节）。
            if (sampled < BinarySampleBytes)
            {
                var scanLength = Math.Min(chunk.Length, BinarySampleBytes - sampled);
                if (chunk.AsSpan(0, scanLength).IndexOf((byte)0) >= 0)
                {
                    throw new FsError($"cannot read \"{target.DisplayPath}\": binary file", "FS_NOT_TEXT");
                }

                sampled += scanLength;
            }

            // 跨块拼接：上一块遗留的半个序列要并到这一块前面。
            var combined = carry.Length == 0 ? chunk : [.. carry, .. chunk];

            // 找到最后一个完整 UTF-8 序列的边界，把尾巴留给下一块。
            var usable = LastCompleteSequenceEnd(combined);
            var decodable = combined.AsSpan(0, usable);
            carry = combined.AsSpan(usable).ToArray();

            if (usable == 0)
            {
                continue;
            }

            string text;
            try
            {
                text = decoder.GetString(decodable);
            }
            catch (DecoderFallbackException)
            {
                throw new FsError($"cannot read \"{target.DisplayPath}\": invalid UTF-8 text", "FS_NOT_TEXT");
            }

            yield return text;
        }

        // 收尾：残留的半个序列就是非法 UTF-8。
        if (carry.Length > 0)
        {
            throw new FsError($"cannot read \"{target.DisplayPath}\": invalid UTF-8 text", "FS_NOT_TEXT");
        }
    }

    /// <summary>
    /// 读一次**展示用的 diff 基线**：只有整份内容严格低于上限、且是合法 UTF-8 文本时
    /// 才返回规范化后的文本，否则一律 <see langword="null"/>（上游 <c>readTextForDiff</c>）。
    /// </summary>
    /// <param name="absolutePath">要读的绝对路径。</param>
    /// <param name="maxBytes">**闭区间下界之上的严格上限**（上游是 <c>info.size &gt;= maxBytes</c> 即拒）。</param>
    /// <param name="signal">取消信号（**取消会照抛，不降级成 null**）。</param>
    /// <returns>LF 规范化后的文本，或 <see langword="null"/>。</returns>
    /// <remarks>
    /// <b>⚠️ 「严格低于」是容易写错的一点。</b> 上游用的是 <c>size &gt;= maxBytes</c> ⇒
    /// 恰好等于上限也要拒。判据里 <c>readTextForDiff(file, 4)</c> 对 <c>"a\r\nb"</c>（4 字节）
    /// 期望 <c>null</c>，而 <c>5</c> 期望 <c>"a\nb"</c>。
    /// </remarks>
    public static string? ReadTextForDiff(string absolutePath, int maxBytes, CancellationToken signal = default)
    {
        ArgumentNullException.ThrowIfNull(absolutePath);

        signal.ThrowIfCancellationRequested();

        try
        {
            var info = new FileInfo(absolutePath);
            if (!info.Exists)
            {
                // 「打开前就没了」是一类竞态，按降级处理（判据 :461 钉的就是这条）。
                return null;
            }

            // 上游读的是**描述符 stat 得到的 size**，不是调用方之前看到的路径大小。
            // 这里同样以「现在这一刻的大小」为准。
            if (info.Length >= maxBytes)
            {
                return null;
            }

            var limit = (int)info.Length + 1; // 多一个字节用于探测「stat 之后又长了」
            var buffer = new byte[limit];
            var total = 0;

            using (var stream = new FileStream(
                absolutePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, bufferSize: 1))
            {
                while (total < buffer.Length)
                {
                    signal.ThrowIfCancellationRequested();

                    var want = Math.Min(buffer.Length - total, DiffBasisChunkBytes);
                    var read = stream.Read(buffer, total, want);
                    if (read == 0)
                    {
                        break;
                    }

                    total += read;
                }
            }

            signal.ThrowIfCancellationRequested();

            // 读到的字节数与 stat 时不一致（被缩短或增长）⇒ 基线不可信。
            if (total != info.Length)
            {
                return null;
            }

            var basis = buffer.AsSpan(0, total);
            if (basis.IndexOf((byte)0) >= 0)
            {
                return null;
            }

            string decoded;
            try
            {
                decoded = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(basis);
            }
            catch (DecoderFallbackException)
            {
                return null;
            }

            return LiteralEdit.NormalizeLineEndings(decoded);
        }
        catch (FsError)
        {
            // 取消是调用方的明确意图，照抛。
            throw;
        }
        catch (IOException)
        {
            // 描述符阶段的 errno（被删、不可读、读坏了）只损失这个可选基线。
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>stat 一个目标，要求它是普通文件（上游 <c>statRegularFile</c>）。</summary>
    /// <param name="target">目标。</param>
    /// <param name="signal">取消信号。</param>
    /// <returns>stat 结果。</returns>
    private static FileInfo StatRegularFile(LocalTarget target, CancellationToken signal)
    {
        signal.ThrowIfCancellationRequested();

        var info = new FileInfo(target.TargetKey.Value);

        if (Directory.Exists(target.TargetKey.Value))
        {
            throw new FsError(
                $"cannot read \"{target.DisplayPath}\": not a regular file",
                "FS_NOT_REGULAR_FILE");
        }

        if (!info.Exists)
        {
            throw new FsError($"cannot read \"{target.DisplayPath}\": not found", "FS_NOT_FOUND");
        }

        return info;
    }

    /// <summary>读一个文件的全部字节，支持取消。</summary>
    /// <param name="absolutePath">绝对路径。</param>
    /// <param name="signal">取消信号。</param>
    /// <returns>全部字节。</returns>
    private static async Task<byte[]> ReadAllBytesAsync(string absolutePath, CancellationToken signal)
    {
        await using var stream = new FileStream(
            absolutePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, bufferSize: 1, useAsync: true);

        using var accumulator = new MemoryStream();
        var buffer = new byte[64 * 1024];
        while (true)
        {
            signal.ThrowIfCancellationRequested();

            var read = await stream.ReadAsync(buffer, signal).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            accumulator.Write(buffer, 0, read);
        }

        return accumulator.ToArray();
    }

    /// <summary>判断一段字节的前 <paramref name="limit"/> 字节里有没有 NUL。</summary>
    /// <param name="raw">字节。</param>
    /// <param name="limit">采样上限。</param>
    /// <returns>有 NUL 为 <see langword="true"/>。</returns>
    private static bool ContainsNul(byte[] raw, int limit) =>
        raw.AsSpan(0, Math.Min(raw.Length, limit)).IndexOf((byte)0) >= 0;

    /// <summary>按 fatal 语义解码 UTF-8（上游 <c>decodeUtf8</c>）。</summary>
    /// <param name="raw">字节。</param>
    /// <param name="displayPath">错误消息里的路径。</param>
    /// <returns>解码后的文本。</returns>
    private static string DecodeUtf8(byte[] raw, string displayPath)
    {
        try
        {
            return new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(raw);
        }
        catch (DecoderFallbackException)
        {
            throw new FsError($"cannot read \"{displayPath}\": invalid UTF-8 text", "FS_NOT_TEXT");
        }
    }

    /// <summary>
    /// 找出一段字节里**最后一个完整 UTF-8 序列**的结束位置。
    /// </summary>
    /// <param name="bytes">字节。</param>
    /// <returns>可安全解码的长度；末尾若是半个序列则返回它之前的位置。</returns>
    /// <remarks>
    /// <b>⚠️ 这是跨块解码的关键。</b> 一个多字节字符可能被块边界切开；直接解码会报
    /// <c>FS_NOT_TEXT</c>，而那个文件其实是好的。所以要把尾巴留到下一块拼起来。
    /// </remarks>
    private static int LastCompleteSequenceEnd(ReadOnlySpan<byte> bytes)
    {
        // 从末尾往回最多看 3 个字节（UTF-8 最长 4 字节，允许缺 3 个）。
        var limit = Math.Min(3, bytes.Length);
        for (var back = 1; back <= limit; back++)
        {
            var index = bytes.Length - back;
            var value = bytes[index];

            if ((value & 0b1000_0000) == 0)
            {
                // ASCII：这是一个完整字符的开头，后面没有待续的续字节。
                return bytes.Length;
            }

            if ((value & 0b1100_0000) == 0b1100_0000)
            {
                // 多字节序列的首字节：算出它需要几个续字节。
                var needed = (value & 0b1111_1000) == 0b1111_0000 ? 3
                    : (value & 0b1111_0000) == 0b1110_0000 ? 2
                    : 1;

                return back - 1 >= needed ? bytes.Length : index;
            }
        }

        return bytes.Length;
    }
}
