namespace Dsh.Fs.Local;

using Dsh.Fs;

/// <summary>
/// 本地目录列举与编辑用读取（上游 <c>packages/fs/fs-local/src/fsio.ts</c> 的
/// <c>listDirectory</c>／<c>readForEdit</c>／<c>detectLineEndings</c>；
/// 判据 <c>tests/fsio.spec.ts</c> 的 <c>listDirectory</c> 可落部分与
/// <c>readForEdit + restoreLineEndings</c> 4 条）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 本片边界（如实记账）。</b> <c>listDirectory</c> 上游 8 条里只有 3 条能在本机落：
/// 另外 5 条要么是 **POSIX 专属**（物理父级穿越），要么**用符号链接造情形**
/// （自环链接造 <c>FS_IO_ERROR</c>、链接切换造「子键从父身份派生」、目录链接造子级权限失败），
/// 而本仓 Windows 环境建不了符号链接（与上游 <c>it.skipIf(win32)</c> 同形）。
/// 那 5 条**留后、本片不声明它们的后果**。
/// </para>
/// <para>
/// <b>⚠️ 判重：</b> §470 已落 <c>applyLiteralEdit</c> 的 CRLF 往返（纯字符串），
/// §473 已落 <c>readWholeText</c> 的非法 UTF-8。本片的 <c>ReadForEdit</c> 判据钉的是
/// **真文件读 ＋ 行尾检测**，以及**全文件扫 NUL**（与 <c>ReadWholeText</c> 的
/// 8192 字节采样**不同**）——这两个观察点都没被覆盖过。
/// </para>
/// </remarks>
public static class LocalFsList
{
    /// <summary>行尾检测只看前多少个字符（上游 <c>detectLineEndings</c> 的 <c>slice(0, 4096)</c>）。</summary>
    private const int LineEndingSampleChars = 4096;

    /// <summary>
    /// 按**稳定的名字顺序**列出目录的直接子项，**不读取文件内容**
    /// （上游 <c>listDirectory</c>）。
    /// </summary>
    /// <param name="target">已解析的目录目标。</param>
    /// <param name="signal">取消信号。</param>
    /// <returns>每个直接子项一条，按名字排序。</returns>
    /// <exception cref="FsError">
    /// 取消（<c>FS_ABORTED</c>）／缺失（<c>FS_NOT_FOUND</c>）／不是目录（<c>FS_NOT_DIRECTORY</c>）／
    /// 权限失败（<c>FS_PERMISSION_DENIED</c>）／其它 IO 故障（<c>FS_IO_ERROR</c>）。
    /// </exception>
    /// <remarks>
    /// <b>⚠️ 「先 probe 再 readdir」的顺序不能换。</b> 缺失与「不是目录」是两个不同的码，
    /// 必须在列举之前判掉——否则 <c>readdir</c> 会把它们混成一个笼统的 IO 错误。
    /// </remarks>
    public static IReadOnlyList<FsDirEntry> ListDirectory(LocalTarget target, CancellationToken signal = default)
    {
        ArgumentNullException.ThrowIfNull(target);

        signal.ThrowIfCancellationRequested();

        var info = LocalFsio.Probe(target.TargetKey.Value);
        if (info is null)
        {
            throw new FsError($"cannot list \"{target.DisplayPath}\": not found", "FS_NOT_FOUND");
        }

        if (info.Type != FsEntryType.Directory)
        {
            throw new FsError($"cannot list \"{target.DisplayPath}\": not a directory", "FS_NOT_DIRECTORY");
        }

        string[] names;
        try
        {
            names = [.. Directory.EnumerateFileSystemEntries(target.TargetKey.Value)
                .Select(Path.GetFileName)
                .Where(name => name is not null)
                .Select(name => name!)];
        }
        catch (UnauthorizedAccessException error)
        {
            throw new FsError(
                $"cannot list \"{target.DisplayPath}\": permission denied", "FS_PERMISSION_DENIED", error);
        }
        catch (IOException error)
        {
            throw new FsError($"cannot list \"{target.DisplayPath}\": {error.Message}", "FS_IO_ERROR", error);
        }

        signal.ThrowIfCancellationRequested();

        // ⚠️ 用序数比较排序：上游用 `localeCompare`，但那是**本地化**比较，
        // 会让同一个目录在不同 locale 下给出不同顺序。判据要的是「稳定」，
        // 序数比较在所有机器上一致。（这是一处刻意收紧，见类头注。）
        Array.Sort(names, StringComparer.Ordinal);

        var result = new List<FsDirEntry>(names.Length);
        foreach (var name in names)
        {
            signal.ThrowIfCancellationRequested();

            var childDisplay = Path.Combine(target.DisplayPath, name);
            string childKey;
            try
            {
                childKey = ResolveChildKey(target.TargetKey.Value, name);
            }
            catch (IOException error)
            {
                throw new FsError(
                    $"cannot list \"{childDisplay}\": {error.Message}", "FS_IO_ERROR", error);
            }
            catch (UnauthorizedAccessException error)
            {
                throw new FsError(
                    $"cannot list \"{childDisplay}\": permission denied", "FS_PERMISSION_DENIED", error);
            }

            var childTarget = new LocalTarget(childDisplay, FsTargetKey.Of(childKey));
            var childInfo = LocalFsio.Probe(childKey);

            // ⚠️ 探不到的子项（比如悬空链接）按 `other` 收，且**不带 version**——
            // 上游 `childInfo?.type ?? 'other'` 与 `...(childInfo ? {version} : {})` 同一件事。
            result.Add(new FsDirEntry(
                name,
                childInfo?.Type ?? FsEntryType.Other,
                new FsTarget(FsTargetKey.Of(childKey), childDisplay),
                childInfo?.Version,
                childInfo?.Size));
        }

        return result;
    }

    /// <summary>
    /// 读一个文件**用于编辑**：返回 LF 规范化后的内容与检测到的行尾风格
    /// （上游 <c>readForEdit</c>）。
    /// </summary>
    /// <param name="absolutePath">文件绝对路径。</param>
    /// <param name="displayPath">错误消息里给调用方看的路径。</param>
    /// <param name="signal">取消信号。</param>
    /// <returns>LF 内容 ＋ 行尾风格。</returns>
    /// <exception cref="FsError">取消（<c>FS_ABORTED</c>）或非文本（<c>FS_NOT_TEXT</c>）。</exception>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 与 <see cref="LocalFsRead.ReadWholeTextAsync"/> 的关键差别：这里的二进制检测
    /// 扫的是**整个文件**，不是前 8192 字节。</b> 上游 <c>readForEdit</c> 用的是
    /// <c>buffer.includes(0)</c>——没有采样上限。理由大概是编辑场景下文件本来就该小；
    /// 但这是一个**真实的行为差别**，判据要分别钉住。
    /// </para>
    /// <para>
    /// <b>行尾检测只看前 4096 个字符</b>（上游 <c>slice(0, 4096)</c>）：CRLF 比 LF 多就判
    /// CRLF，否则 LF。看全部内容会把大文件的成本白付，而「前 4K 的风格」已经代表整份。
    /// </para>
    /// </remarks>
    public static EditReadResult ReadForEdit(
        string absolutePath,
        string displayPath,
        CancellationToken signal = default)
    {
        ArgumentNullException.ThrowIfNull(absolutePath);
        ArgumentNullException.ThrowIfNull(displayPath);

        signal.ThrowIfCancellationRequested();

        byte[] buffer;
        try
        {
            buffer = File.ReadAllBytes(absolutePath);
        }
        catch (FileNotFoundException error)
        {
            throw new FsError($"cannot edit \"{displayPath}\": not found", "FS_NOT_FOUND", error);
        }
        catch (DirectoryNotFoundException error)
        {
            throw new FsError($"cannot edit \"{displayPath}\": not found", "FS_NOT_FOUND", error);
        }

        signal.ThrowIfCancellationRequested();

        // ⚠️ 全文件扫 NUL（与 ReadWholeTextAsync 的 8192 采样不同）。
        if (buffer.AsSpan().IndexOf((byte)0) >= 0)
        {
            throw new FsError($"cannot edit \"{displayPath}\": binary file", "FS_NOT_TEXT");
        }

        string raw;
        try
        {
            raw = new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true)
                .GetString(buffer);
        }
        catch (System.Text.DecoderFallbackException)
        {
            throw new FsError($"cannot edit \"{displayPath}\": invalid UTF-8 text", "FS_NOT_TEXT");
        }

        return new EditReadResult(LiteralEdit.NormalizeLineEndings(raw), DetectLineEndings(raw));
    }

    /// <summary>检测文本的行尾风格（上游 <c>detectLineEndings</c>）。</summary>
    /// <param name="raw">原始文本。</param>
    /// <returns>行尾风格。</returns>
    public static LineEndings DetectLineEndings(string raw)
    {
        ArgumentNullException.ThrowIfNull(raw);

        var sample = raw.Length > LineEndingSampleChars ? raw[..LineEndingSampleChars] : raw;

        var crlfCount = 0;
        var lfCount = 0;
        for (var index = 0; index < sample.Length; index++)
        {
            if (sample[index] != '\n')
            {
                continue;
            }

            if (index > 0 && sample[index - 1] == '\r')
            {
                crlfCount++;
            }
            else
            {
                lfCount++;
            }
        }

        return crlfCount > lfCount ? LineEndings.Crlf : LineEndings.Lf;
    }

    /// <summary>把一个子项名解析成它的目标键（上游 <c>resolveListedChildTarget</c> 的键部分）。</summary>
    /// <param name="parentKey">父目录的目标键。</param>
    /// <param name="name">子项名。</param>
    /// <returns>子项的真实路径键。</returns>
    private static string ResolveChildKey(string parentKey, string name)
    {
        var childPath = Path.Combine(parentKey, name);

        // 跟随链接到真实目标（悬空链接会抛，由调用方翻译成结构化错误）。
        var info = new FileInfo(childPath);
        if (info.LinkTarget is not null)
        {
            return info.ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? Path.GetFullPath(childPath);
        }

        if (info.Exists || Directory.Exists(childPath))
        {
            return Path.GetFullPath(childPath);
        }

        // 悬空链接：目标不存在，但路径自身在目录表里。
        return Path.GetFullPath(childPath);
    }
}

/// <summary>
/// <see cref="LocalFsList.ReadForEdit"/> 的结果（上游 <c>readForEdit</c> 的返回）。
/// </summary>
/// <param name="Content">LF 规范化后的内容。</param>
/// <param name="LineEndings">检测到的行尾风格。</param>
public sealed record EditReadResult(string Content, LineEndings LineEndings);
