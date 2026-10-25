namespace Dsh.Session.Persistence.Jsonl;

using Dsh.Cosmokit;
using Dsh.Session;
using Dsh.Session.Format;
using Dsh.Session.Json;

/// <summary>把一批已校验的会话事件耐久地写到一份**已物化**的日志上（上游 <c>index.ts</c> 的追加路径）。</summary>
/// <remarks>
/// <para>
/// <b>这一段只做"往已有的那一代追加"。</b> 物化的另一半（建目录、暂存、独占发布、反向编码检查）
/// 依赖目录发现，归装配面那一批；这一半是稳态里最常跑的一条路——每批事件一次。
/// </para>
/// <para>
/// <b>失败必须回滚，否则重试会写出重复序号。</b> 句柄的光标只在批次落定之后才前进，
/// 所以写了一半的文件 + 没动过的光标 = 下一次重试从同一个序号再写一遍，
/// 而磁盘上已经躺着那半个批次。上游的做法是：写之前记住文件大小，写/刷失败就按这个大小截回去。
/// 截回失败时把**两个**失败一起报出去（追加失败与回滚失败），否则用户只会看到
/// "有一条失败"，而真正危险的是"日志现在半新半旧"。
/// </para>
/// <para>
/// <b>每批一帧，头单独一帧。</b> 压缩模式下每批事件压成一个独立的帧：读路径靠帧边界
/// 决定"这批能不能整体信任"，把两批压进一帧会让撕裂的判定粒度变粗（一批坏=两批一起丢）。
/// 物化那次还要特别一点——头与正文**必须**分成两帧，否则读路径拿不到独立的头帧。
/// </para>
/// </remarks>
public sealed class JsonlAppendPath
{
    private readonly IJsonlGenerationFormatAdapter _format;
    private readonly IJsonlGenerationFileSystem _files;
    private readonly string _root;
    private readonly JsonlCompression _compression;

    /// <summary>建一条追加路径。</summary>
    /// <param name="format">当前格式的编码适配器。</param>
    /// <param name="files">文件系统缝。</param>
    /// <param name="root">会话根目录（已解析成绝对路径）。</param>
    /// <param name="compression">物理编码。</param>
    public JsonlAppendPath(
        IJsonlGenerationFormatAdapter format,
        IJsonlGenerationFileSystem files,
        string root,
        JsonlCompression compression)
    {
        _format = format;
        _files = files;
        _root = root;
        _compression = compression;
    }

    /// <summary>这份头对应的当前世代日志路径。</summary>
    /// <param name="meta">会话头。</param>
    /// <returns>物理路径。</returns>
    public string LogPathFor(SessionHeader meta) =>
        JsonlPaths.LogPath(_root, meta.Cwd, meta.Id.Value, _compression);

    /// <summary>把一条当前事件编码成一条 JSONL 记录（不带换行）。</summary>
    /// <param name="event">事件。</param>
    /// <returns>一条物理记录。</returns>
    /// <remarks>
    /// 两步：先把运行时事件桥成格式层事件（<see cref="SessionEventJson.Encode"/>），
    /// 再让格式目录编码成当前版本的 JSON。上游是一步强转，因为它的运行时类型**就是**格式类型；
    /// 本仓是两套声明，桥是唯一入口。
    /// </remarks>
    public string EventLine(SessionEvent @event)
    {
        ArgumentNullException.ThrowIfNull(@event);
        var encoded = _format.EncodeEvent(SessionEventJson.Encode(@event));
        return Render(encoded, $"session event at seq {@event.Seq}");
    }

    /// <summary>把一批事件编码成正文（每行一条记录，末尾**没有**多余换行）。</summary>
    /// <param name="events">事件。</param>
    /// <returns>正文。</returns>
    public string EventLines(IReadOnlyList<SessionEvent> events)
    {
        ArgumentNullException.ThrowIfNull(events);
        var lines = new string[events.Count];
        for (var index = 0; index < events.Count; index++)
        {
            lines[index] = EventLine(events[index]);
        }

        return string.Join('\n', lines);
    }

    /// <summary>编码一次物化：头一行（单独一帧）＋ 第一批正文（另一帧）。</summary>
    /// <param name="meta">会话头。</param>
    /// <param name="inheritedEventCount">fork 继承前缀的确切长度（只有 seeded 会话用得上）。</param>
    /// <param name="events">第一批事件，可以为空。</param>
    /// <returns>要落盘的字节。</returns>
    public byte[] EncodeMaterialization(
        SessionHeader meta,
        SessionLogOffset inheritedEventCount,
        IReadOnlyList<SessionEvent> events)
    {
        ArgumentNullException.ThrowIfNull(meta);
        ArgumentNullException.ThrowIfNull(events);

        var header = HeaderLine(meta, inheritedEventCount) + "\n";
        if (events.Count == 0)
        {
            // 空会话：只有头。压缩模式下仍然是一个**独立可解的头帧**。
            return _compression == JsonlCompression.None
                ? System.Text.Encoding.UTF8.GetBytes(header)
                : JsonlZstdCodec.CompressFrame(header);
        }

        var body = EventLines(events) + "\n";
        if (_compression == JsonlCompression.None)
        {
            return System.Text.Encoding.UTF8.GetBytes(header + body);
        }

        var headerFrame = JsonlZstdCodec.CompressFrame(header);
        var bodyFrame = JsonlZstdCodec.CompressFrame(body);
        var content = new byte[headerFrame.Length + bodyFrame.Length];
        headerFrame.CopyTo(content, 0);
        bodyFrame.CopyTo(content, headerFrame.Length);
        return content;
    }

    /// <summary>编码一批追加事件：压缩模式下**单独一帧**。</summary>
    /// <param name="events">事件。</param>
    /// <returns>要写的字节。</returns>
    public byte[] EncodeEventBatch(IReadOnlyList<SessionEvent> events)
    {
        var body = EventLines(events) + "\n";
        return _compression == JsonlCompression.Zstd
            ? JsonlZstdCodec.CompressFrame(body)
            : System.Text.Encoding.UTF8.GetBytes(body);
    }

    /// <summary>往已物化的日志追一批事件，并在失败时回滚到追加前的大小。</summary>
    /// <param name="meta">会话头。</param>
    /// <param name="events">已校验的连续批次。</param>
    /// <returns>落盘完成。</returns>
    /// <exception cref="AggregateException">追加失败**且**回滚也失败（两个都要报出来）。</exception>
    public async Task AppendLinesAsync(SessionHeader meta, IReadOnlyList<SessionEvent> events)
    {
        ArgumentNullException.ThrowIfNull(meta);
        ArgumentNullException.ThrowIfNull(events);

        var content = EncodeEventBatch(events);
        var path = LogPathFor(meta);
        var handle = await _files.OpenAsync(path, "a").ConfigureAwait(false);
        var closed = false;
        try
        {
            var before = await handle.SizeAsync().ConfigureAwait(false);
            try
            {
                await handle.WriteAsync(content).ConfigureAwait(false);
                await handle.SyncAsync().ConfigureAwait(false);
            }
            catch (Exception appendFailure)
            {
                try
                {
                    await CloseAppendHandleAsync(handle, () => closed, () => closed = true).ConfigureAwait(false);
                    await RollbackAppendAsync(path, before).ConfigureAwait(false);
                }
                catch (Exception rollbackFailure)
                {
                    throw new AggregateException(
                        $"failed to roll back append to \"{path}\"",
                        [appendFailure, rollbackFailure]);
                }

                throw;
            }
        }
        finally
        {
            await CloseAppendHandleAsync(handle, () => closed, () => closed = true).ConfigureAwait(false);
        }
    }

    /// <summary>把日志截到 <paramref name="offset"/> 字节并刷到底（丢掉崩溃尾巴）。</summary>
    /// <param name="meta">会话头。</param>
    /// <param name="offset">保留的字节数。</param>
    /// <returns>修复完成。</returns>
    /// <remarks>
    /// <b>截断之后必须再 <c>fsync</c> 一次。</b> 只截不刷的话，掉电之后那次截断本身可能丢，
    /// 于是"修好的"日志又带着撕裂的尾巴回来——而这次它不会再被修，因为读路径已经报过警了。
    /// </remarks>
    public async Task RepairAsync(SessionHeader meta, long offset)
    {
        ArgumentNullException.ThrowIfNull(meta);

        var path = LogPathFor(meta);
        var handle = await _files.OpenAsync(path, "r+").ConfigureAwait(false);
        try
        {
            await handle.TruncateAsync(offset).ConfigureAwait(false);
            await handle.SyncAsync().ConfigureAwait(false);
        }
        finally
        {
            await handle.CloseAsync().ConfigureAwait(false);
        }
    }

    /// <summary>当前头记录（不带换行）。</summary>
    /// <param name="meta">会话头。</param>
    /// <param name="inheritedEventCount">继承切点；非 seeded 会话不写它。</param>
    /// <returns>一行物理记录。</returns>
    public string HeaderLine(SessionHeader meta, SessionLogOffset inheritedEventCount)
    {
        var line = JsonlHeaderLine.ToHeaderLine(
            meta,
            meta.IsSeeded ? Optional<long>.Of(inheritedEventCount.Value) : default(Optional<long>));
        return Render(line, "session header");
    }

    private async Task RollbackAppendAsync(string path, long size)
    {
        var handle = await _files.OpenAsync(path, "r+").ConfigureAwait(false);
        try
        {
            await handle.TruncateAsync(size).ConfigureAwait(false);
            await handle.SyncAsync().ConfigureAwait(false);
        }
        finally
        {
            await handle.CloseAsync().ConfigureAwait(false);
        }
    }

    private static async Task CloseAppendHandleAsync(
        IJsonlGenerationFileHandle handle,
        Func<bool> isClosed,
        Action markClosed)
    {
        if (isClosed())
        {
            return;
        }

        markClosed();
        await handle.CloseAsync().ConfigureAwait(false);
    }

    private static string Render(SessionJsonValue value, string subject) =>
        value is null
            ? throw new SessionFormatException($"{subject} is not lossless JSON")
            : SessionJsonText.Render(value);
}
