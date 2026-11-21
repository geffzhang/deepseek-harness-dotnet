namespace Dsh.Tools;

/// <summary>
/// 一个已创建的文件夹对话框：sequencing 需要的那些 vtable 调用（上游 <c>Win32FolderDialog</c>）。
/// </summary>
public interface IWin32FolderDialog
{
    /// <summary><c>IFileDialog::SetOptions</c>。</summary>
    /// <param name="options">要应用的 <c>FOS_*</c> 标志并集。</param>
    /// <returns>该调用的 HRESULT。</returns>
    int SetOptions(int options);

    /// <summary><c>IFileDialog::SetTitle</c>。</summary>
    /// <param name="title">对话框标题文本。</param>
    /// <returns>该调用的 HRESULT。</returns>
    int SetTitle(string title);

    /// <summary><c>IModalWindow::Show</c>（无属主窗口）；阻塞调用线程直到用户选择或取消。</summary>
    /// <returns>该调用的 HRESULT（取消时是 <see cref="Win32FolderDialog.HResultCancelled"/>）。</returns>
    int Show();

    /// <summary>
    /// <c>IFileDialog::GetResult</c> ＋ <c>IShellItem::GetDisplayName(SIGDN_FILESYSPATH)</c>，
    /// 释放 shell item 并释放 COM 字符串。
    /// </summary>
    /// <returns>调用链的 HRESULT；成功时带选中的路径。</returns>
    (int Hr, string? Path) ResultPath();

    /// <summary>释放对话框的 COM 引用。</summary>
    void Release();
}

/// <summary>对话框 sequencing 跑在其上的线程级原生面（上游 <c>Win32DialogBindings</c>）。</summary>
public interface IWin32DialogBindings
{
    /// <summary>
    /// 把调用线程 opt-in 到支持的最佳 DPI 感知（per-monitor-v2 → per-monitor → system-aware），
    /// 逐次检查结果。**故意是尽力而为**：宿主一个都不接受（或 API 缺失，1607 之前）仍要能弹出
    /// 现代对话框——可能在高缩放比下发虚，但外观降级不该让整档功能失效。
    /// </summary>
    void SetThreadDpiAwareness();

    /// <summary><c>CoInitializeEx(COINIT_APARTMENTTHREADED)</c>。</summary>
    /// <returns>该调用的 HRESULT（<c>S_FALSE</c> 重入仍算成功）。</returns>
    int CoInitializeSta();

    /// <summary>
    /// <c>CoUninitialize</c>：COM 要求每一次成功（含 <c>S_FALSE</c>）的 <c>CoInitializeEx</c>
    /// 都配对一次，即使那个线程随后立刻退出。
    /// </summary>
    void CoUninitialize();

    /// <summary><c>CoCreateInstance(CLSID_FileOpenDialog)</c>；创建失败时抛。</summary>
    IWin32FolderDialog CreateFolderDialog();

    /// <summary><c>GetCurrentThreadId</c>——外部驱动关闭本线程窗口需要的原生 id。</summary>
    int CurrentThreadId();

    /// <summary>
    /// 让 <see cref="IWin32FolderDialog.Show"/> 即将创建的对话框能抢到前台。
    /// Windows 只把激活权给前台进程、它启动的进程、或刚接收过输入的进程；后台宿主（web GUI
    /// 服务）派生出的 worker 一个都不满足，对话框会开在所有窗口后面。合成一次 Alt 按下抬起
    /// （<c>keybd_event</c>）就算本进程是最近的输入所有者。必须在 <c>Show</c> 之前紧邻调用。
    /// </summary>
    void PressAltForForeground();
}

/// <summary>
/// 在可注入平台绑定之上，纯 sequencing 一次 Win32 <c>IFileOpenDialog</c> 文件夹选择
/// （上游 <c>host/directory-picker-native/src/win32-dialog-logic.ts</c>）。
/// </summary>
/// <remarks>
/// <b>⚠️ 这是"纯 sequencing"，不是 COM 实现。</b> 真实绑定（koffi）只在真 win32 进程里加载；
/// 这里只表达调用顺序与清理契约，于是每条结果路径（选中/取消/任一步 HRESULT 失败/清理顺序）
/// 都能在任何平台上测。
/// <para>
/// <b>⚠️ CoInitializeEx 成功之后必须且只能 CoUninitialize 一次——每一条路径。</b> 包括
/// <c>S_FALSE</c>（重入也算成功）；而 <b>CoInitializeEx 失败时绝不能配对 CoUninitialize</b>
/// （判据专门钉这一条）。
/// </para>
/// <para>
/// <b>⚠️ 对话框在每条路径上都要 release。</b> 用 <c>finally</c> 保证——SetOptions/SetTitle/
/// Show/GetResult 任一处失败都释放。
/// </para>
/// <para>
/// <b>⚠️ 前台 Alt 合成夹在 <c>onShowing</c> 与阻塞的 <c>Show</c> 之间。</b> 判据钉的是这个次序：
/// 先告知驱动线程 id，再合成 Alt，再 Show。
/// </para>
/// </remarks>
public static class Win32FolderDialog
{
    /// <summary><c>HRESULT_FROM_WIN32(ERROR_CANCELLED)</c>：用户关掉了对话框。</summary>
    public const int HResultCancelled = unchecked((int)0x800704c7);

    /// <summary><c>FOS_PICKFOLDERS</c>：对话框选目录而非文件。</summary>
    public const int FosPickFolders = 0x20;

    /// <summary><c>FOS_FORCEFILESYSTEM</c>：只有带文件系统路径的结果可选。</summary>
    public const int FosForceFileSystem = 0x40;

    /// <summary><c>FOS_NOCHANGEDIR</c>：绝不改进程工作目录。</summary>
    public const int FosNoChangeDir = 0x8;

    /// <summary>HRESULT 表示失败时抛。</summary>
    /// <param name="hr">要检查的 HRESULT。</param>
    /// <param name="what">失败调用的名字（进错误消息）。</param>
    /// <returns>原样返回（成功的）HRESULT。</returns>
    private static int Check(int hr, string what)
    {
        if (hr < 0)
        {
            throw new InvalidOperationException($"{what} failed: HRESULT 0x{(uint)hr:x}");
        }

        return hr;
    }

    /// <summary>
    /// 在调用线程上跑一次模态文件夹选择：DPI opt-in、STA 初始化、建对话框、<c>Show</c>、
    /// 取结果，并在每条路径上释放对话框。
    /// </summary>
    /// <param name="bindings">原生面（生产是 koffi，判据里是假件）。</param>
    /// <param name="title">对话框标题文本。</param>
    /// <param name="onShowing">在阻塞的 <c>Show</c> 之前紧邻调用，传入原生线程 id，
    /// 让另一个线程上的驱动可以关掉对话框。</param>
    /// <returns>选中的文件系统路径；用户取消时为 <see langword="null"/>。</returns>
    public static string? RunFolderDialog(
        IWin32DialogBindings bindings,
        string title,
        Action<int> onShowing)
    {
        bindings.SetThreadDpiAwareness();
        Check(bindings.CoInitializeSta(), "CoInitializeEx");
        // 到这里 apartment 已初始化（S_OK 或 S_FALSE），每条路径都必须恰好反初始化一次。
        try
        {
            var dialog = bindings.CreateFolderDialog();
            try
            {
                Check(dialog.SetOptions(FosPickFolders | FosForceFileSystem | FosNoChangeDir), "SetOptions");
                Check(dialog.SetTitle(title), "SetTitle");
                onShowing(bindings.CurrentThreadId());
                bindings.PressAltForForeground();
                var shown = dialog.Show();
                if (shown == HResultCancelled) return null;
                Check(shown, "Show");
                var result = dialog.ResultPath();
                Check(result.Hr, "GetResult");
                return result.Path!;
            }
            finally
            {
                dialog.Release();
            }
        }
        finally
        {
            bindings.CoUninitialize();
        }
    }
}
