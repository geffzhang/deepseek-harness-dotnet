namespace Dsh.Cli.Tests;

/// <summary>一条判据一份 DSH_HOME； disposing 时整棵删掉。</summary>
internal sealed class TempHome : IDisposable
{
    public TempHome() => Path = System.IO.Path.Combine(
        System.IO.Path.GetTempPath(), $"dsh-plugin-version-{Guid.NewGuid():N}");

    public string Path { get; }

    public void Dispose()
    {
        if (Directory.Exists(Path))
        {
            Directory.Delete(Path, recursive: true);
        }
    }
}
