namespace Dsh.Session.Persistence.Jsonl;

using Dsh.Session;
using Dsh.Session.Format;
using Dsh.Session.Persistence;

/// <summary>一次 <c>stat</c> 拿到的物理身份（上游 <c>JsonlPhysicalIdentity</c>）。</summary>
/// <param name="Dev">设备号。</param>
/// <param name="Ino">inode 号。</param>
/// <param name="Size">字节数。</param>
/// <param name="MtimeNs">修改时间（纳秒）。</param>
/// <param name="CtimeNs">状态变更时间（纳秒）。</param>
/// <remarks>
/// <para>
/// <b>五个字段一起才叫"同一份字节"。</b> 只用 <c>size</c> 判不出"同样长度但内容换了"，
/// 只用 ino 判不出"同名文件被追写过"。上游把五个拼成一个字符串逐字比较，
/// 本仓照做（<see cref="JsonlGeneration.Identity"/>）：<b>拼串是关键</b>——
/// 逐字段比较看起来等价，但漏掉一个字段时编译器不会提醒，而拼串漏字段会立刻在测试里显形。
/// </para>
/// <para>
/// <b>用 <see cref="long"/> 而不是 <see cref="ulong"/>。</b> 上游是 <c>bigint</c>（有符号大整数），
/// <c>dev/ino</c> 在 Windows 上可能被编码成负数（<c>BY_HANDLE_FILE_INFORMATION</c> 的
/// 32 位字段拼成 64 位时），用无符号类型会把这些值变成一个完全不同的正数——
/// 只影响"两个身份是否相等"的判断倒还好，但错误信息里印出来的数字会变得没人认得。
/// </para>
/// </remarks>
public readonly record struct JsonlPhysicalIdentity(
    long Dev,
    long Ino,
    long Size,
    long MtimeNs,
    long CtimeNs);

/// <summary>一份稳定文件修订的确切字节，以及证明它稳定的那个身份（上游 <c>StablePhysicalFile</c>）。</summary>
/// <param name="Bytes">读到的字节。</param>
/// <param name="Identity">与之配对的 stat 身份。</param>
public sealed record StablePhysicalFile(byte[] Bytes, JsonlPhysicalIdentity Identity);

/// <summary>已证明是一份合法完整世代的那段字节前缀（上游 <c>JsonlExpectedPrefix</c>）。</summary>
/// <param name="Bytes">前缀长度。</param>
/// <param name="Digest">该前缀的 SHA-256。</param>
public sealed record JsonlExpectedPrefix(long Bytes, string Digest);

/// <summary>隔离校验器回报的小型物理身份（上游 <c>JsonlVerifiedGeneration</c>）。</summary>
/// <param name="Identity">校验通过那一刻的 stat 身份。</param>
/// <param name="Bytes">被校验的字节数。</param>
/// <param name="Digest">这些字节的 SHA-256。</param>
public sealed record JsonlVerifiedGeneration(JsonlPhysicalIdentity Identity, long Bytes, string Digest);

/// <summary>一次迁移之后，历史源文件的修订变了（上游 <c>JsonlGenerationSourceChangedError</c>）。</summary>
public sealed class JsonlGenerationSourceChangedException : Exception
{
    /// <summary>构造。</summary>
    /// <param name="path">修订发生变化的历史世代路径。</param>
    public JsonlGenerationSourceChangedException(string path)
        : base($"historical session generation changed during migration: \"{path}\"") => Path = path;

    /// <summary>修订发生变化的历史世代路径。</summary>
    public string Path { get; }
}

/// <summary>历史产物完好，但格式边拒绝它的内容（上游 <c>JsonlGenerationUnsupportedMigrationError</c>）。</summary>
/// <remarks>
/// <b>它与"迁移失败"必须分开。</b> 前者是"这份历史我们这一版不再带迁移路径"，用户可以升级；
/// 后者是"这份数据坏了"。把政策拒绝混进普通失败，用户会去修一份其实没坏的文件。
/// 判定入口是适配器的 <see cref="IJsonlGenerationFormatAdapter.IsUnsupportedMigrationError"/>。
/// </remarks>
public sealed class JsonlGenerationUnsupportedMigrationException : Exception
{
    /// <summary>构造。</summary>
    /// <param name="fromVersion">未变的历史源版本。</param>
    /// <param name="reason">格式边的拒绝。</param>
    public JsonlGenerationUnsupportedMigrationException(int fromVersion, Exception reason)
        : base(reason.Message, reason)
    {
        FromVersion = fromVersion;
        Reason = reason;
    }

    /// <summary>未变的历史源版本。</summary>
    public int FromVersion { get; }

    /// <summary>格式边的拒绝。</summary>
    public Exception Reason { get; }
}

/// <summary>当前世代文件名下已经有**不同**或**非法**的字节（上游 <c>JsonlGenerationTargetConflictError</c>）。</summary>
public sealed class JsonlGenerationTargetConflictException : Exception
{
    /// <summary>构造。</summary>
    /// <param name="path">阻止独占发布的不可变目标。</param>
    /// <param name="reason">既有目标为什么不能被接受。</param>
    public JsonlGenerationTargetConflictException(string path, Exception reason)
        : base($"current session generation already exists at \"{path}\": {reason.Message}", reason)
    {
        Path = path;
        Reason = reason;
    }

    /// <summary>阻止独占发布的不可变目标。</summary>
    public string Path { get; }

    /// <summary>既有目标为什么不能被接受。</summary>
    public Exception Reason { get; }
}

/// <summary>文件系统缝里的一个错误，带 errno 风格的码（上游的 <c>NodeJS.ErrnoException</c>）。</summary>
/// <remarks>
/// <para>
/// <b>为什么不用 .NET 自己的异常类型分派。</b> 这一层要判的只有三件事：
/// <c>EEXIST</c>（目标已存在，是竞态的正常出口）、<c>ENOENT</c>（目标刚消失，
/// 必须原样透出去）、以及"其余都是真失败，原样透出去"。
/// .NET 的 <see cref="IOException"/> / <see cref="UnauthorizedAccessException"/> 不带码，
/// 靠 <c>HResult</c> 或异常消息猜是本仓明确拒绝过的做法（换运行时就会静默失效）。
/// 所以缝上只认一个显式的码：默认实现负责把 .NET 异常翻成码，测试负责注入码。
/// </para>
/// <para>
/// <b><c>Code</c> 是字符串而不是枚举。</b> 上游的码来自平台（同一件事在 Windows 上是
/// <c>ERROR_ALREADY_EXISTS</c>、在 POSIX 上是 <c>EEXIST</c>），本仓只归一化到 POSIX 拼写；
/// 枚举会诱使人给它加"我们关心的那三个之外"的成员，而那些值根本没人判。
/// </para>
/// </remarks>
public sealed class JsonlFileSystemException : Exception
{
    /// <summary>构造。</summary>
    /// <param name="code">errno 风格的码，例如 <c>EEXIST</c>。</param>
    /// <param name="message">底层错误的原始消息。</param>
    /// <param name="path">出事的路径（有的话）。</param>
    /// <param name="innerException">底层异常（有的话）。</param>
    public JsonlFileSystemException(string code, string message, string? path = null, Exception? innerException = null)
        : base(message, innerException)
    {
        Code = code;
        Path = path;
    }

    /// <summary>errno 风格的码。</summary>
    public string Code { get; }

    /// <summary>出事的路径（有的话）。</summary>
    public string? Path { get; }
}

/// <summary><c>lstat</c> 的两个判定（上游 <c>{ isFile(), isSymbolicLink() }</c>）。</summary>
/// <param name="IsFile">是普通文件。</param>
/// <param name="IsSymbolicLink">是符号链接。</param>
public readonly record struct JsonlPathInfo(bool IsFile, bool IsSymbolicLink);

/// <summary>一个已经独占打开、可写可同步的文件句柄（上游 <c>FileHandle</c> 的用到的三个方法）。</summary>
/// <remarks>
/// <b>三个方法都可能抛，而且 <see cref="CloseAsync"/> 的失败要被看见。</b>
/// 这一点与 .NET 的 <c>await using</c> 习惯相反：<c>DisposeAsync</c> 里的失败很容易被
/// using 块的收尾吞掉，而"关文件失败"意味着这段字节可能没有完整落盘——上游专门为它
/// 造了一句 <c>failed to write and close migration stage</c>，所以这里显式给一个
/// <see cref="CloseAsync"/>，不实现 <see cref="IAsyncDisposable"/>。
/// </remarks>
public interface IJsonlGenerationFileHandle
{
    /// <summary>追加一段字节。</summary>
    /// <param name="bytes">字节。</param>
    /// <returns>完成即表示这段字节已交给操作系统。</returns>
    Task WriteAsync(ReadOnlyMemory<byte> bytes);

    /// <summary>把已写入的字节刷到磁盘（上游的 <c>handle.sync()</c>，即 fsync）。</summary>
    /// <returns>完成即表示落盘。</returns>
    Task SyncAsync();

    /// <summary>关闭句柄。</summary>
    /// <returns>完成即表示句柄已关闭。</returns>
    Task CloseAsync();

    /// <summary>这个句柄打开的那份文件现在有多少字节（上游 <c>handle.stat().size</c>）。</summary>
    /// <returns>字节数。</returns>
    /// <remarks>
    /// <b>追加之前先取一次大小，是"能回滚"的前提。</b> 上游在写之前把 size 记下来，
    /// 写/刷失败时按这个值把文件截回去——不变的光标加上残留的半批字节，
    /// 重试就会写出重复的序号。
    /// </remarks>
    Task<long> SizeAsync() => Task.FromResult(0L);

    /// <summary>从当前读写位置读一段字节（上游 <c>handle.read(buf, 0, len, null)</c>）。</summary>
    /// <param name="buffer">目标缓冲。</param>
    /// <returns>读到的字节数；零表示读到末尾。</returns>
    /// <remarks>
    /// 读头行要的就是它：<b>分块读</b>而不是把整份日志读进内存——一份几百 MB 的日志，
    /// 只看头一行时不该付全量的代价。
    /// </remarks>
    Task<int> ReadAsync(Memory<byte> buffer) => throw new NotSupportedException("this handle cannot read");

    /// <summary>把这个文件截到 <paramref name="size"/> 字节（上游 <c>handle.truncate</c>）。</summary>
    /// <param name="size">保留的字节数。</param>
    /// <returns>截断完成（不保证已落盘，落盘由 <see cref="SyncAsync"/> 负责）。</returns>
    Task TruncateAsync(long size) => throw new NotSupportedException("this handle cannot truncate");
}

/// <summary>发布与迁移要用到的那几个文件系统操作（上游 <c>GenerationFileSystem</c>）。</summary>
/// <remarks>
/// <para>
/// <b>它存在的理由与上游一样：竞态必须能在测试里确定性地触发。</b> 这一层真正难写的
/// 不是"怎么读文件"，而是"别人在我们读完之后、发布之前把它改了"这类时序。
/// 把文件系统变成缝，才能在不真的并发的前提下把每个时刻钉住。
/// </para>
/// <para>
/// <b><paramref name="flags"/> 是字符串，取值与上游调用点逐字对应</b>（<c>wx</c> / <c>r</c> /
/// <c>a</c> / <c>r+</c>）。写成枚举会诱使人扩展它，而多出来的模式没有任何调用方；
/// 字符串保持"看见调用点就知道是哪个模式"。<c>a</c> 与 <c>r+</c> 由追加路径用到：
/// 前者写、后者取大小与回滚截断。
/// </para>
/// </remarks>
public interface IJsonlGenerationFileSystem
{
    /// <summary>打开一个文件。</summary>
    /// <param name="path">路径。</param>
    /// <param name="flags"><c>wx</c>（独占新建）/ <c>r</c>（只读）/ <c>a</c>（追加）/ <c>r+</c>（读写、不截断）。</param>
    /// <param name="mode">POSIX 权限位（只有 <c>wx</c> 用得上）。</param>
    /// <returns>打开的句柄。</returns>
    Task<IJsonlGenerationFileHandle> OpenAsync(string path, string flags, int? mode = null);

    /// <summary>读一份文件的全部字节。</summary>
    /// <param name="path">路径。</param>
    /// <param name="cancellationToken">取消。</param>
    /// <returns>字节。</returns>
    Task<byte[]> ReadFileAsync(string path, CancellationToken cancellationToken = default);

    /// <summary>列一个目录里的条目名（不排序，与上游一致）。</summary>
    /// <param name="path">目录路径。</param>
    /// <returns>条目名。</returns>
    Task<IReadOnlyList<string>> ReadDirAsync(string path);

    /// <summary>取一份文件的物理身份。</summary>
    /// <param name="path">路径。</param>
    /// <returns>身份。</returns>
    Task<JsonlPhysicalIdentity> StatAsync(string path);

    /// <summary>取一份条目的类型判定（不跟随符号链接）。</summary>
    /// <param name="path">路径。</param>
    /// <returns>判定。</returns>
    Task<JsonlPathInfo> LStatAsync(string path);

    /// <summary>建一个硬链接（目标已存在时抛 <c>EEXIST</c>）。</summary>
    /// <param name="existingPath">已存在的那个名字。</param>
    /// <param name="newPath">要新建的名字。</param>
    /// <returns>完成即表示已发布。</returns>
    Task LinkAsync(string existingPath, string newPath);

    /// <summary>删除一个文件（不存在不算失败，与 <c>rm -f</c> 一致）。</summary>
    /// <param name="path">路径。</param>
    /// <returns>完成。</returns>
    Task RemoveAsync(string path);
}

/// <summary>发布前的注入点，用来把"源在发布前被改了"这类时序钉住（上游 <c>GenerationBarrierPhase</c>）。</summary>
public enum JsonlGenerationBarrierPhase
{
    /// <summary>临时文件已落盘、校验通过，即将重读源身份。</summary>
    BeforeSourceCheck,

    /// <summary>当前世代已发布（或发现别人赢），即将收尾。</summary>
    AfterPublication,
}

/// <summary>可以替换的运行时依赖（上游 <c>JsonlGenerationRuntimeOverrides</c>）。</summary>
/// <remarks>
/// <b><paramref name="FileSystem"/> 是整体替换而不是逐方法合并。</b> 上游用
/// <c>{ ...defaultFileSystem, ...overrides.fs }</c> 做部分覆盖；本仓改成"传一个实现了
/// <see cref="JsonlPhysicalFileSystem"/> 的子类"，需要用哪个方法就 override 哪个——
/// 效果相同，但 override 会由编译器检查签名，而对象展开拼错方法名只会静默地不生效。
/// </remarks>
public sealed class JsonlGenerationRuntimeOverrides
{
    /// <summary>文件系统；空表示真实磁盘。</summary>
    public IJsonlGenerationFileSystem? FileSystem { get; init; }

    /// <summary>临时文件名的随机段生成器。</summary>
    public Func<string>? RandomToken { get; init; }

    /// <summary>平台标识，<c>win32</c> 走 Windows 独占发布那条；空表示当前平台。</summary>
    public string? Platform { get; init; }

    /// <summary>Windows 独占发布原语（默认 <see cref="JsonlPhysicalFileSystem" /> 的独占移动）。</summary>
    public Func<string, string, Task>? PublishNewWin32 { get; init; }

    /// <summary>时序注入点。</summary>
    public Func<JsonlGenerationBarrierPhase, int, Task>? Barrier { get; init; }
}

/// <summary>一组绑定了文件系统与发布依赖的世代操作（上游 <c>JsonlGenerationRuntime</c>）。</summary>
public interface IJsonlGenerationRuntime
{
    /// <summary>读一份文件的一个稳定修订。</summary>
    /// <param name="path">路径。</param>
    /// <param name="cancellationToken">取消。</param>
    /// <returns>稳定字节与身份。</returns>
    Task<StablePhysicalFile> ReadStableAsync(string path, CancellationToken cancellationToken = default);

    /// <summary>解码并迁移一个历史世代，但不发布它的后继。</summary>
    /// <param name="options">源、目标、格式适配器与取消。</param>
    /// <returns>当前产物与一个幂等的显式发布操作。</returns>
    Task<PreparedJsonlMigration> PrepareAsync(PrepareJsonlMigrationOptions options);

    /// <summary>校验一份完整的当前世代。</summary>
    /// <param name="path">待校验路径。</param>
    /// <param name="compression">物理编码。</param>
    /// <param name="expectedId">头里应有的会话标识。</param>
    /// <param name="expectedEventCount">解码之后应有的人数。</param>
    /// <param name="expectedPrefix">已校验的迁移前缀（此时允许后面有追加尾巴）。</param>
    /// <returns>物理身份与摘要。</returns>
    Task<JsonlVerifiedGeneration> VerifyAsync(
        string path,
        JsonlCompression compression,
        string expectedId,
        int expectedEventCount,
        JsonlExpectedPrefix? expectedPrefix = null);
}

/// <summary>校验一份当前世代的注入点（上游 <c>verifyCurrentFile</c>）。</summary>
/// <param name="path">待校验路径。</param>
/// <param name="compression">物理编码。</param>
/// <param name="expectedId">头里应有的会话标识。</param>
/// <param name="expectedEventCount">解码之后应有的人数。</param>
/// <param name="expectedPrefix">已校验的迁移前缀（此时允许后面有追加尾巴）。</param>
/// <param name="cancellationToken">取消。</param>
/// <returns>物理身份与摘要。</returns>
public delegate Task<JsonlVerifiedGeneration> JsonlCurrentFileVerifier(
    string path,
    JsonlCompression compression,
    string expectedId,
    int expectedEventCount,
    JsonlExpectedPrefix? expectedPrefix = null,
    CancellationToken cancellationToken = default);

/// <summary>把后端自己的 JSONL 框架与格式目录接起来的一层纯适配器（上游 <c>JsonlGenerationFormatAdapter</c>）。</summary>
public interface IJsonlGenerationFormatAdapter
{
    /// <summary>这一份构建写出的当前格式版本。</summary>
    int CurrentVersion { get; }

    /// <summary>为一份历史头建立单遍编解码与迁移状态。</summary>
    /// <param name="header">已解析、尚未校验的物理头。</param>
    /// <returns>重建流。</returns>
    ISessionFormatRestore CreateRestore(SessionJsonValue header);

    /// <summary>编码一条当前头记录，不materialize 正文行。</summary>
    /// <param name="header">逻辑头。</param>
    /// <param name="inheritedEventCount">继承的事件切点。</param>
    /// <returns>物理行。</returns>
    SessionJsonValue EncodeHeader(SessionFormatHeader header, long inheritedEventCount);

    /// <summary>编码一条当前事件记录。</summary>
    /// <param name="event">事件。</param>
    /// <returns>物理行。</returns>
    SessionJsonValue EncodeEvent(SessionFormatEvent @event);

    /// <summary>判断一个失败是不是"格式边拒绝了这份内容"（政策拒绝，而不是数据损坏）。</summary>
    /// <param name="error">失败。</param>
    /// <returns>是政策拒绝。</returns>
    /// <remarks>
    /// <b>默认 <see langword="false"/>，而且这是刻意的。</b> 上游把它写成可选类型守卫：
    /// 不提供就是"什么都不算政策拒绝"。默认成"都算"会让每一份坏数据都被报成"请升级"。
    /// </remarks>
    bool IsUnsupportedMigrationError(Exception error) => false;
}

/// <summary>准备一次历史世代迁移的输入（上游 <c>PrepareJsonlMigrationOptions</c>）。</summary>
public sealed record PrepareJsonlMigrationOptions
{
    /// <summary>在准备返回之前、以及发布之前，各重校验一次相关源。</summary>
    public Func<Task>? ValidateRelatedSources { get; init; }

    /// <summary>后端解析器选中的不可变世代路径。</summary>
    public required string SourcePath { get; init; }

    /// <summary>从源文件名读出的版本，并已与它的头独立核对过。</summary>
    public required int SourceVersion { get; init; }

    /// <summary>同一个会话目录里 <c>CurrentVersion</c> 的规范文件名。</summary>
    public required string CurrentPath { get; init; }

    /// <summary>物理编码。</summary>
    public required JsonlCompression Compression { get; init; }

    /// <summary>格式适配器。</summary>
    public required IJsonlGenerationFormatAdapter Format { get; init; }

    /// <summary>在任何迁移写入之前校验选中的历史头身份。</summary>
    public Func<SessionJsonValue, Task>? ValidateHistoricalHeader { get; init; }

    /// <summary>在发布之前，于隔离环境里校验暂存文件。</summary>
    public required JsonlCurrentFileVerifier VerifyCurrentFile { get; init; }

    /// <summary>取消。</summary>
    public CancellationToken CancellationToken { get; init; }
}

/// <summary>与持久发布分开准备的当前逻辑状态（上游 <c>PreparedJsonlMigration</c>）。</summary>
public sealed class PreparedJsonlMigration
{
    private readonly Func<Task<JsonlPhysicalIdentity>> _publish;
    private Task<JsonlPhysicalIdentity>? _publication;

    /// <summary>构造。</summary>
    /// <param name="sourceIdentity">迁移时读到的源物理身份。</param>
    /// <param name="artifact">迁移出来的当前逻辑产物。</param>
    /// <param name="publish">一次性的发布动作。</param>
    public PreparedJsonlMigration(
        JsonlPhysicalIdentity sourceIdentity,
        SessionFormatArtifact artifact,
        Func<Task<JsonlPhysicalIdentity>> publish)
    {
        SourceIdentity = sourceIdentity;
        Artifact = artifact;
        _publish = publish;
    }

    /// <summary>迁移时读到的源物理身份。</summary>
    public JsonlPhysicalIdentity SourceIdentity { get; }

    /// <summary>迁移出来的当前逻辑产物。</summary>
    public SessionFormatArtifact Artifact { get; }

    /// <summary>编码、校验并独占发布一次；每次调用共享同一个成功或失败。</summary>
    /// <returns>发布出来的当前世代物理身份。</returns>
    /// <remarks>
    /// <b>备忘录是契约，不是优化。</b> 上游注释写着 "every call shares the same success
    /// or failure"：第二次调用必须拿到**同一个** Promise（本仓是同一个 Task），而不是
    /// 重跑一遍发布。重跑会在"第一次已经发布成功"之后撞上自己的目标，把成功翻成冲突；
    /// 也可能把一份已经写好的世代再写一遍。spec 里有一条专门断言两次
    /// <c>publish()</c> 返回同一个对象。
    /// </remarks>
    public Task<JsonlPhysicalIdentity> PublishAsync() => _publication ??= _publish();
}
