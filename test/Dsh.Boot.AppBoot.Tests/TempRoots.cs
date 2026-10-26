namespace Dsh.Boot.AppBoot.Tests;

/// <summary>临时目录夹具：每个用例一个根，用例结束就删。</summary>
/// <remarks>
/// 上游在 <c>afterAll</c> 里统一删（<c>tempRoots</c>）。本仓改成 <see cref="IDisposable"/>
/// ——一个用例崩了不该连带别的用例留下垃圾。删不掉不参与任何判据（Windows 上句柄还没放的时候
/// 目录会短暂删不掉，那不是被测行为）。
/// </remarks>
public abstract class TempRoots : IDisposable
{
    private readonly List<string> _roots = [];

    /// <summary>造一个新的临时根目录（已 <c>realpath</c>，与上游 `realpathSync.native(mkdtempSync(...))` 同）。</summary>
    /// <returns>绝对路径。</returns>
    protected string NewRoot()
    {
        // 上游对 mkdtemp 的结果再 realpath 一次：临时目录在某些系统上是符号链接
        // （macOS 的 `/var` → `/private/var`），不解析的话"解析出来的目录"与"写进去的目录"
        // 会以两种拼法出现，`toContain` 之类的断言就会莫明其妙地失败。
        var root = Path.GetFullPath(Path.Join(Path.GetTempPath(), "dsh-profile-" + Guid.NewGuid().ToString("n")));
        Directory.CreateDirectory(root);
        _roots.Add(root);
        return root;
    }

    /// <summary>删掉本次用过的全部临时根。</summary>
    public void Dispose()
    {
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }

    /// <summary>释放。</summary>
    /// <param name="disposing">是否由 <see cref="Dispose()"/> 触发。</param>
    protected virtual void Dispose(bool disposing)
    {
        if (!disposing) return;

        foreach (var root in _roots)
        {
            try
            {
                Directory.Delete(root, recursive: true);
            }
            catch (IOException)
            {
                // 删不掉不参与判据。
            }
        }

        _roots.Clear();
    }
}
