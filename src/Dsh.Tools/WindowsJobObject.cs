using System.Runtime.InteropServices;

namespace Dsh.Tools;

/// <summary>
/// Windows Job 对象的三条真实 Win32 绑定与「当前 token 支持 Job 吗」的探测
/// （上游 <c>win32-process/src/process.ts</c> 的 <c>createKillOnCloseJob</c> 与
/// <c>probeCurrentTokenJobSupport</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 探测就三步，任一步失败都要抛。</b> 上游 <c>probeCurrentTokenJobSupport</c> 是
/// <c>createKillOnCloseJob(api)</c> ＋ <c>closeHandleChecked(api, job, 'current-token Job capability probe')</c>：
/// 建一个 Job、给它设 <c>JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE</c>、关掉。任何一步失败说明
/// 「这个 token 现在装不出一个能连带杀进程的 Job」——那正是探测要回答的问题，所以要抛。
/// </para>
/// <para>
/// <b>⚠️ 为什么探测要真建一个 Job 再关掉。</b> <c>CreateJobObjectW</c> 成功只说明「能建」；
/// 真正会失败的是 <c>SetInformationJobObject</c>——当本进程已经在一个带
/// <c>JOB_OBJECT_LIMIT_BREAKAWAY_OK</c> 之外限制的外层 Job 里时，设不上这个限额。只建不设会
/// 报「支持」然后在实际 spawn 时才失败，那时调用方已经在等输出了。**这也是 §489 那条
/// 「每次 spawn 都重查」的物理原因**：外层 Job 的处境可能在运行中改变。
/// </para>
/// <para>
/// <b>⚠️ <c>JOBOBJECT_EXTENDED_LIMIT_INFORMATION</c> 是 144 字节，不是随手写的。</b>
/// 实测把它写成 160 会让 <c>SetInformationJobObject</c> 返回 <c>ERROR_BAD_LENGTH</c>(24)——
/// 而那个错看起来像「这个 Job 不接受这个限额」，很容易被误读成「不支持」。布局是：
/// <c>BASIC_LIMIT_INFORMATION</c>(64) ＋ <c>IO_COUNTERS</c>(48) ＋ 4×<see cref="nuint"/>(32)。
/// </para>
/// </remarks>
public static class WindowsJobObject
{
    /// <summary><c>JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE</c>（上游同名常量）。</summary>
    public const uint KillOnJobClose = 0x0000_2000;

    /// <summary><c>JobObjectExtendedLimitInformation</c> 的信息类号（上游同名常量）。</summary>
    public const int ExtendedLimitInformationClass = 9;

    /// <summary><c>JOBOBJECT_EXTENDED_LIMIT_INFORMATION</c> 的字节数（x64）。</summary>
    /// <remarks>
    /// <b>144 是契约。</b> 上游 <c>JOBOBJECT_EXTENDED_LIMIT_SIZE = 144</c>，实测本机
    /// <c>Marshal.SizeOf</c> 也是 144（写错成 160 时 <c>SetInformationJobObject</c> 报 24）。
    /// </remarks>
    public const int ExtendedLimitSize = 144;

    /// <summary><c>BasicLimitInformation.LimitFlags</c> 的字节偏移（上游同名常量 = 16）。</summary>
    public const int ExtendedLimitFlagsOffset = 16;

    /// <summary>
    /// 探当前 token 能不能装出一个 kill-on-close 的 Job。
    /// </summary>
    /// <param name="bindings">Win32 绑定；<see langword="null"/> 用真实的 kernel32。</param>
    /// <exception cref="WindowsJobObjectException">三步之一失败。</exception>
    public static void ProbeCurrentTokenJobSupport(IWin32JobBindings? bindings = null)
    {
        var api = bindings ?? Kernel32JobBindings.Shared;

        var job = api.CreateJobObjectW(nint.Zero, nint.Zero);
        if (WindowsNativeHandle.IsInvalid(job))
        {
            throw new WindowsJobObjectException(
                $"CreateJobObjectW failed: {api.LastError()}",
                "CreateJobObjectW",
                api.LastError());
        }

        var information = new ExtendedLimitInformation
        {
            BasicLimitInformation = { LimitFlags = KillOnJobClose },
        };

        if (!api.SetInformationJobObject(job, ExtendedLimitInformationClass, ref information, ExtendedLimitSize))
        {
            // ⚠️ 先读 lastError 再关句柄：CloseHandle 会覆写它。
            var error = api.LastError();
            _ = api.CloseHandle(job);
            throw new WindowsJobObjectException(
                $"SetInformationJobObject failed: {error}",
                "SetInformationJobObject",
                error);
        }

        if (!api.CloseHandle(job))
        {
            throw new WindowsJobObjectException(
                $"CloseHandle failed while releasing the capability probe Job: {api.LastError()}",
                "CloseHandle",
                api.LastError());
        }
    }

    /// <summary>
    /// 复核 <see cref="ExtendedLimitInformation"/> 的 ABI 布局。
    /// </summary>
    /// <param name="actualSize">运行时算出的尺寸。</param>
    /// <exception cref="PlatformNotSupportedException">尺寸与 <see cref="ExtendedLimitSize"/> 不符。</exception>
    /// <remarks>
    /// <b>与 §491 的 <c>EnsureProcessEntry32WLayout</c> 同形：这是一道会抛的守卫，不是注释。</b>
    /// 布局偏了会让 <c>SetInformationJobObject</c> 返回 <c>ERROR_BAD_LENGTH</c>，而那个错
    /// 看起来像「不支持」——比不报错更坏。
    /// </remarks>
    internal static void EnsureExtendedLimitLayout(int actualSize)
    {
        if (actualSize != ExtendedLimitSize)
        {
            throw new PlatformNotSupportedException(
                $"JOBOBJECT_EXTENDED_LIMIT_INFORMATION layout mismatch: the runtime computed {actualSize}, the Windows headers say {ExtendedLimitSize}");
        }
    }
}

/// <summary>
/// Job 对象的三条 Win32 动作（上游 <c>Win32ProcessBindings</c> 里与 Job 相关的那三个）。
/// </summary>
/// <remarks>
/// <b>⚠️ 与 <see cref="IWin32ProcessBindings"/> 分开，不是拆得碎。</b> 那一边管进程表（Toolhelp32）；
/// 这一边管 Job 对象。上游把它们放在同一个 <c>Win32ProcessBindings</c> 里是因为 koffi 一次把
/// libc 的符号全加载进来；本仓按「谁用哪几个」分，于是 Job 探测不必依赖进程表那一整套。
/// </remarks>
public interface IWin32JobBindings
{
    /// <summary>建一个匿名 Job（<c>CreateJobObjectW</c>）。</summary>
    /// <param name="attributes">安全属性；<see cref="nint.Zero"/> 表示默认。</param>
    /// <param name="name">名字；<see cref="nint.Zero"/> 表示匿名。</param>
    /// <returns>Job 句柄；失败时无效。</returns>
    nint CreateJobObjectW(nint attributes, nint name);

    /// <summary>给 Job 设信息（<c>SetInformationJobObject</c>）。</summary>
    /// <param name="job">Job 句柄。</param>
    /// <param name="informationClass">信息类号。</param>
    /// <param name="information">扩展限额记录。</param>
    /// <param name="length">记录字节数。</param>
    /// <returns>成功为 <see langword="true"/>。</returns>
    bool SetInformationJobObject(
        nint job,
        int informationClass,
        ref ExtendedLimitInformation information,
        int length);

    /// <summary>关一个句柄（<c>CloseHandle</c>）。</summary>
    /// <param name="handle">句柄。</param>
    /// <returns>关掉了就是 <see langword="true"/>。</returns>
    bool CloseHandle(nint handle);

    /// <summary>读最近一次 Win32 错误码（<c>GetLastError</c>）。</summary>
    /// <returns>错误码。</returns>
    int LastError();
}

/// <summary>真的那套 Job 绑定（走 kernel32）。</summary>
internal sealed class Kernel32JobBindings : IWin32JobBindings
{
    /// <summary>共享的那一套。</summary>
    public static readonly Kernel32JobBindings Shared = new();

    /// <inheritdoc />
    public nint CreateJobObjectW(nint attributes, nint name) =>
        CreateJobObjectWNative(attributes, name);

    /// <inheritdoc />
    public bool SetInformationJobObject(
        nint job,
        int informationClass,
        ref ExtendedLimitInformation information,
        int length) =>
        SetInformationJobObjectNative(job, informationClass, ref information, (uint)length);

    /// <inheritdoc />
    public bool CloseHandle(nint handle) => CloseHandleNative(handle);

    /// <inheritdoc />
    public int LastError() => Marshal.GetLastWin32Error();

    // ⚠️ `EntryPoint` 必须显式给（§491 同款坑）：方法名带 `Native` 后缀，而 DllImport
    //    默认拿方法名当导出名。
    [DllImport("kernel32.dll", SetLastError = true, EntryPoint = "CreateJobObjectW")]
    private static extern nint CreateJobObjectWNative(nint attributes, nint name);

    [DllImport("kernel32.dll", SetLastError = true, EntryPoint = "SetInformationJobObject")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetInformationJobObjectNative(
        nint job,
        int informationClass,
        ref ExtendedLimitInformation information,
        uint length);

    [DllImport("kernel32.dll", SetLastError = true, EntryPoint = "CloseHandle")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandleNative(nint handle);
}

/// <summary>
/// <c>JOBOBJECT_EXTENDED_LIMIT_INFORMATION</c>（x64 共 144 字节）。
/// </summary>
/// <remarks>
/// <b>⚠️ 每个字段的类型与顺序都不能动。</b> 布局是
/// <c>BASIC_LIMIT_INFORMATION</c>(64) ＋ <c>IO_COUNTERS</c>(48) ＋ 四个 <see cref="nuint"/>(32)。
/// 把某个 <c>uint</c> 写成 <c>long</c> 会让整个记录胀到 160，而 <c>SetInformationJobObject</c>
/// 会返回 <c>ERROR_BAD_LENGTH</c>(24)——本片首版就是这样，探针实测抓出来的。
/// </remarks>
[StructLayout(LayoutKind.Sequential)]
public struct ExtendedLimitInformation
{
    /// <summary>基本限额。</summary>
    public BasicLimitInformation BasicLimitInformation;

    /// <summary>I/O 计数。</summary>
    public IoCounters IoInfo;

    /// <summary>每进程提交内存上限。</summary>
    public nuint ProcessMemoryLimit;

    /// <summary>整 Job 提交内存上限。</summary>
    public nuint JobMemoryLimit;

    /// <summary>每进程峰值提交内存。</summary>
    public nuint PeakProcessMemoryUsed;

    /// <summary>整 Job 峰值提交内存。</summary>
    public nuint PeakJobMemoryUsed;
}

/// <summary><c>JOBOBJECT_BASIC_LIMIT_INFORMATION</c>（x64 共 64 字节）。</summary>
[StructLayout(LayoutKind.Sequential)]
public struct BasicLimitInformation
{
    /// <summary>每进程用户态时间上限。</summary>
    public long PerProcessUserTimeLimit;

    /// <summary>整 Job 用户态时间上限。</summary>
    public long PerJobUserTimeLimit;

    /// <summary>限额标志位（<c>JOB_OBJECT_LIMIT_*</c> 的组合）。</summary>
    public uint LimitFlags;

    /// <summary>最小工作集。</summary>
    public nuint MinimumWorkingSetSize;

    /// <summary>最大工作集。</summary>
    public nuint MaximumWorkingSetSize;

    /// <summary>活动进程数上限。</summary>
    public uint ActiveProcessLimit;

    /// <summary>处理器亲和掩码。</summary>
    public nuint Affinity;

    /// <summary>优先级类。</summary>
    public uint PriorityClass;

    /// <summary>调度类。</summary>
    public uint SchedulingClass;
}

/// <summary><c>IO_COUNTERS</c>（共 48 字节）。</summary>
[StructLayout(LayoutKind.Sequential)]
public struct IoCounters
{
    /// <summary>读操作次数。</summary>
    public ulong ReadOperationCount;

    /// <summary>写操作次数。</summary>
    public ulong WriteOperationCount;

    /// <summary>其它操作次数。</summary>
    public ulong OtherOperationCount;

    /// <summary>读传输字节数。</summary>
    public ulong ReadTransferCount;

    /// <summary>写传输字节数。</summary>
    public ulong WriteTransferCount;

    /// <summary>其它传输字节数。</summary>
    public ulong OtherTransferCount;
}

/// <summary>一次 Job 探测失败（上游那个 <c>Win32Error</c>）。</summary>
public sealed class WindowsJobObjectException : Exception
{
    /// <summary>造一个失败。</summary>
    /// <param name="message">完整消息。</param>
    /// <param name="operation">失败的那一步。</param>
    /// <param name="errorCode">Win32 错误码。</param>
    public WindowsJobObjectException(string message, string operation, int errorCode)
        : base(message)
    {
        Operation = operation;
        ErrorCode = errorCode;
    }

    /// <summary>失败的那一步（<c>CreateJobObjectW</c> 之类）。</summary>
    public string Operation { get; }

    /// <summary>Win32 错误码。</summary>
    public int ErrorCode { get; }
}
