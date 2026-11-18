namespace Dsh.Tools;

using Dsh.Cordis;

/// <summary>
/// 一个目标是不是普通文件、目录还是别的东西（上游 <c>FsInfo.type</c>）。
/// </summary>
public enum FsEntryType
{
    /// <summary>普通文件。</summary>
    File,

    /// <summary>目录。</summary>
    Directory,

    /// <summary>别的东西（设备、套接字、管道…）。</summary>
    Other,
}

/// <summary>
/// 路径级探测的类型，比 <see cref="FsEntryType"/> 多一档 <see cref="Symlink"/>（上游 <c>FsPathInfo.type</c>）。
/// </summary>
public enum FsPathType
{
    /// <summary>普通文件。</summary>
    File,

    /// <summary>目录。</summary>
    Directory,

    /// <summary>符号链接（**不跟随最后一段**）。</summary>
    Symlink,

    /// <summary>别的东西。</summary>
    Other,
}

/// <summary>
/// 由后端解析出来的稳定身份（上游 <c>FsTarget</c>）。
/// </summary>
/// <param name="TargetKey">用于失效守卫与目标查找的不透明键。</param>
/// <param name="DisplayPath">
/// 给模型／UI 看的路径。可能是本地绝对路径、工作区相对路径或远端 URI，
/// **取决于后端**。
/// </param>
public sealed record FsTarget(FsTargetKey TargetKey, string DisplayPath);

/// <summary>
/// 一个目标当下的元数据——<see cref="FileSystem.StatAsync"/> 的返回（上游 <c>FsInfo</c>）。
/// </summary>
/// <param name="Version">刷新令牌。</param>
/// <param name="Type">是普通文件、目录，还是别的东西。</param>
/// <param name="Size">普通文件的字节数；后端能报时才有。</param>
/// <remarks>
/// <b>存在的意义是让策略层不必「靠失败来探测」</b>：先拒掉目录与特殊文件，
/// 再用 <paramref name="Size"/> 选 <c>ReadTextAsync</c> 还是 <c>StreamTextAsync</c>。
/// </remarks>
public sealed record FsInfo(FsVersion Version, FsEntryType Type, long? Size = null);

/// <summary>
/// 一条路径的元数据，**不跟随最后一段符号链接**（上游 <c>FsPathInfo</c>）。
/// </summary>
/// <param name="Version">刷新令牌。</param>
/// <param name="Type">普通文件、目录、符号链接或别的。</param>
/// <param name="Size">字节数；后端能报时才有。</param>
/// <remarks>
/// 与 <see cref="FsInfo"/> 的区别是它能报出 <see cref="FsPathType.Symlink"/> ——
/// 有信任边界规则的消费者可以据此在解析目标之前拒掉仓库自带的链接。
/// </remarks>
public sealed record FsPathInfo(FsVersion Version, FsPathType Type, long? Size = null);

/// <summary>
/// <see cref="FileSystem.ListDirAsync"/> 返回的一个直接子项（上游 <c>FsDirEntry</c>）。
/// </summary>
/// <param name="Name">子项在所列目录内的基名。</param>
/// <param name="Type">子项的类型。</param>
/// <param name="Target">解析好的子项目标，供后续操作使用。</param>
/// <param name="Version">后端能廉价报出元数据时的刷新令牌。</param>
/// <param name="Size">普通文件的字节数。</param>
/// <remarks>
/// <b>列目录只返回元数据与已解析目标，绝不读取文件内容。</b>
/// </remarks>
public sealed record FsDirEntry(
    string Name,
    FsEntryType Type,
    FsTarget Target,
    FsVersion? Version = null,
    long? Size = null);

/// <summary>
/// <c>ctx.fs</c> 这套服务定义的抽象基类（上游 <c>packages/fs/fs/src/index.ts</c> 的
/// <c>abstract class FileSystem</c>；判据 <c>tests/service.spec.ts</c> 的 13 条）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 本片是「补服务栈」的第一片。</b> §468 把偶发清零之后，集成判据的红绿才可信，
/// 因此开始落需要 <c>Context</c> 的那一层。本片落**抽象基类与 3 个默认实现**，
/// 其余 15 个方法是 <c>abstract</c>——由具体后端（本地的、沙箱的、远端的）各自实现。
/// 判据用一个最小 fake 驱动基类的默认行为与契约。
/// </para>
/// <para>
/// <b>⚠️ 落点 <c>Dsh.Tools</c>：</b> §466 已把 fs 词汇层（品牌与 <c>FsError</c>）落在这里；
/// 本片接着落服务抽象，同一族放在同一工程。
/// </para>
/// <para>
/// <b>⚠️ 形状差按 §198 改钉等价后果、不新增号：</b>
/// </para>
/// <list type="number">
/// <item>
/// 上游 <c>extends Service</c> 由 Cordis 的 <c>Service</c> 基类在构造时注册服务；
/// <b>本仓没有 <c>Service</c> 基类</b>（服务就是普通类 ＋ <c>const ServiceName</c> ＋
/// <c>ctx.Provide(...)</c>）⇒ 本仓把「注册」放进静态工厂 <see cref="Mount"/>，
/// 与 <c>SessionStore</c> 等既有服务同形。
/// </item>
/// <item>
/// 上游方法全是 <c>async</c> 且用 <c>AbortSignal</c>；本仓用
/// <see cref="Task"/>／<see cref="Task{TResult}"/> 与 <see cref="CancellationToken"/>。
/// </item>
/// <item>
/// 上游 <c>'file' | 'directory' | 'other'</c> 字符串联合 → 两个枚举
/// （<see cref="FsEntryType"/> 与 <see cref="FsPathType"/>，后者多一档 symlink）。
/// </item>
/// </list>
/// </remarks>
public abstract class FileSystem
{
    /// <summary>服务名（<c>ctx.get('fs')</c>）。</summary>
    public const string ServiceName = "fs";

    /// <summary>把具体后端挂成 <c>ctx.fs</c> 服务。</summary>
    /// <param name="ctx">要挂上去的上下文。</param>
    /// <param name="fileSystem">具体后端。</param>
    /// <returns>注册产生的 effect 句柄。</returns>
    /// <remarks>
    /// <b>⚠️ 一个上下文只允许一个实现。</b> 上游靠 <c>Service</c> 基类的重复服务检查；
    /// 本仓靠 <c>ctx.Provide</c> 自己的「已注册」检查（判据钉的就是这条）。
    /// </remarks>
    public static IEffectHandle Mount(Context ctx, FileSystem fileSystem)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(fileSystem);

        return ctx.Provide(ServiceName, fileSystem);
    }

    /// <summary>
    /// 观察一个文件，或一个目录的直接子项（上游 <c>watch</c> 的默认实现）。
    /// </summary>
    /// <param name="target">已解析的文件或目录，**包括尚不存在的路径**（用于观察创建）。</param>
    /// <param name="changed">失效回调；错误可在初始化期间或之后报告。</param>
    /// <param name="signal">取消观察者初始化；已初始化的观察者由调用方关闭。</param>
    /// <returns>观察生效后完成的任务，带一个异步关闭函数。</returns>
    /// <exception cref="FsError">
    /// 后端不支持观察、或观察者初始化不了（<c>FS_IO_ERROR</c>）。
    /// </exception>
    /// <remarks>
    /// <b>⚠️ 基类默认拒绝。</b> 这不是「还没实现」——上游注释明说
    /// <c>Filesystem watching is not supported by this provider.</c>：
    /// 观察能力是**可选能力**，不支持的后端必须明确拒绝，而不是静默什么都不做。
    /// </remarks>
    public virtual Task<Func<Task>> WatchAsync(
        FsTarget target,
        Action<Exception?> changed,
        CancellationToken signal)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(changed);

        signal.ThrowIfCancellationRequested();
        return Task.FromException<Func<Task>>(
            new FsError("Filesystem watching is not supported by this provider.", "FS_IO_ERROR"));
    }

    /// <summary>
    /// 这个后端在**变更**上默认强制的沙箱模式；它根本不限制时为 <see langword="null"/>
    /// （上游 <c>get sandboxMode</c>）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 这是工具层读来**如实宣称**升级字段的能力事实（与 <c>ShellExecutor.sandboxMode</c> 同形）。
    /// 基类与裸本地后端报 <see langword="null"/>；带沙箱的后端覆盖成部署默认值。
    /// </para>
    /// <para>
    /// <b>会话级覆盖可能让实际模式更窄或更宽</b>，所以「严格升级加宽」是**逐次调用**检查的，
    /// 不编码在这个默认相对的事实里。
    /// </para>
    /// </remarks>
    public virtual string? SandboxMode => null;

    /// <summary>
    /// 当两个路径指向同一个文件时，把 harness 宿主的绝对路径映射进这个文件系统的执行世界
    /// （上游 <c>processPathFromHostPath</c>）。
    /// </summary>
    /// <param name="hostPath">harness 宿主文件系统里的绝对路径。</param>
    /// <returns>同一个文件的进程路径；这个执行世界读不到那个宿主文件时为 <see langword="null"/>。</returns>
    /// <remarks>
    /// <b>基类不提供映射。</b> 宿主支撑的或显式共享的后端才覆盖它。
    /// </remarks>
    public virtual string? ProcessPathFromHostPath(string hostPath)
    {
        ArgumentNullException.ThrowIfNull(hostPath);
        return null;
    }

    /// <summary>把模型／插件给的路径解析成稳定目标（上游 <c>resolve</c>）。</summary>
    /// <param name="path">要解析的路径；相对路径按 <paramref name="cwd"/> 解析。</param>
    /// <param name="cwd">可选的工作目录覆盖。</param>
    /// <param name="signal">取消信号。</param>
    /// <returns>稳定目标；同一个文件总是给出同一个 <c>TargetKey</c>。</returns>
    /// <remarks>
    /// <b>可能是异步 I/O</b>：远端／沙箱后端要把路径映射成稳定身份得往返一次，
    /// 即使本地后端只是规范化 ＋ realpath。
    /// </remarks>
    public abstract Task<FsTarget> ResolveAsync(string path, string? cwd, CancellationToken signal);

    /// <summary>返回这个文件系统里一个子进程该用的规范绝对路径（上游 <c>processPath</c>）。</summary>
    /// <param name="target">目标。</param>
    /// <returns>规范路径。</returns>
    public abstract string ProcessPath(FsTarget target);

    /// <summary>返回目标在执行世界里的规范 <c>file:</c> URI（上游 <c>fileUrl</c>）。</summary>
    /// <param name="target">要编码的已解析目标。</param>
    /// <returns>规范的 file URI。</returns>
    /// <remarks><b>URI 编码归后端所有</b>，因为宿主平台可能与执行平台不同。</remarks>
    public abstract string FileUrl(FsTarget target);

    /// <summary>判规范包含关系，**不暴露也不解析后端目标键**（上游 <c>contains</c>）。</summary>
    /// <param name="parent">规范的目录目标。</param>
    /// <param name="child">规范的候选目标。</param>
    /// <returns><paramref name="child"/> 是否在 <paramref name="parent"/> 之内。</returns>
    /// <remarks>两个目标都必须来自本后端。</remarks>
    public abstract bool Contains(FsTarget parent, FsTarget child);

    /// <summary>查目标元数据；目标缺席时返回 <see langword="null"/>（上游 <c>stat</c>）。</summary>
    /// <param name="target">目标。</param>
    /// <param name="signal">取消信号。</param>
    /// <returns>元数据，或 <see langword="null"/> 表示缺席。</returns>
    public abstract Task<FsInfo?> StatAsync(FsTarget target, CancellationToken signal);

    /// <summary>
    /// 查**路径**元数据，最后一段是符号链接时不跟随（上游 <c>lstat</c>）。
    /// </summary>
    /// <param name="path">路径。</param>
    /// <param name="cwd">可选的工作目录覆盖。</param>
    /// <param name="signal">取消信号。</param>
    /// <returns>路径元数据，或 <see langword="null"/> 表示缺席。</returns>
    public abstract Task<FsPathInfo?> LStatAsync(string path, string? cwd, CancellationToken signal);

    /// <summary>把整个普通文件读成 UTF-8 文本（上游 <c>readText</c>）。</summary>
    /// <param name="target">目标。</param>
    /// <param name="signal">取消信号。</param>
    /// <returns>文件文本。</returns>
    public abstract Task<string> ReadTextAsync(FsTarget target, CancellationToken signal);

    /// <summary>把整个普通文件按块流式读成 UTF-8 文本（上游 <c>streamText</c>）。</summary>
    /// <param name="target">目标。</param>
    /// <param name="signal">取消信号。</param>
    /// <returns>文本块序列。</returns>
    public abstract IAsyncEnumerable<string> StreamTextAsync(FsTarget target, CancellationToken signal);

    /// <summary>
    /// 把整个普通文件读成原始字节，**不做解码、不拒绝二进制**（上游 <c>readBytes</c>）。
    /// </summary>
    /// <param name="target">目标。</param>
    /// <param name="maxBytes">对完整内容的**闭区间**字节上限。</param>
    /// <param name="signal">取消信号。</param>
    /// <returns>完整原始内容，长度至多 <paramref name="maxBytes"/>。</returns>
    /// <remarks>
    /// <b>⚠️ 上限放在这条接缝上，后端就永远缓存不了无界文件。</b>
    /// 已知或发现超过 <paramref name="maxBytes"/> 的目标必须抛 <c>FS_TOO_LARGE</c>，
    /// **而不是返回被截断的结果**——截断在模型看来就是「文件就这么长」。
    /// </remarks>
    public abstract Task<byte[]> ReadBytesAsync(FsTarget target, int maxBytes, CancellationToken signal);

    /// <summary>
    /// 把普通文件的一段字节窗口读成原始字节（上游 <c>readByteRange</c>）。
    /// </summary>
    /// <param name="target">目标。</param>
    /// <param name="offset">从 0 起的第一个字节。</param>
    /// <param name="length">最大字节数。</param>
    /// <param name="signal">取消信号。</param>
    /// <returns>窗口内的字节，长度至多 <paramref name="length"/>。</returns>
    /// <remarks>
    /// <b>⚠️ 这里的界是窗口而不是文件。</b> 文件在窗口内结束时短一些、<paramref name="offset"/>
    /// 落在末尾或之后时为空。后端至多传输 <paramref name="length"/> 字节内容（外加跳到
    /// <paramref name="offset"/> 的前缀），**绝不缓存整个文件** ⇒ 调用方对
    /// <paramref name="length"/> 的限制就是防无界缓冲的闸门。
    /// </remarks>
    public abstract Task<byte[]> ReadByteRangeAsync(
        FsTarget target,
        long offset,
        int length,
        CancellationToken signal);

    /// <summary>按稳定的名字顺序列出目录的直接子项（上游 <c>listDir</c>）。</summary>
    /// <param name="target">已解析的目录目标。</param>
    /// <param name="signal">取消信号。</param>
    /// <returns>每个直接子项一条，按稳定名字顺序；**只含元数据与已解析目标**。</returns>
    public abstract Task<IReadOnlyList<FsDirEntry>> ListDirAsync(FsTarget target, CancellationToken signal);
}
