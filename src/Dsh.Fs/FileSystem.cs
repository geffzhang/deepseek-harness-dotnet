namespace Dsh.Fs;

using Dsh.Cordis;
using Dsh.Infra;
using Dsh.Sandbox;
using Dsh.Session;

/// <summary>
/// 这条接缝声明的事件名（上游在 <c>declare module '@deepseek-ai/cordis'</c> 里往
/// <c>Events</c> 接口加的三格）。
/// </summary>
/// <remarks>
/// <para>
/// <b>本工程只声明名字，不发出也不监听。</b> 上游三格的收发方都在别的包里：
/// <c>fs/write-intent</c> 与 <c>fs/edit-intent</c> 由 <c>tool-fs</c> 用
/// <c>ctx.waterfall(...)</c> 发出、由 <c>fs-observation-policy</c> 占住单槽决策；
/// <c>fs/observed</c> 由 <c>tool-fs</c> 在读与写之后 <c>ctx.emit(...)</c>、
/// 由 <c>fs-observation-policy</c> 同步记账。**把名字写在这里，是因为它们是这条接缝的
/// 协议的一部分**——两边用同一个常量，比两边各抄一遍字符串安全。
/// </para>
/// <para>
/// <b>为什么现在不写 waterfall 的辅助方法。</b> 本仓的水瀑布是
/// <c>Context.On(name, …)</c> ＋ 下一跳委托，而"谁发出"决定了参数形状与下一跳的默认值
/// （<c>write-intent</c> 的 <c>next()</c> 返回"没有意图"，<c>edit-intent</c> 的返回
/// "没有守卫"）。在没有发出方的情况下造一个通用的 waterfall 包装，等于替未来的调用方
/// 猜形状——那正是 §585 说的"判据表达与它想防的错误隔了一层"。
/// </para>
/// </remarks>
public static class FsEvents
{
    /// <summary>下一次 <see cref="FileSystem.WriteTextAsync"/> 的单槽决策（waterfall）。</summary>
    public const string WriteIntent = "fs/write-intent";

    /// <summary>下一次 <see cref="FileSystem.EditTextAsync"/> 的单槽决策（waterfall）。</summary>
    public const string EditIntent = "fs/edit-intent";

    /// <summary>记录一次权威观测（emit；监听方必须同步、不许抛）。</summary>
    public const string Observed = "fs/observed";
}

/// <summary>解析路径时的可选参数（上游 <c>resolve(path, opts?)</c> 的 <c>opts</c>）。</summary>
/// <param name="Cwd">相对路径的基准目录；<see langword="null"/> 表示用后端的默认基准。</param>
/// <param name="Signal">取消解析（远端／沙箱后端可能要一次往返）。</param>
public sealed record FsResolveOptions(string? Cwd = null, AbortSignal? Signal = null);

/// <summary>路径级探针的可选参数（上游 <c>lstat(path, opts?)</c> 的 <c>opts</c>）。</summary>
/// <param name="Cwd">相对路径的基准目录；规则同 <see cref="FileSystem.ResolveAsync"/>。</param>
/// <remarks>
/// <b>这里没有 <c>Signal</c>。</b> 上游 <c>lstat</c> 的信号是**独立第三参数**而不是 opts 的成员
/// （<c>lstat(path, opts?, signal?)</c>），照抄：两处都收会让"到底哪一格生效"变成实现细节。
/// </remarks>
public sealed record FsLstatOptions(string? Cwd = null);

/// <summary>一个字节窗口（上游内联 <c>{ offset, length }</c>）。</summary>
/// <param name="Offset">0 起的第一个字节。</param>
/// <param name="Length">最多取多少字节。</param>
/// <remarks>
/// <b>两个都是 <see langword="long"/>。</b> 上游是 JS number；用 <see cref="int"/> 会让
/// 超过 2 GiB 的偏移当场溢出（§651／`C382` 同族）。上游要求两者都是非负整数，
/// 校验归后端（本类型不校验：它只是参数载体，编造"这里拒了"会让后端以为自己不用判）。
/// </remarks>
public sealed record FsByteRange(long Offset, long Length);

/// <summary>
/// 抽象文件系统后端（上游 <c>abstract class FileSystem extends Service</c>，服务名 <c>fs</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>契约的三条硬要求，全部是行为而不是风格：</b> ① 目标**跨别名保持身份**
/// （同一个文件经不同路径解析必须得到同一个 <see cref="FsTargetKey"/>）；② 读只给
/// "常规 UTF-8 文本或类型化错误"，列表稳定且不含内容；③ 变更原子。
/// 可选守卫（版本／观测）在**不改变无守卫契约**的前提下加上过期保护。
/// </para>
/// <para>
/// <b>三个成员"默认即拒绝"，这是上游刻意的设计，不是没写完。</b>
/// <see cref="WatchAsync"/> 默认拒绝（<c>FS_IO_ERROR</c>）、<see cref="SandboxMode"/> 与
/// <see cref="ProcessPathFromHostPath"/> 默认 <see langword="null"/>。
/// 三个默认值的共同点是：**"我这个后端不做这件事"必须能被消费者读出来**。
/// 把它们写成"尽力而为的空实现"（返回一个永远不触发的 watcher、把宿主路径原样返回），
/// 会让调用方在错误的假设上继续跑——那种失败离现场很远。
/// </para>
/// <para>
/// <b>服务注册在构造函数里完成</b>（上游 <c>super(ctx, 'fs')</c>）。于是"两个后端同时装载"
/// 在第二个的构造期就抛（本仓 <c>Context.Provide</c> 的既有语义：
/// <c>service "fs" has been registered at &lt;fiber&gt;</c>），而不是让后装载的那个静默覆盖前者。
/// </para>
/// </remarks>
public abstract class FileSystem
{
    /// <summary>服务表里的名字（上游 <c>super(ctx, 'fs')</c>）。</summary>
    public const string ServiceName = "fs";

    /// <summary>装载一个后端并把自己提供为 <c>fs</c> 服务。</summary>
    /// <param name="ctx">装载它的上下文；注册的清理挂在这个 fiber 上。</param>
    /// <exception cref="ArgumentNullException"><paramref name="ctx"/> 为 <see langword="null"/>。</exception>
    /// <exception cref="InvalidOperationException">本作用域里已经有一个 <c>fs</c> 后端。</exception>
    /// <remarks>
    /// <b>清理归属靠"谁 Provide 就挂谁身上"。</b> 上游 <c>Service</c> 基类在 fiber 释放时撤下服务；
    /// 本仓 <see cref="Context.Provide"/> 返回的句柄挂在 <paramref name="ctx"/> 的 fiber 上，
    /// 于是后端随插件 fiber 一起消失，<c>ctx.Get("fs")</c> 回到 <see langword="null"/>。
    /// </remarks>
    protected FileSystem(Context ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        Ctx = ctx;
        _ = ctx.Provide(ServiceName, this);
    }

    /// <summary>装载这个后端的上下文（后端要挂监听器或读同层服务时用）。</summary>
    protected Context Ctx { get; }

    /// <summary>
    /// 观察一个文件或目录的直接子项（上游 <c>watch(target, changed, signal)</c>）。
    /// </summary>
    /// <param name="target">已解析的文件或目录，也包括"要看它会不会被创建"的缺席路径。</param>
    /// <param name="changed">失效回调；初始化期间与之后都可能报错。</param>
    /// <param name="signal">取消 watcher 的初始化；已经初始化之后由调用方负责关闭。</param>
    /// <returns>观察已生效时返回**异步关闭函数**。</returns>
    /// <exception cref="FsError">
    /// 后端不支持观察（<c>FS_IO_ERROR</c>），或初始化失败。**基类与裸本地后端都走这一支。**
    /// </exception>
    /// <remarks>
    /// <para>
    /// <b>默认拒绝，而且拒绝之前先看信号。</b> 上游顺序是
    /// <c>signal.throwIfAborted()</c> 然后 <c>Promise.reject(new FsError(..., 'FS_IO_ERROR'))</c>：
    /// 已经取消的调用应当得到"取消"，而不是"这个后端不支持观察"——后者会让调用方以为
    /// 换一个后端就能成，而它其实只是取消得晚了一步。
    /// </para>
    /// <para>
    /// <b>返回的是"关闭函数"而不是 <c>IDisposable</c>。</b> 上游的关闭是异步的
    /// （<c>() =&gt; Promise&lt;void&gt;</c>：先停底层 watcher 再结算），照抄：
    /// 同步 <c>Dispose</c> 表达不了一次"停完再返回"。
    /// </para>
    /// </remarks>
    public virtual Task<Func<Task>> WatchAsync(
        FsTarget target,
        Action<Exception?> changed,
        AbortSignal signal)
    {
        ArgumentNullException.ThrowIfNull(signal);

        // ⚠️ 顺序是上游的：先看取消，再报"不支持"。
        signal.ThrowIfAborted();

        return Task.FromException<Func<Task>>(new FsError(
            "Filesystem watching is not supported by this provider.",
            FsErrorCodes.IoError));
    }

    /// <summary>
    /// 这个后端**默认**在变更上强制的沙箱模式；完全不设限时为 <see langword="null"/>。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>它是工具层用来"诚实地宣告升级字段"的能力事实</b>（与 <c>ShellExecutor.sandboxMode</c>
    /// 同形）。基类与裸本地后端给 <see langword="null"/>；沙箱后端（<c>fs-sandbox</c>）覆盖成
    /// 部署默认值。
    /// </para>
    /// <para>
    /// <b><see langword="null"/> 的意思是"我从不设限"，不是"默认最严"。</b> 与会话覆盖的关系：
    /// 一次调用的**有效**模式可能比这一格更窄或更宽，所以"严格更宽"的升级判定按**逐次**检查，
    /// 不编码进这个默认值相对的事实里。
    /// </para>
    /// </remarks>
    public virtual SandboxMode? SandboxMode => null;

    /// <summary>把一个模型/插件给的路径解析成稳定目标。</summary>
    /// <param name="path">要解析的路径；相对路径按 <paramref name="opts"/> 的 <c>Cwd</c> 解析。</param>
    /// <param name="opts">可选的基准目录与取消信号。</param>
    /// <returns>稳定目标；同一个文件必须得到同一个 <c>TargetKey</c>。</returns>
    /// <remarks>
    /// <b>它必须是异步的，哪怕本地后端只做归一化与 realpath。</b> 远端／沙箱后端需要一次往返
    /// 才能把路径映射成稳定身份——把签名写成同步的，那些后端就只能靠阻塞或造假。
    /// </remarks>
    public abstract Task<FsTarget> ResolveAsync(string path, FsResolveOptions? opts = null);

    /// <summary>返回这个执行世界里子进程能打开的规范绝对路径。</summary>
    /// <param name="target">已解析的目标。</param>
    /// <returns>后端执行世界里的绝对路径。</returns>
    /// <remarks>
    /// <b>它与 <see cref="FsTarget.TargetKey"/> 刻意分开。</b> 消费者可以把这里出去的路径交给
    /// 另一个 OS 能力（子进程、编辑器），但必须继续把 target key 当不透明串——
    /// 两者混用会让"能打开的路径"变成"身份"，而别名一多身份就不稳了。
    /// </remarks>
    public abstract string ProcessPath(FsTarget target);

    /// <summary>把宿主的绝对路径映射进这个执行世界（同一文件时）。</summary>
    /// <param name="hostPath">宿主文件系统里的绝对路径。</param>
    /// <returns>同一文件的进程路径；这个执行世界读不到那个宿主文件时为 <see langword="null"/>。</returns>
    /// <remarks>
    /// <b>基类不做任何映射，这是能力事实。</b> 只有宿主后端或显式共享的后端覆盖它。
    /// 返回 <see langword="null"/> 与返回原串必须区分开：后者会让调用方以为沙箱里的进程
    /// 能打开宿主路径。
    /// </remarks>
    public virtual string? ProcessPathFromHostPath(string hostPath)
    {
        // 参数刻意不校验：这是"我不支持"的默认实现，对任何输入都返回 null。
        _ = hostPath;
        return null;
    }

    /// <summary>返回目标的规范 <c>file:</c> URI。</summary>
    /// <param name="target">已解析的目标。</param>
    /// <returns>目标的规范 file URI。</returns>
    /// <remarks>
    /// <b>URI 编码归后端，因为宿主平台可能与执行平台不同。</b> 在这里做一个通用的
    /// "拼 file:// ＋ 转义"，会在 Windows 盘符与远端 URI 两处同时错。
    /// </remarks>
    public abstract string FileUrl(FsTarget target);

    /// <summary>判断规范化包含关系，不暴露也不解析 target key。</summary>
    /// <param name="parent">规范目录目标。</param>
    /// <param name="child">候选目标。</param>
    /// <returns><paramref name="child"/> 就是 <paramref name="parent"/> 或它的后代时为真。</returns>
    /// <remarks>
    /// <b>两个目标都必须来自本后端。</b> 跨后端的 key 没有可比性——用字符串前缀比较
    /// （<c>startsWith(parent + "/")</c>）在别名、大小写不敏感文件系统、以及 <c>..</c> 上都会错。
    /// </remarks>
    public abstract bool Contains(FsTarget parent, FsTarget child);

    /// <summary>返回目标元数据；目标不存在时为 <see langword="null"/>。</summary>
    /// <param name="target">要 stat 的目标。</param>
    /// <param name="signal">取消这次元数据往返。</param>
    /// <returns>只有元数据，永不含内容；缺席时为 <see langword="null"/>。</returns>
    public abstract Task<FsInfo?> StatAsync(FsTarget target, AbortSignal? signal = null);

    /// <summary>返回**不跟随**最后一段的路径元数据（它能报出符号链接）。</summary>
    /// <param name="path">要检查的路径；相对路径按 <paramref name="opts"/> 的 <c>Cwd</c> 解析。</param>
    /// <param name="opts">基准目录覆盖。</param>
    /// <param name="signal">取消这次元数据往返。</param>
    /// <returns>只有元数据；路径缺席时为 <see langword="null"/>。</returns>
    /// <remarks>
    /// <b>它是"路径形状"而不是"目标形状"，这个区别是承重的。</b>
    /// <see cref="ResolveAsync"/> 会跟随符号链接以得到稳定身份，而 <c>lstat</c> 让消费者在
    /// **跟随之前**拒掉路径本身——仓库里指向外面的链接正该在这一步被拦下。
    /// </remarks>
    public abstract Task<FsPathInfo?> LstatAsync(
        string path,
        FsLstatOptions? opts = null,
        AbortSignal? signal = null);

    /// <summary>把整个常规文本文件读成一个解码后的串。</summary>
    /// <param name="target">要读的目标。</param>
    /// <param name="signal">取消读取。</param>
    /// <returns>完整的 UTF-8 解码内容。</returns>
    public abstract Task<string> ReadTextAsync(FsTarget target, AbortSignal? signal = null);

    /// <summary>把整个常规文本文件按解码后的文本块流出来（大文件用；文本语义同 <see cref="ReadTextAsync"/>）。</summary>
    /// <param name="target">要读的目标。</param>
    /// <param name="signal">取消流，包括块与块之间。</param>
    /// <returns>块序列，按 <see cref="ReadTextAsync"/> 同款解码与校验。</returns>
    /// <remarks>
    /// <b>跨块的 UTF-8 解码与二进制拒绝归后端。</b> 一个多字节字符被切在块边界上时，
    /// 分成两次独立解码会造出替换字符——那种"看起来能读，内容悄悄坏了"的失败最难查。
    /// 正因如此，策略层**永远不碰原始字节**。
    /// </remarks>
    public abstract Task<IAsyncEnumerable<string>> StreamTextAsync(
        FsTarget target,
        AbortSignal? signal = null);

    /// <summary>把整个常规文件按原始字节读出来，不解码、不做二进制拒绝。</summary>
    /// <param name="target">要读的目标。</param>
    /// <param name="signal">取消读取。</param>
    /// <param name="maxBytes">完整内容的**包含性**字节上限。</param>
    /// <returns>完整原始内容，长度不超过 <paramref name="maxBytes"/>。</returns>
    /// <exception cref="FsError">已知或发现超出 <paramref name="maxBytes"/>（<c>FS_TOO_LARGE</c>）。</exception>
    /// <remarks>
    /// <b>帽必须钉在这个接缝上。</b> 后端不可能"先读完再看多大"——那时候内存已经吃掉了。
    /// 于是超限只能是失败，不能是截断：截断的结果调用方无从分辨，而它会当成完整内容继续用。
    /// </remarks>
    public abstract Task<byte[]> ReadBytesAsync(
        FsTarget target,
        AbortSignal? signal,
        long maxBytes);

    /// <summary>读常规文件的一个字节窗口，不解码、不做二进制拒绝。</summary>
    /// <param name="target">要读的目标。</param>
    /// <param name="range">偏移与最大长度（两者都是非负整数）。</param>
    /// <param name="signal">取消读取。</param>
    /// <returns>
    /// <c>[offset, offset + length)</c> 的字节；文件在窗口内结束则更短，<paramref name="range"/> 的
    /// 偏移已在或超过文件末尾则**为空**。
    /// </returns>
    /// <remarks>
    /// <b>这里的界限是"窗口"而不是"文件"。</b> 后端最多传 <c>length</c> 个内容字节（外加为到达
    /// <c>offset</c> 而跳过的前缀），永不缓冲整个文件；调用方对 <c>length</c> 的帽就是防无界缓冲的那道闸。
    /// </remarks>
    public abstract Task<byte[]> ReadByteRangeAsync(
        FsTarget target,
        FsByteRange range,
        AbortSignal? signal = null);

    /// <summary>按稳定的名字顺序列出目录的直接子项。</summary>
    /// <param name="target">已解析的目录目标。</param>
    /// <param name="signal">取消列举。</param>
    /// <returns>每个直接子项一条，按稳定名字序。</returns>
    /// <remarks>
    /// <b>稳定顺序是契约的一部分。</b> 依赖目录顺序的调用方（差异、快照、UI 列表）在无序输出上
    /// 会产生随机抖动——那种失败看起来像"偶发的"，排查成本极高。
    /// </remarks>
    public abstract Task<IReadOnlyList<FsDirEntry>> ListDirAsync(
        FsTarget target,
        AbortSignal? signal = null);

    /// <summary>原子地创建或替换 UTF-8 文本。</summary>
    /// <param name="target">要写的目标。</param>
    /// <param name="content">完整的新文件内容。</param>
    /// <param name="expected">守卫这次写入的意图；省略＝无条件覆盖。</param>
    /// <param name="signal">在原子发布**生效之前**取消。</param>
    /// <param name="sandboxPolicy">
    /// 这次写入跑在哪个模式与工作区根之下：沙箱后端据此围栏，裸后端忽略它。
    /// 省略即让后端用自己的默认。
    /// </param>
    /// <returns>结果，含这次写入产生的版本。</returns>
    public abstract Task<FsWriteOutcome> WriteTextAsync(
        FsTarget target,
        string content,
        FsWriteIntent? expected = null,
        AbortSignal? signal = null,
        SandboxExecutionPolicy? sandboxPolicy = null);

    /// <summary>原子地做字面量文本编辑。</summary>
    /// <param name="target">要编辑的目标。</param>
    /// <param name="edit">字面量搜索／替换请求。</param>
    /// <param name="expected">版本守卫；省略＝不设新鲜度前置。</param>
    /// <param name="signal">在原子发布**生效之前**取消。</param>
    /// <param name="sandboxPolicy">同 <see cref="WriteTextAsync"/>。</param>
    /// <returns>结果，含这次编辑产生的版本。</returns>
    /// <remarks>
    /// <b>给了守卫就先查版本再匹配。</b> 反过来的话，一次读到旧内容、期间文件被别人改过、字面量
    /// 恰好还能匹配的编辑会"成功"，而它匹配的是别人改过的原文——那正是版本守卫要防的事，
    /// 顺序颠倒了它就不防了。
    /// </remarks>
    public abstract Task<FsEditOutcome> EditTextAsync(
        FsTarget target,
        FsEditRequest edit,
        FsVersionGuard? expected = null,
        AbortSignal? signal = null,
        SandboxExecutionPolicy? sandboxPolicy = null);
}
