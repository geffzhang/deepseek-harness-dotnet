namespace Dsh.Tools;

/// <summary>
/// Linux 一次性引导用的 <c>execve</c> 与描述符绑定（上游
/// <c>subprocess-local/src/linux-execve.ts</c> 的 <c>loadLinuxExecve</c> 的<strong>决策</strong>半边）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 本片只落<strong>决策</strong>，不落 libc 绑定。</b> 上游经 koffi 加载 <c>execve</c>／<c>fcntl</c>
/// 两个符号；本仓没有 koffi，也不该为它引 P/Invoke（<c>execve</c> 会替换进程映像，在 .NET 里根本
/// 不能用）。所以这里把两个原生调用做成注入缝，落的是<strong>它们之间那段纯逻辑</strong>：
/// 逐 fd 清 <c>FD_CLOEXEC</c>、拼 <c>argv</c>／<c>envp</c>、把 errno 折成 Node 形状的错误。
/// </para>
/// <para>
/// <b>⚠️ 为什么要清 <c>FD_CLOEXEC</c>。</b> <c>execve</c> 成功会替换进程映像，标了 cloexec 的
/// 描述符<strong>会被内核关掉</strong>。标准三件套（0／1／2）与可选的 fd 7 控制通道必须活到新映像里，
/// 所以执行前要逐个把 cloexec 位清掉。漏掉一个，新进程就少一条继承来的管道——表现是「子进程的输出
/// 忽然没了」，而没有任何报错。
/// </para>
/// <para>
/// <b>⚠️ 任何一次 fcntl 失败都必须<strong>不调 execve</strong>。</b> 清不掉 cloexec 就意味着那条流
/// 注定丢失；此时替换进程映像是不可撤销的（失败也没法回退），所以宁可当场抛错。这是本片三条判据里
/// 两条的全部内容。
/// </para>
/// </remarks>
public static class LinuxExecveBinding
{
    /// <summary>标准三件套（stdin／stdout／stderr）。</summary>
    public static readonly int[] StandardFileDescriptors = [0, 1, 2];

    /// <summary>控制通道的描述符号（上游 <c>SUBPROCESS_CONTROL_FD = 7</c>）。</summary>
    public const int ControlFileDescriptor = 7;

    /// <summary><c>F_GETFD</c>（上游同名常量）。</summary>
    public const int GetFileDescriptorFlags = 1;

    /// <summary><c>F_SETFD</c>（上游同名常量）。</summary>
    public const int SetFileDescriptorFlags = 2;

    /// <summary><c>FD_CLOEXEC</c>（上游同名常量）。</summary>
    public const int CloseOnExec = 1;

    /// <summary>
    /// 执行一次 <c>execve</c>：先从每个描述符上清掉 <c>FD_CLOEXEC</c>，再调原生调用。
    /// </summary>
    /// <param name="file">要执行的映像路径。</param>
    /// <param name="argv">参数（<strong>不含</strong>结尾的 null；本方法负责补）。</param>
    /// <param name="environment">环境（本方法负责折成 <c>key=value</c> 并补结尾 null）。</param>
    /// <param name="control">是否带控制通道（<c>pipe</c> 时多清一个 fd 7）。</param>
    /// <param name="seams">两个原生调用的注入缝。</param>
    /// <exception cref="LinuxExecveException">
    /// 读标志或清标志失败。此时<strong>绝不会</strong>调 <paramref name="seams"/> 的 <c>Execve</c>。
    /// </exception>
    /// <exception cref="ArgumentNullException">任一引用参数为 <see langword="null"/>。</exception>
    public static void Execute(
        string file,
        IReadOnlyList<string> argv,
        IReadOnlyDictionary<string, string> environment,
        bool control,
        LinuxExecveSeams seams)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(argv);
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(seams);

        var descriptors = control
            ? [.. StandardFileDescriptors, ControlFileDescriptor]
            : StandardFileDescriptors;

        foreach (var descriptor in descriptors)
        {
            var flags = seams.Fcntl(descriptor, GetFileDescriptorFlags, 0);
            if (flags == -1)
            {
                throw NodeError(seams.Errno(), "fcntl", null);
            }

            // 已经是 0 就不用清（上游 `if ((flags & FD_CLOEXEC) === 0) continue`）。
            if ((flags & CloseOnExec) == 0)
            {
                continue;
            }

            if (seams.Fcntl(descriptor, SetFileDescriptorFlags, flags & ~CloseOnExec) == -1)
            {
                throw NodeError(seams.Errno(), "fcntl", null);
            }
        }

        // argv 与 envp 都要补结尾的 null（C 的约定）。
        var nativeArgv = new List<string?>(argv.Count + 1);
        foreach (var argument in argv)
        {
            nativeArgv.Add(argument);
        }

        nativeArgv.Add(null);

        var nativeEnvironment = new List<string?>(environment.Count + 1);
        foreach (var (key, value) in environment)
        {
            nativeEnvironment.Add(key + "=" + value);
        }

        nativeEnvironment.Add(null);

        _ = seams.Execve(file, nativeArgv, nativeEnvironment);
    }

    /// <summary>
    /// 把 errno 折成 Node 形状的错误（上游 <c>systemError</c>）。
    /// </summary>
    /// <param name="errno">正的 errno（C 的约定）。</param>
    /// <param name="syscall">系统调用名。</param>
    /// <param name="path">出错的路径；<see langword="null"/> 表示不挂。</param>
    /// <returns>带 <c>code</c>／<c>errno</c>／<c>syscall</c>（与可选 <c>path</c>）的错误。</returns>
    /// <remarks>
    /// <b>⚠️ <c>errno</c> 要取负。</b> Node 的约定是「<c>errno</c> 是 libuv 那个负数」（<c>-ENOENT</c>
    /// 就是 <c>-2</c>），而 C 的 <c>errno</c> 是正的。上游那句 <c>const uvError = -errno</c> 就是这条。
    /// 判据逐位钉 <c>errno: -2</c>／<c>-9</c>／<c>-5</c>。
    /// </remarks>
    public static LinuxExecveException NodeError(int errno, string syscall, string? path)
    {
        ArgumentNullException.ThrowIfNull(syscall);

        var uvError = -errno;
        var code = ErrnoNames.TryGetValue(errno, out var name) ? name : "UNKNOWN";
        var detail = ErrnoDetails.TryGetValue(errno, out var text) ? text : "unknown error";
        var subject = path is null ? syscall : $"{syscall} '{path}'";

        return new LinuxExecveException(
            $"{code}: {detail}, {subject}",
            code,
            uvError,
            syscall,
            path);
    }

    /// <summary>
    /// 本仓用到的 errno 名（Node <c>getSystemErrorName</c> 的<strong>子集</strong>）。
    /// </summary>
    /// <remarks>
    /// <b>⚠️ 这是子集，不是全表。</b> 覆盖判据实际用到的那几个（<c>ENOENT</c>／<c>EBADF</c>／<c>EIO</c>）
    /// 与 <c>execve</c>／<c>fcntl</c> 最常见的几个失败码（<c>EACCES</c>／<c>ENOMEM</c>／<c>EINVAL</c>）。
    /// 认不出的给 <c>UNKNOWN</c> <strong>而不是猜一个名字</strong>——猜错会把一个真实故障标成另一个
    /// 故障的码，比不认识更坏。将来要补全表，是加法。
    /// </remarks>
    private static readonly Dictionary<int, string> ErrnoNames = new()
    {
        [1] = "EPERM",
        [2] = "ENOENT",
        [5] = "EIO",
        [9] = "EBADF",
        [12] = "ENOMEM",
        [13] = "EACCES",
        [22] = "EINVAL",
    };

    private static readonly Dictionary<int, string> ErrnoDetails = new()
    {
        [1] = "operation not permitted",
        [2] = "no such file or directory",
        [5] = "i/o error",
        [9] = "bad file descriptor",
        [12] = "out of memory",
        [13] = "permission denied",
        [22] = "invalid argument",
    };
}

/// <summary>
/// <see cref="LinuxExecveBinding.Execute"/> 会碰到的三个原生动作。
/// </summary>
/// <remarks>
/// <b>⚠️ 这三个本来就是分开的外部调用。</b> 上游 <c>loadLinuxExecve</c> 里 <c>nativeFcntl</c> 与
/// <c>nativeExecve</c> 是两个 koffi 符号、<c>koffi.errno()</c> 是第三个查询；判据正是把它们逐个
/// 脚本化（<c>nativeFcntl.mock.calls</c> 逐位对）。本仓把它们收成一个注入对象，观察面不变。
/// </remarks>
public sealed class LinuxExecveSeams
{
    /// <summary><c>fcntl(fd, command, argument)</c>；返回 -1 表示失败。</summary>
    public required Func<int, int, int, int> Fcntl { get; init; }

    /// <summary><c>execve(file, argv, envp)</c>；成功时永不返回（上游声明 <c>never</c>）。</summary>
    public required Func<string, IReadOnlyList<string?>, IReadOnlyList<string?>, int> Execve { get; init; }

    /// <summary>读最近一次失败的 errno（上游 <c>koffi.errno()</c>）。</summary>
    public required Func<int> Errno { get; init; }
}

/// <summary>一次 <c>execve</c>／<c>fcntl</c> 失败（上游那个 Node 形状的 <c>Error</c>）。</summary>
public sealed class LinuxExecveException : Exception
{
    /// <summary>造一个失败。</summary>
    /// <param name="message">完整消息（含 <c>code: detail, syscall</c>）。</param>
    /// <param name="code">POSIX 风格码。</param>
    /// <param name="errno">libuv 约定的<strong>负</strong> errno。</param>
    /// <param name="syscall">系统调用名。</param>
    /// <param name="path">出错的路径；可空。</param>
    public LinuxExecveException(string message, string code, int errno, string syscall, string? path)
        : base(message)
    {
        Code = code;
        Errno = errno;
        Syscall = syscall;
        Path = path;
    }

    /// <summary>POSIX 风格码（<c>ENOENT</c> 之类）。</summary>
    public string Code { get; }

    /// <summary>libuv 约定的负 errno（<c>ENOENT</c> 是 <c>-2</c>）。</summary>
    public int Errno { get; }

    /// <summary>系统调用名。</summary>
    public string Syscall { get; }

    /// <summary>出错的路径；没有就是 <see langword="null"/>。</summary>
    public string? Path { get; }
}
