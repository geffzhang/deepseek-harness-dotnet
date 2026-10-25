namespace Dsh.Infra;

/// <summary>
/// 文件系统的唯一入口。
/// </summary>
/// <remarks>
/// <para>
/// <b>为什么读是异步、判断存在是同步。</b> 读取可能很慢（网络盘、云挂载），必须可等待；
/// 而"存在吗"在上游是同步语义（<c>fs.existsSync</c>）且几乎总在控制流的分支上，
/// 强行异步只会把每个调用点变成 <c>await</c> 链却不带来任何并发收益。
/// 这不是随便定的：它决定了调用点的形状，定错了后面几千行都得跟着改。
/// </para>
/// <para>
/// <b>路径一律当作不透明字符串。</b> 本接口不做规范化、不解析 <c>..</c>、不判断绝对/相对。
/// 需要规范化的一方（会话日志的 cwd 归一化）自己负责，因为它的规则与平台无关，
/// 而这里的实现是平台相关的。把两者混在一起，归一化就再也测不干净了。
/// </para>
/// <para>
/// 本接口刻意只覆盖 B0 真正用得上的能力。B2（会话持久化）会需要原子写、fsync、目录枚举的
/// 更多形态，届时在本接口上扩展，而不是在调用点特判。
/// </para>
/// </remarks>
public interface IFileSystem
{
    /// <summary>文件是否存在。</summary>
    /// <param name="path">路径。</param>
    /// <returns>存在且是文件则为 <see langword="true"/>。</returns>
    bool FileExists(string path);

    /// <summary>目录是否存在。</summary>
    /// <param name="path">路径。</param>
    /// <returns>存在且是目录则为 <see langword="true"/>。</returns>
    bool DirectoryExists(string path);

    /// <summary>读取全文（UTF-8，不剥 BOM 之外的任何东西）。</summary>
    /// <param name="path">路径。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>文件全文。</returns>
    Task<string> ReadAllTextAsync(string path, CancellationToken cancellationToken = default);

    /// <summary>写入全文（UTF-8，无 BOM，覆盖）。</summary>
    /// <param name="path">路径。</param>
    /// <param name="contents">内容。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>写入完成。</returns>
    Task WriteAllTextAsync(string path, string contents, CancellationToken cancellationToken = default);

    /// <summary>追加全文（UTF-8，无 BOM）。</summary>
    /// <param name="path">路径。</param>
    /// <param name="contents">内容。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>追加完成。</returns>
    Task AppendAllTextAsync(string path, string contents, CancellationToken cancellationToken = default);

    /// <summary>删除文件。</summary>
    /// <param name="path">路径。</param>
    void DeleteFile(string path);

    /// <summary>创建目录（已存在不报错）。</summary>
    /// <param name="path">路径。</param>
    void CreateDirectory(string path);

    /// <summary>枚举文件。</summary>
    /// <param name="path">目录。</param>
    /// <param name="searchPattern">通配模式；<c>*</c> 匹配任意名字。</param>
    /// <param name="recursive">是否递归子目录。</param>
    /// <returns>匹配的文件路径，<b>按序数升序</b>排列。</returns>
    /// <remarks>
    /// 排序是契约的一部分，不是实现细节：不排序的枚举会把"文件系统返回顺序"变成本仓的行为，
    /// 而那个顺序在不同平台上不一样。
    /// </remarks>
    IReadOnlyList<string> EnumerateFiles(string path, string searchPattern, bool recursive);

    /// <summary>
    /// 原子替换：把 <paramref name="source"/> 移到 <paramref name="destination"/>，覆盖已有文件。
    /// </summary>
    /// <param name="source">临时文件路径（通常是被写满的那个 <c>*.tmp</c>）。</param>
    /// <param name="destination">目标路径。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>替换完成。</returns>
    /// <remarks>
    /// <para>
    /// <b>写配置文件必须走这条路，不能直接覆盖目标。</b> 配置文件是<b>被外部持续编辑</b>的：
    /// 编辑器保存、<c>git checkout</c>、<c>sed -i</c> 都可能在中途让文件处于半截状态。
    /// 直接写入的窗口里，任何一次读取（包括本仓自己的热重载）都会读到半份配置，
    /// 而半份配置大概率还能解析——于是"用一份残缺的树跑起来"这件事不会有任何错误提示。
    /// 先写临时文件再 rename，读取方看到的要么是旧内容、要么是新内容。
    /// </para>
    /// <para>
    /// <b>调用方要自己处理"目标被占用"的瞬时失败。</b> Windows 上杀毒软件、索引服务、
    /// 编辑器都可能短暂持有目标文件句柄，使 rename 报 <c>EACCES</c>/<c>EBUSY</c>/<c>EPERM</c>。
    /// 这些是<b>可重试</b>的，而权限不足不是——所以重试策略在调用点（见 <c>EntryFileTree</c>），
    /// 不在这里把两者混成一个"失败"。
    /// </para>
    /// </remarks>
    Task ReplaceFileAsync(string source, string destination, CancellationToken cancellationToken = default);

    /// <summary>
    /// 判断一个已存在的文件当前是否可写。
    /// </summary>
    /// <param name="path">路径。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>可以写入则为 <see langword="true"/>；不存在或不可写为 <see langword="false"/>。</returns>
    /// <remarks>
    /// <b>这是"试一下"而不是"查一下"。</b> POSIX 的 <c>access(W_OK)</c> 在 Windows 上没有对应物：
    /// ACL 的判定结果取决于进程令牌、共享模式、以及文件是否被别的进程以独占方式打开。
    /// 唯一可靠的做法是尝试以写模式打开再关掉。判定错了的后果不对称——
    /// 说"可写"但实际写不进去，会在保存时报错（能看见）；说"不可写"但实际可写，
    /// 会让整个配置树永远不落盘（看不见）。所以这里宁可偏向真。
    /// </remarks>
    Task<bool> CanWriteAsync(string path, CancellationToken cancellationToken = default);
}
