namespace Dsh.Session.Persistence.Jsonl;

using System.Security.Cryptography;
using Dsh.Session;
using Dsh.Session.Persistence;

/// <summary>把一个会话的第一份字节原子地发布到磁盘上（上游 <c>index.ts</c> 的物化路径）。</summary>
/// <remarks>
/// <para>
/// <b>物化的顺序就是契约：</b>建根 → 建项目目录 → 建会话目录 → 拒绝"已经有一代了" →
/// 写暂存文件并 <c>fsync</c> → 独占改名 → 刷目录 → 删暂存名。
/// 每一步都不是可有可无的装饰：
/// </para>
/// <list type="bullet">
/// <item>拒绝"已有一代"必须在写之前：写在之后再发现，磁盘上就多了一份没人认领的半成品。</item>
/// <item><c>fsync</c> 必须在改名之前：否则改名成功而字节还在页缓存里，掉电之后目录项指向空洞。</item>
/// <item>改名必须**独占**（目标存在就失败）：<c>rename</c> 会静默覆盖，两个进程同时物化同一个
/// id 时，后到的会把先到的写好的日志盖掉，而两边都以为自己成功了。</item>
/// <item>删暂存名必须在改名与刷目录之后，而且**失败不许上抛**：日志已经发布且耐久，
/// 删一个冗余名字失败不该让整次追加报错。</item>
/// </list>
/// <para>
/// <b>目录 <c>fsync</c> 在本仓是空实现</b>（<c>C160</c>）。POSIX 上"改名已生效但目录项没落盘"
/// 的窗口里掉电可能丢掉刚发布的那个名字；Windows 那条路走的是逐段耐久发布
/// （<see cref="JsonlDurableNamespace"/>）。判定不变，变的是持久性保证的强度。
/// </para>
/// </remarks>
public sealed class JsonlMaterializer
{
    private const int StagingMode = 0x180; // 0600：暂存文件只给属主读写

    private readonly JsonlAppendPath _append;
    private readonly JsonlDiscovery _discovery;
    private readonly IJsonlGenerationFileSystem _files;
    private readonly string _root;
    private readonly JsonlCompression _compression;

    /// <summary>建一个物化器。</summary>
    /// <param name="append">编码与路径的真源。</param>
    /// <param name="discovery">发现器（用于"已有一代了吗"与反向编码拒绝）。</param>
    /// <param name="files">文件系统缝。</param>
    /// <param name="root">会话根目录（已解析成绝对路径）。</param>
    /// <param name="compression">物理编码。</param>
    public JsonlMaterializer(
        JsonlAppendPath append,
        JsonlDiscovery discovery,
        IJsonlGenerationFileSystem files,
        string root,
        JsonlCompression compression)
    {
        _append = append;
        _discovery = discovery;
        _files = files;
        _root = root;
        _compression = compression;
    }

    /// <summary>把一个会话的头与第一批事件原子地发布出去。</summary>
    /// <param name="meta">会话头。</param>
    /// <param name="inheritedEventCount">fork 继承前缀的确切长度。</param>
    /// <param name="events">第一批事件；空表示"显式 flush 过的空会话"。</param>
    /// <returns>发布完成。</returns>
    /// <exception cref="InvalidOperationException">会话目录里已经有另一代。</exception>
    public async Task MaterializeAsync(
        SessionHeader meta,
        SessionLogOffset inheritedEventCount,
        IReadOnlyList<SessionEvent> events)
    {
        ArgumentNullException.ThrowIfNull(meta);
        ArgumentNullException.ThrowIfNull(events);

        var project = JsonlPaths.ProjectDir(_root, meta.Cwd);
        var dir = JsonlPaths.SessionDir(_root, meta.Cwd, meta.Id.Value);
        var finalPath = _append.LogPathFor(meta);

        // 反向编码要在**建目录之前**拒绝：目录一建出来，"这里什么都没有"这句话就不成立了。
        await _discovery.RejectOppositeArtifactAsync(meta.Cwd, meta.Id).ConfigureAwait(false);

        var content = _append.EncodeMaterialization(meta, inheritedEventCount, events);

        if (OperatingSystem.IsWindows())
        {
            await MaterializeWindowsAsync(project, dir, finalPath, meta.Id, content).ConfigureAwait(false);
            return;
        }

        await MaterializePosixAsync(project, dir, finalPath, meta.Id, content).ConfigureAwait(false);
    }

    /// <summary>POSIX：递归建目录 + 逐级刷目录 + 暂存 + 独占改名 + 删暂存名。</summary>
    private async Task MaterializePosixAsync(
        string project,
        string dir,
        string finalPath,
        SessionId id,
        byte[] content)
    {
        await CreateOwnedDirectoryAsync(_root).ConfigureAwait(false);
        await SyncDirectoryAsync(Path.GetDirectoryName(_root) ?? _root).ConfigureAwait(false);
        await CreateOwnedDirectoryAsync(project).ConfigureAwait(false);
        await SyncDirectoryAsync(_root).ConfigureAwait(false);
        await CreateOwnedDirectoryAsync(dir).ConfigureAwait(false);
        await SyncDirectoryAsync(project).ConfigureAwait(false);

        await RejectExistingLogAsync(finalPath, id).ConfigureAwait(false);
        var temp = await WriteSyncedTempFileAsync(finalPath, content).ConfigureAwait(false);
        try
        {
            // 独占改名，不是覆盖改名：两个进程同时物化同一个 id 时，
            // 后到的必须失败（目标已存在），而不是把先到的日志盖掉。
            await _files.LinkAsync(temp, finalPath).ConfigureAwait(false);
        }
        catch
        {
            // 没发布出去：暂存名必须清掉，否则它会被下一次"目录里有东西"的检查当成垃圾。
            await RemoveQuietlyAsync(temp).ConfigureAwait(false);
            throw;
        }

        // 发布已经生效：刷目录让这个新名字扛得住掉电。
        await SyncDirectoryAsync(dir).ConfigureAwait(false);
        // 冗余的暂存名，删失败不许上抛——日志已经耐久，"清理失败"不是用户的失败。
        await RemoveQuietlyAsync(temp).ConfigureAwait(false);
    }

    /// <summary>Windows：逐段耐久建目录 + 暂存 + 独占移动。</summary>
    private async Task MaterializeWindowsAsync(
        string project,
        string dir,
        string finalPath,
        SessionId id,
        byte[] content)
    {
        await JsonlDurableNamespace.EnsureDurableDirectoryAsync(_root).ConfigureAwait(false);
        await JsonlDurableNamespace.EnsureDurableDirectoryAsync(project).ConfigureAwait(false);
        await JsonlDurableNamespace.EnsureDurableDirectoryAsync(dir).ConfigureAwait(false);

        await RejectExistingLogAsync(finalPath, id).ConfigureAwait(false);
        var temp = await WriteSyncedTempFileAsync(finalPath, content).ConfigureAwait(false);
        try
        {
            // **走接缝，不走静态方法。** 上游这两条平台分支调的是两颗不同的原生入口
            // （`link(2)` 与 `MoveFileExW(WRITE_THROUGH)`），差别全在"改名穿不穿写缓存"；
            // 本仓拿不到写穿位（`C160`），两者都退化成"原子且不覆盖的改名"，
            // 所以这里合成同一个接缝方法——顺带让"发布失败"这条分支可以被注入。
            await _files.LinkAsync(temp, finalPath).ConfigureAwait(false);
        }
        catch
        {
            await RemoveQuietlyAsync(temp).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>拒绝"这个会话目录里已经有一代了"。</summary>
    /// <param name="finalPath">打算发布到的路径。</param>
    /// <param name="id">会话 id。</param>
    /// <returns>没有既有世代即完成。</returns>
    /// <exception cref="InvalidOperationException">目录里已经有一代。</exception>
    /// <remarks>
    /// <b>这是 TOCTOU 兜底，不是主判据。</b> 创建路径已经查过一遍冲突；这里再查，是为了覆盖
    /// "查完之后另一个进程刚好把它写出来"的窗口。日志已经存在时正确动作是**打开它**，
    /// 不是覆盖它——覆盖等于把别人写过的事件全丢掉。
    /// </remarks>
    private async Task RejectExistingLogAsync(string finalPath, SessionId id)
    {
        var dir = Path.GetDirectoryName(finalPath)!;
        var existing = await _discovery.ResolveGenerationInDirectoryAsync(dir).ConfigureAwait(false);
        if (existing is not null)
        {
            throw new InvalidOperationException(
                $"refusing to materialize \"{id}\": a log already exists on disk (open it instead)");
        }
    }

    /// <summary>写一个已 <c>fsync</c> 的暂存文件，返回它的路径。</summary>
    private async Task<string> WriteSyncedTempFileAsync(string finalPath, byte[] content)
    {
        var temp = $"{finalPath}.{Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(6))}.tmp";
        var handle = await _files.OpenAsync(temp, "wx", StagingMode).ConfigureAwait(false);
        try
        {
            await handle.WriteAsync(content).ConfigureAwait(false);
            await handle.SyncAsync().ConfigureAwait(false);
        }
        finally
        {
            await handle.CloseAsync().ConfigureAwait(false);
        }

        return temp;
    }

    /// <summary>建一个 0700 的目录（Windows 上没有权限位这一套）。</summary>
    private static Task CreateOwnedDirectoryAsync(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            _ = Directory.CreateDirectory(path);
            return Task.CompletedTask;
        }

        _ = Directory.CreateDirectory(
            path,
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return Task.CompletedTask;
    }

    /// <summary>刷一个目录的元数据（上游 <c>syncDirPosix</c>）。</summary>
    /// <param name="dir">目录。</param>
    /// <returns>完成即表示"尽力"。</returns>
    /// <remarks>
    /// <b>本仓是空实现</b>（<c>C160</c>）：.NET 对目录调 <c>File.OpenHandle</c> 会直接
    /// <see cref="UnauthorizedAccessException"/>，要真做只能 P/Invoke <c>open(2)</c> + <c>fsync(2)</c>，
    /// 而本仓不用原生绑定。留着这个调用点是为了让顺序（建目录 → 刷父目录 → …）在代码里看得见。
    /// </remarks>
    private static Task SyncDirectoryAsync(string dir) => Task.CompletedTask;

    private async Task RemoveQuietlyAsync(string path)
    {
        try
        {
            await _files.RemoveAsync(path).ConfigureAwait(false);
        }
        catch (Exception error) when (error is JsonlFileSystemException or IOException)
        {
            // 清不掉暂存名不改变"日志已经发布"这个事实，也不该改写用户看到的失败。
        }
    }
}
