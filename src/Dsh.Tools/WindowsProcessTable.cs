using System.Globalization;
using System.Runtime.InteropServices;

namespace Dsh.Tools;

/// <summary>
/// Windows 进程表的真实 Win32 绑定（上游 <c>subprocess-local/src/windows-inspector.ts</c>
/// 的 <c>win32Bindings()</c> 那一半）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 形状差：上游用 koffi 的 <c>alloc</c> ＋ <c>encode</c>／<c>decode</c> 手工搬内存，
/// 本仓用 <see cref="StructLayoutAttribute"/> ＋ <c>ref</c> 参数让封送器直接管这块内存。</b>
/// 上游那手工分配是 koffi 的 FFI 形状逼出来的（koffi 的 struct 就是一块裸内存）；
/// C# 的封送器能把结构体直接映射到一块连续内存，<b>零 <c>unsafe</c>、零手工分配</b>——
/// 本仓 <c>Dsh.Session.Persistence.Jsonl</c> 的 <c>CreateSemaphoreW</c> 一族已证明
/// <c>DllImport</c> ＋ <see cref="nint"/> 句柄在零 <c>unsafe</c> 下可行。
/// </para>
/// <para>
/// <b>上游那两条「koffi 类型注册表要缓存」的顾虑在本仓不存在。</b> 上游的
/// <c>cachedStructs</c>／<c>cachedBindings</c> 是因为 koffi 的类型注册表是**进程全局**的，
/// 重复注册同名会炸；本仓的 <c>DllImport</c> 是编译期绑定，没有那层。
/// </para>
/// <para>
/// <b>失败处置与上游逐位一致。</b> 快照句柄无效 ⇒ <b>空表</b>（不抛）；
/// 进程句柄无效 ⇒ <b>身份读不到</b>（<see langword="null"/>，不抛）；
/// <c>GetProcessTimes</c> 失败 ⇒ 同样读不到；等待返回既不是
/// <see cref="WaitObject0"/> 也不是 <see cref="WaitTimeout"/> ⇒ 同样读不到。
/// <b>只有「真调不动」才抛</b>——那与上游 koffi 抛模块找不到同性质。
/// </para>
/// </remarks>
public static class WindowsProcessTable
{
    /// <summary>
    /// Toolhelp32 进程表行的 ABI 尺寸（x64 布局；<c>tlhelp32.h</c>）。
    /// </summary>
    /// <remarks>
    /// <b>568 是契约。</b> 上游在 koffi 那侧钉了同一条：
    /// <c>if (PROCESSENTRY32W.size !== 568) throw</c>。本仓把同一个数字写成常量，
    /// 并由 <see cref="EnsureProcessEntry32WLayout"/> 在每次真实调用前复核。
    /// <b>这个数字是 x64 布局的</b>——32 位下 <c>th32DefaultHeapID</c> 只有 4 字节，
    /// 整行是 556 而不是 568，与上游「pins the x64 layout」的注释同域。
    /// </remarks>
    public const int ProcessEntry32WSize = 568;

    /// <summary>只快照进程（不含线程、不含模块）。</summary>
    public const uint Th32CsSnapProcess = 0x00000002;

    /// <summary>受限的进程查询权限（<c>PROCESS_QUERY_LIMITED_INFORMATION</c>）。</summary>
    public const uint ProcessQueryLimitedInformation = 0x00001000;

    /// <summary>等待句柄的权限（<c>SYNCHRONIZE</c>）。</summary>
    public const uint Synchronize = 0x00100000;

    /// <summary>等待返回「对象已 signaled」——进程已经退出。</summary>
    public const uint WaitObject0 = 0x00000000;

    /// <summary>等待返回「超时」——进程仍在跑。</summary>
    public const uint WaitTimeout = 0x00000102;

    /// <summary>进程名在 Toolhelp32 行里的宽度（<c>MAX_PATH</c>）。</summary>
    public const int ExeFileNameLength = 260;

    /// <summary>
    /// 把创建时间的 <c>FILETIME</c> 折成上游那个启动身份字符串。
    /// </summary>
    /// <param name="high">创建时间的高 32 位。</param>
    /// <param name="low">创建时间的低 32 位。</param>
    /// <returns>形如 <c>"31291426:278276310"</c> 的十进制串。</returns>
    /// <remarks>
    /// <para>
    /// <b>顺序是 <c>high:low</c>，不是 <c>low:high</c>。</b> 上游是
    /// <c>`${record.dwHighDateTime}:${record.dwLowDateTime}</c>。
    /// </para>
    /// <para>
    /// <b>十进制、不补零。</b> 上游是 JS 的模板串，数字基十、无填充。
    /// 写成十六进制或补零都会让同一进程的两侧算出不同的启动身份，
    /// 而启动身份正是围住 PID 复用的那把锁。
    /// </para>
    /// </remarks>
    public static string FormatStarted(uint high, uint low) =>
        high.ToString(CultureInfo.InvariantCulture) + ":" + low.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// 枚举当前进程表。
    /// </summary>
    /// <returns>进程表里的（PID，父 PID）对。</returns>
    /// <exception cref="PlatformNotSupportedException">当前平台不是 Windows。</exception>
    public static IReadOnlyList<ProcessEntry> Snapshot()
    {
        EnsureWindows();
        return Snapshot(Kernel32ProcessBindings.Shared);
    }

    /// <summary>
    /// 读一个进程的创建身份与当前等待状态。
    /// </summary>
    /// <param name="pid">进程号。</param>
    /// <returns>读得到时是那个状态；读不到时是 <see langword="null"/>。</returns>
    /// <exception cref="PlatformNotSupportedException">当前平台不是 Windows。</exception>
    public static WindowsProcessState? ProcessState(int pid)
    {
        EnsureWindows();
        return ProcessState(Kernel32ProcessBindings.Shared, pid);
    }

    /// <summary>
    /// 枚举当前进程表（走可注入的 Win32 绑定）。
    /// </summary>
    /// <param name="bindings">Win32 绑定。</param>
    /// <returns>进程表里的（PID，父 PID）对。</returns>
    /// <remarks>
    /// <b>快照句柄无效 ⇒ 空表。</b> 上游的
    /// <c>if (isInvalidHandle(snapshot)) return []</c> 原样照搬：那是「没查到」，
    /// 不是「抛」。抛与不抛的区别在于——抛会被调用方读成「这次失败」，
    /// 而上游的读法是「表是空的」。
    /// </remarks>
    internal static IReadOnlyList<ProcessEntry> Snapshot(IWin32ProcessBindings bindings)
    {
        ArgumentNullException.ThrowIfNull(bindings);
        EnsureProcessEntry32WLayout();

        var snapshot = bindings.CreateToolhelp32Snapshot(Th32CsSnapProcess, 0);
        if (WindowsNativeHandle.IsInvalid(snapshot))
        {
            return [];
        }

        var entries = new List<ProcessEntry>();
        try
        {
            var entry = CreateEntry();
            var ok = bindings.Process32FirstW(snapshot, ref entry);
            while (ok)
            {
                entries.Add(new ProcessEntry((int)entry.Th32ProcessId, (int)entry.Th32ParentProcessId));
                ok = bindings.Process32NextW(snapshot, ref entry);
            }
        }
        finally
        {
            // 句柄一定要还回去：枚举失败也不能泄漏。
            _ = bindings.CloseHandle(snapshot);
        }

        return entries;
    }

    /// <summary>
    /// 读一个进程的创建身份与当前等待状态（走可注入的 Win32 绑定）。
    /// </summary>
    /// <param name="bindings">Win32 绑定。</param>
    /// <param name="pid">进程号。</param>
    /// <returns>读得到时是那个状态；读不到时是 <see langword="null"/>。</returns>
    /// <remarks>
    /// <para>
    /// <b>「读不到」是三态里的第三态。</b> 句柄打不开、创建时间读不出来、等待返回意外值，
    /// 三者都给 <see langword="null"/>——<b>不是空身份、也不是 <c>active=false</c></b>。
    /// 空身份会让「漏检」与「缺席」变成同一件事，
    /// <c>active=false</c> 会让「已经退出」与「读不到」变成同一件事。
    /// </para>
    /// <para>
    /// <b><c>active</c> 的方向是「仍在跑」。</b> 零超时等待返回
    /// <see cref="WaitTimeout"/> 才说明进程还在跑；返回 <see cref="WaitObject0"/>
    /// 说明它已经退出了。
    /// </para>
    /// </remarks>
    internal static WindowsProcessState? ProcessState(IWin32ProcessBindings bindings, int pid)
    {
        ArgumentNullException.ThrowIfNull(bindings);
        EnsureProcessEntry32WLayout();

        var handle = bindings.OpenProcess(
            ProcessQueryLimitedInformation | Synchronize,
            inheritHandle: false,
            (uint)pid);
        if (WindowsNativeHandle.IsInvalid(handle))
        {
            return null;
        }

        try
        {
            if (!bindings.GetProcessTimes(handle, out var creation, out _, out _, out _))
            {
                return null;
            }

            var wait = bindings.WaitForSingleObject(handle, 0);
            if (wait != WaitObject0 && wait != WaitTimeout)
            {
                return null;
            }

            return new WindowsProcessState(
                FormatStarted(creation.DwHighDateTime, creation.DwLowDateTime),
                Active: wait == WaitTimeout);
        }
        finally
        {
            // 句柄一定要还回去：读失败也不能泄漏。
            _ = bindings.CloseHandle(handle);
        }
    }

    /// <summary>
    /// 造一行待填的 Toolhelp32 进程表行。
    /// </summary>
    /// <returns>填好 <c>dwSize</c>、进程名数组已备好的那一行。</returns>
    /// <remarks>
    /// <b><c>dwSize</c> 必填。</b> Win32 要求它等于结构体尺寸，否则
    /// <c>Process32FirstW</c> 直接失败（实测错误码 24 <c>ERROR_INSUFFICIENT_BUFFER</c>），
    /// 而那会让枚举「静默返回空表」——读起来像「这张表是空的」。
    /// </remarks>
    internal static ProcessEntry32W CreateEntry() => new()
    {
        DwSize = ProcessEntry32WSize,
    };

    /// <summary>
    /// 复核 Toolhelp32 进程表行的 ABI 布局。
    /// </summary>
    /// <exception cref="PlatformNotSupportedException">运行时算出的尺寸与 <see cref="ProcessEntry32WSize"/> 不符。</exception>
    /// <remarks>
    /// <b>与上游那条守卫同形。</b> 上游是
    /// <c>if (PROCESSENTRY32W.size !== 568) throw new Error(...)</c>。
    /// 它防的是「运行时的封送布局与 Windows 头文件对不上」——
    /// 那会让每一行读出来的 PID／父 PID 都是垃圾，而且<strong>不报错</strong>。
    /// </remarks>
    internal static void EnsureProcessEntry32WLayout() =>
        EnsureProcessEntry32WLayout(Marshal.SizeOf<ProcessEntry32W>());

    /// <summary>
    /// 复核 Toolhelp32 进程表行的 ABI 布局（把运行时算出的尺寸作为参数）。
    /// </summary>
    /// <param name="runtimeSize">运行时按当前封送布局算出的结构体尺寸。</param>
    /// <exception cref="PlatformNotSupportedException">该尺寸与 <see cref="ProcessEntry32WSize"/> 不符。</exception>
    /// <remarks>
    /// <para>
    /// <b>为什么把尺寸做成参数。</b> 「守卫会抛」这件事必须<strong>可判</strong>，
    /// 而在真实运行里它几乎永远不抛（布局是对的）——不开口子就只剩注释自证。
    /// 这个参数化的守卫<strong>是生产真正用的那一个</strong>：
    /// 无参那个重载只是把 <c>Marshal.SizeOf</c> 的结果递进来。
    /// </para>
    /// <para>
    /// <b>⚠️ 形状差：上游那个 <c>568</c> 是 koffi 算出来的<strong>运行时</strong>值。</b>
    /// 上游的守卫是「koffi 算的尺寸 vs Windows 头文件说的 568」；
    /// 本仓的 <see cref="ProcessEntry32WSize"/> 就是「Windows 头文件说的 568」，
    /// 运行时算出的那个值经由参数递进来——两边角色一样。
    /// </para>
    /// </remarks>
    internal static void EnsureProcessEntry32WLayout(int runtimeSize)
    {
        if (runtimeSize != ProcessEntry32WSize)
        {
            throw new PlatformNotSupportedException(
                $"PROCESSENTRY32W layout mismatch: the runtime computed {runtimeSize}, the Windows headers say {ProcessEntry32WSize}");
        }
    }

    private static void EnsureWindows()
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("the Windows process table is a Win32 facility");
        }
    }
}

/// <summary>
/// 一行 Toolhelp32 进程表记录（上游 koffi 的 <c>PROCESSENTRY32W</c>）。
/// </summary>
/// <remarks>
/// <b>字段顺序与类型就是 ABI。</b> 换成别的顺序，<see cref="Marshal.SizeOf{T}"/>
/// 仍可能算出 568，但读出来的每一行都是垃圾——而且不报错。
/// <b>进程名那一段本仓不读</b>（上游也只取 PID 与父 PID），
/// 但它必须占着那 520 字节，否则整行尺寸就不对了。
/// </remarks>
[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
internal struct ProcessEntry32W
{
    /// <summary>本结构体自身的尺寸（<c>dwSize</c>）。</summary>
    public uint DwSize;

    /// <summary>引用计数（<c>cntUsage</c>）。</summary>
    public uint CntUsage;

    /// <summary>进程号（<c>th32ProcessID</c>）。</summary>
    public uint Th32ProcessId;

    /// <summary>默认堆的句柄（<c>th32DefaultHeapID</c>）；x64 下占 8 字节。</summary>
    public IntPtr Th32DefaultHeapId;

    /// <summary>模块 ID（<c>th32ModuleID</c>）。</summary>
    public uint Th32ModuleId;

    /// <summary>线程数（<c>cntThreads</c>）。</summary>
    public uint CntThreads;

    /// <summary>父进程号（<c>th32ParentProcessID</c>）。</summary>
    public uint Th32ParentProcessId;

    /// <summary>优先级类基准（<c>pcPriClassBase</c>）。</summary>
    public int PcPriClassBase;

    /// <summary>标志位（<c>dwFlags</c>）。</summary>
    public uint DwFlags;

    /// <summary>进程名（<c>szExeFile</c>），固定 260 个宽字符。</summary>
    [MarshalAs(UnmanagedType.ByValArray, SizeConst = WindowsProcessTable.ExeFileNameLength)]
    public char[] SzExeFile;

    /// <summary>造一行空的进程表记录（进程名数组已按 ABI 宽度备好）。</summary>
    public ProcessEntry32W() =>
        SzExeFile = new char[WindowsProcessTable.ExeFileNameLength];
}

/// <summary>Win32 的 <c>FILETIME</c>：一个 64 位时间戳的两半（<c>minwinbase.h</c>）。</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct WindowsFileTime
{
    /// <summary>低 32 位（<c>dwLowDateTime</c>）。</summary>
    public uint DwLowDateTime;

    /// <summary>高 32 位（<c>dwHighDateTime</c>）。</summary>
    public uint DwHighDateTime;
}

/// <summary>
/// Windows 进程检查器用到的每一条 Win32 调用（上游的 <c>Win32Bindings</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 可见性形状差：上游这个接口是模块私有的，而且上游<b>没有</b>针对它的判据。</b>
/// 本仓把它做成 <c>internal</c> ＋ <c>InternalsVisibleTo</c>，是为了让
/// 「读不到时怎么办」这一族语义<strong>可判</strong>——真实调用里「快照句柄无效」
/// 这一分支几乎不可达（上游自己的注释就说它 <c>not producible through the public API</c>），
/// 不开口子就永远只能靠注释自证。
/// </para>
/// <para>
/// <b>这层不是为测试后开的缝。</b> 它是上游本来就有的那一层（koffi 的绑定表），
/// 本仓只是把它从「模块私有」放宽到「判据可见」。
/// </para>
/// </remarks>
internal interface IWin32ProcessBindings
{
    /// <summary>拍一张进程表快照（<c>CreateToolhelp32Snapshot</c>）。</summary>
    /// <param name="flags">快照标志。</param>
    /// <param name="processId">进程号；0 表示全部。</param>
    /// <returns>快照句柄。</returns>
    nint CreateToolhelp32Snapshot(uint flags, uint processId);

    /// <summary>取快照的第一行（<c>Process32FirstW</c>）。</summary>
    /// <param name="snapshot">快照句柄。</param>
    /// <param name="entry">待填的那一行。</param>
    /// <returns>取到了就有行。</returns>
    bool Process32FirstW(nint snapshot, ref ProcessEntry32W entry);

    /// <summary>取快照的下一行（<c>Process32NextW</c>）。</summary>
    /// <param name="snapshot">快照句柄。</param>
    /// <param name="entry">待填的那一行。</param>
    /// <returns>取到了就有行。</returns>
    bool Process32NextW(nint snapshot, ref ProcessEntry32W entry);

    /// <summary>打开一个进程（<c>OpenProcess</c>）。</summary>
    /// <param name="access">访问掩码。</param>
    /// <param name="inheritHandle">句柄是否可继承。</param>
    /// <param name="pid">进程号。</param>
    /// <returns>进程句柄。</returns>
    nint OpenProcess(uint access, bool inheritHandle, uint pid);

    /// <summary>读进程的四个时间戳（<c>GetProcessTimes</c>）。</summary>
    /// <param name="process">进程句柄。</param>
    /// <param name="creation">创建时间。</param>
    /// <param name="exit">退出时间。</param>
    /// <param name="kernel">内核态时间。</param>
    /// <param name="user">用户态时间。</param>
    /// <returns>读到了就是 <see langword="true"/>。</returns>
    bool GetProcessTimes(
        nint process,
        out WindowsFileTime creation,
        out WindowsFileTime exit,
        out WindowsFileTime kernel,
        out WindowsFileTime user);

    /// <summary>等一个句柄（<c>WaitForSingleObject</c>）。</summary>
    /// <param name="handle">句柄。</param>
    /// <param name="milliseconds">等多久；0 表示只看一眼。</param>
    /// <returns>等待结果。</returns>
    uint WaitForSingleObject(nint handle, uint milliseconds);

    /// <summary>关掉一个句柄（<c>CloseHandle</c>）。</summary>
    /// <param name="handle">句柄。</param>
    /// <returns>关掉了就是 <see langword="true"/>。</returns>
    bool CloseHandle(nint handle);
}

/// <summary>真的那套 Win32 绑定（上游的 <c>win32Bindings()</c>）。</summary>
internal sealed class Kernel32ProcessBindings : IWin32ProcessBindings
{
    /// <summary>共享的那一套。</summary>
    public static readonly Kernel32ProcessBindings Shared = new();

    /// <inheritdoc />
    public nint CreateToolhelp32Snapshot(uint flags, uint processId) =>
        CreateToolhelp32SnapshotNative(flags, processId);

    /// <inheritdoc />
    public bool Process32FirstW(nint snapshot, ref ProcessEntry32W entry) =>
        Process32FirstWNative(snapshot, ref entry);

    /// <inheritdoc />
    public bool Process32NextW(nint snapshot, ref ProcessEntry32W entry) =>
        Process32NextWNative(snapshot, ref entry);

    /// <inheritdoc />
    public nint OpenProcess(uint access, bool inheritHandle, uint pid) =>
        OpenProcessNative(access, inheritHandle, pid);

    /// <inheritdoc />
    public bool GetProcessTimes(
        nint process,
        out WindowsFileTime creation,
        out WindowsFileTime exit,
        out WindowsFileTime kernel,
        out WindowsFileTime user) =>
        GetProcessTimesNative(process, out creation, out exit, out kernel, out user);

    /// <inheritdoc />
    public uint WaitForSingleObject(nint handle, uint milliseconds) =>
        WaitForSingleObjectNative(handle, milliseconds);

    /// <inheritdoc />
    public bool CloseHandle(nint handle) => CloseHandleNative(handle);

    // ⚠️ `EntryPoint` 必须显式给：本仓的 C# 方法名带了 `Native` 后缀（为了不与接口成员
    //    重名），而 `DllImport` 默认拿**方法名**当导出名——不给就会去 kernel32 里找
    //    一个叫 `CreateToolhelp32SnapshotNative` 的导出，然后抛 `EntryPointNotFoundException`。
    //    那个错会一路冒到调用方，看起来像「Windows 上没有这个 API」。
    [DllImport("kernel32.dll", SetLastError = true, EntryPoint = "CreateToolhelp32Snapshot")]
    private static extern nint CreateToolhelp32SnapshotNative(uint flags, uint processId);

    [DllImport("kernel32.dll", SetLastError = true, EntryPoint = "Process32FirstW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32FirstWNative(nint snapshot, ref ProcessEntry32W entry);

    [DllImport("kernel32.dll", SetLastError = true, EntryPoint = "Process32NextW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32NextWNative(nint snapshot, ref ProcessEntry32W entry);

    [DllImport("kernel32.dll", SetLastError = true, EntryPoint = "OpenProcess")]
    private static extern nint OpenProcessNative(
        uint access,
        [MarshalAs(UnmanagedType.Bool)] bool inheritHandle,
        uint pid);

    [DllImport("kernel32.dll", SetLastError = true, EntryPoint = "GetProcessTimes")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessTimesNative(
        nint process,
        out WindowsFileTime creation,
        out WindowsFileTime exit,
        out WindowsFileTime kernel,
        out WindowsFileTime user);

    [DllImport("kernel32.dll", SetLastError = true, EntryPoint = "WaitForSingleObject")]
    private static extern uint WaitForSingleObjectNative(nint handle, uint milliseconds);

    [DllImport("kernel32.dll", SetLastError = true, EntryPoint = "CloseHandle")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandleNative(nint handle);
}
