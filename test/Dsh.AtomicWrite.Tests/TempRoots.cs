namespace Dsh.AtomicWrite.Tests;

/// <summary>临时目录夹具：每个用例一个根，用例结束就删。</summary>
/// <remarks>
/// 上游在 <c>afterEach</c> 里带 <c>maxRetries</c> 删（Windows 上刚关闭的句柄会短暂删不掉）。
/// 本仓同样容忍删除失败——**删不掉不参与任何判据**，它不是被测行为。
/// </remarks>
public abstract class TempRoots : IDisposable
{
    private readonly List<string> _roots = [];

    /// <summary>造一个新的临时根目录。</summary>
    /// <returns>绝对路径。</returns>
    protected string NewRoot()
    {
        var root = Path.GetFullPath(Path.Join(Path.GetTempPath(), "dsh-atomic-write-" + Guid.NewGuid().ToString("n")));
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
