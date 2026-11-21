namespace Dsh.Tools.Tests;

/// <summary>
/// Win32 文件夹选择 sequencing 判据（上游 <c>host/directory-picker-native/tests/win32-dialog-logic.spec.ts</c>
/// 5 条 it 全落，含 4 个 Theory 参数）。
/// </summary>
/// <remarks>
/// <b>⚠️ 判据钉的是"调用顺序"与"每条路径的清理"</b>，不是 COM 本身——这正是上游把它做成
/// 纯 sequencing over injectable bindings 的目的：任何平台都能测。
/// </remarks>
public sealed class Win32FolderDialogTests
{
    private const int EFail = unchecked((int)0x80004005);

    /// <summary>一台假机器：记录所有调用顺序与次数。</summary>
    private sealed class FakeWorld
    {
        public List<string> Calls { get; } = [];

        public FakeDialog Dialog { get; }

        public IWin32DialogBindings Bindings { get; }

        public FakeWorld(
            Func<int>? setOptions = null,
            Func<int>? setTitle = null,
            Func<int>? show = null,
            Func<(int, string?)>? resultPath = null,
            int coInit = 0)
        {
            Dialog = new FakeDialog(this)
            {
                SetOptionsImpl = setOptions ?? (() => 0),
                SetTitleImpl = setTitle ?? (() => 0),
                ShowImpl = show ?? (() => 0),
                ResultPathImpl = resultPath ?? (() => (0, "C:\\picked\\目录")),
            };
            Bindings = new FakeBindings(this, Dialog, coInit);
        }

        public void Record(string call) => Calls.Add(call);

        public int IndexOf(string call) => Calls.IndexOf(call);

        public int CountOf(string call) => Calls.Count(c => c == call);
    }

    private sealed class FakeDialog(FakeWorld world) : IWin32FolderDialog
    {
        public Func<int> SetOptionsImpl { get; init; } = () => 0;
        public Func<int> SetTitleImpl { get; init; } = () => 0;
        public Func<int> ShowImpl { get; init; } = () => 0;
        public Func<(int, string?)> ResultPathImpl { get; init; } = () => (0, null);

        public int SetOptions(int options)
        {
            world.Record($"SetOptions:{options}");
            return SetOptionsImpl();
        }

        public int SetTitle(string title)
        {
            world.Record($"SetTitle:{title}");
            return SetTitleImpl();
        }

        public int Show()
        {
            world.Record("Show");
            return ShowImpl();
        }

        public (int Hr, string? Path) ResultPath()
        {
            world.Record("ResultPath");
            return ResultPathImpl();
        }

        public void Release() => world.Record("Release");
    }

    private sealed class FakeBindings(FakeWorld world, IWin32FolderDialog dialog, int coInit) : IWin32DialogBindings
    {
        public void SetThreadDpiAwareness() => world.Record("Dpi");

        public int CoInitializeSta()
        {
            world.Record("CoInitialize");
            return coInit;
        }

        public void CoUninitialize() => world.Record("CoUninitialize");

        public IWin32FolderDialog CreateFolderDialog()
        {
            world.Record("CreateDialog");
            return dialog;
        }

        public int CurrentThreadId() => 4242;

        public void PressAltForForeground() => world.Record("PressAlt");
    }

    [Fact]
    public void SequencesDpiStaOptionsTitleShowResultExtractionAndApartmentTeardown()
    {
        var world = new FakeWorld();
        var showingThreadIds = new List<int>();

        var picked = Win32FolderDialog.RunFolderDialog(world.Bindings, "Pick", showingThreadIds.Add);

        Assert.Equal("C:\\picked\\目录", picked);
        Assert.Equal(1, world.CountOf("Dpi"));
        Assert.Equal(1, world.CountOf("CoUninitialize"));

        // release 在 uninitialize 之前
        Assert.True(world.IndexOf("Release") < world.IndexOf("CoUninitialize"));

        // options 是三个 FOS_* 的并集
        Assert.Contains(
            $"SetOptions:{Win32FolderDialog.FosPickFolders | Win32FolderDialog.FosForceFileSystem | Win32FolderDialog.FosNoChangeDir}",
            world.Calls);
        Assert.Contains("SetTitle:Pick", world.Calls);

        // showing 拿到线程 id，且早于 Show
        Assert.Equal([4242], showingThreadIds);
        Assert.True(world.IndexOf("PressAlt") < world.IndexOf("Show"));
        Assert.Equal(1, world.CountOf("PressAlt"));
        Assert.Equal(1, world.CountOf("Release"));

        // 完整顺序：DPI → CoInit → CreateDialog → SetOptions → SetTitle → PressAlt → Show → ResultPath → Release → CoUninit
        Assert.Equal(
            [
                "Dpi", "CoInitialize", "CreateDialog",
                $"SetOptions:{Win32FolderDialog.FosPickFolders | Win32FolderDialog.FosForceFileSystem | Win32FolderDialog.FosNoChangeDir}",
                "SetTitle:Pick", "PressAlt", "Show", "ResultPath", "Release", "CoUninitialize",
            ],
            world.Calls);
    }

    [Fact]
    public void MapsTheCancelledHresultToNullAndStillReleasesDialogAndApartment()
    {
        var world = new FakeWorld(show: () => Win32FolderDialog.HResultCancelled);

        Assert.Null(Win32FolderDialog.RunFolderDialog(world.Bindings, "Pick", _ => { }));
        Assert.Equal(1, world.CountOf("PressAlt"));
        Assert.Equal(0, world.CountOf("ResultPath")); // 取消不取结果
        Assert.Equal(1, world.CountOf("Release"));
        Assert.Equal(1, world.CountOf("CoUninitialize"));
    }

    [Fact]
    public void AcceptsTheSFalseReEntryHresultFromCoInitializeEx()
    {
        var world = new FakeWorld(coInit: 1); // S_FALSE
        Assert.Equal("C:\\picked\\目录", Win32FolderDialog.RunFolderDialog(world.Bindings, "Pick", _ => { }));
    }

    [Fact]
    public void ThrowsOnAFailingCoInitializeExWithoutCreatingADialogOrUninitializing()
    {
        var world = new FakeWorld(coInit: EFail);

        var error = Assert.Throws<InvalidOperationException>(
            () => Win32FolderDialog.RunFolderDialog(world.Bindings, "Pick", _ => { }));

        Assert.Equal("CoInitializeEx failed: HRESULT 0x80004005", error.Message);
        Assert.Equal(0, world.CountOf("CreateDialog"));
        // 失败的 CoInitializeEx 绝不能配对 CoUninitialize。
        Assert.Equal(0, world.CountOf("CoUninitialize"));
    }

    [Theory]
    [InlineData("SetOptions")]
    [InlineData("SetTitle")]
    [InlineData("Show")]
    [InlineData("GetResult")]
    public void ReleasesTheDialogAndApartmentWhenAStepFails(string what)
    {
        var world = what switch
        {
            "SetOptions" => new FakeWorld(setOptions: () => EFail),
            "SetTitle" => new FakeWorld(setTitle: () => EFail),
            "Show" => new FakeWorld(show: () => EFail),
            "GetResult" => new FakeWorld(resultPath: () => (EFail, null)),
            _ => throw new ArgumentOutOfRangeException(nameof(what)),
        };

        var error = Assert.Throws<InvalidOperationException>(
            () => Win32FolderDialog.RunFolderDialog(world.Bindings, "Pick", _ => { }));

        Assert.Equal($"{what} failed: HRESULT 0x80004005", error.Message);
        Assert.Equal(1, world.CountOf("Release"));
        Assert.Equal(1, world.CountOf("CoUninitialize"));
    }
}
