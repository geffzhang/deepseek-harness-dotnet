namespace Dsh.Boot.AppBoot.Tests;

using System.Diagnostics;

/// <summary>把"目录链接"这件事从判据里拆出来：本机建不了就如实说，而不是让用例静默通过。</summary>
/// <remarks>
/// <para>
/// <b>本机的 <c>Directory.CreateSymbolicLink</c> 是个静默空操作。</b> 这台开发机没有
/// <c>SeCreateSymbolicLinkPrivilege</c>：调用不抛异常、也什么都不创建（§136 起的同一件事）。
/// 上游用的是 <c>symlinkSync(target, path, 'junction')</c>——在 Windows 上它建的是 **junction**，
/// 那个不需要特权。所以本仓也去建 junction，只是 .NET 没有对应 API，
/// 只能借一次 <c>New-Item -ItemType Junction</c>（与
/// <c>JsonlLeaseCrossProcessTests</c> 借 <c>powershell</c> 持信号量同一套办法）。
/// </para>
/// <para>
/// <b>实测过的三条语义</b>（都靠 PowerShell 里的 .NET API 验过，不是想来的）：
/// ① junction 的 <c>DirectoryInfo.LinkTarget</c> 非空、<c>ResolveLinkTarget(true)</c> 给出真实目标
/// ——所以 <c>ProfileLoader.SymlinksUnder</c> 与 <c>HomePath.CanonicalizeWatchPath</c> 都认它；
/// ② 非递归 <c>Directory.Delete(link)</c> 只删链接、目标里的文件不动；
/// ③ <c>Directory.Delete(root, recursive: true)</c> 碰到 junction 会抛
/// <c>UnauthorizedAccessException</c> 并且**什么都没删**（目标的文件也没丢）。
/// 第三条是这个类的存在理由之一：用例必须在自身里显式拆链接。
/// </para>
/// </remarks>
internal static class DirectoryLinks
{
    /// <summary>建一条目录 junction；建完真的验一下。</summary>
    /// <param name="target">目标目录（必须已存在——<c>New-Item -ItemType Junction</c> 不接悬空目标）。</param>
    /// <param name="path">链接路径（父目录会被建出来）。</param>
    /// <returns>链接真的出现了为 <see langword="true"/>。</returns>
    internal static bool TryCreateJunction(string target, string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path) ?? ".");

        var script =
            "$ErrorActionPreference='Stop';"
            + "New-Item -ItemType Junction -Path '" + Escape(path) + "' -Target '" + Escape(target) + "' | Out-Null";

        var start = new ProcessStartInfo(
            "powershell", ["-NoProfile", "-NonInteractive", "-Command", script])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        try
        {
            using var process = Process.Start(start);
            if (process is null) return false;

            // 先读完两个流再等退出：管道写满会在 Windows 上把子进程卡住。
            _ = process.StandardOutput.ReadToEnd();
            _ = process.StandardError.ReadToEnd();
            if (!process.WaitForExit(30_000))
            {
                process.Kill(true);
                return false;
            }
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            // 机器上根本没有 powershell（或不允许起进程）：交给调用方 Skip。
            return false;
        }

        return LinkExists(path);
    }

    /// <summary>某条路径是不是链接（junction 也算）。</summary>
    /// <param name="path">路径。</param>
    /// <returns>是链接为 <see langword="true"/>。</returns>
    internal static bool LinkExists(string path)
    {
        try
        {
            return new DirectoryInfo(path).LinkTarget is not null;
        }
        catch (IOException)
        {
            return false;
        }
    }

    /// <summary>删掉链接本身（不碰目标）。</summary>
    /// <param name="path">链接路径。</param>
    internal static void DeleteJunction(string path)
    {
        try
        {
            if (LinkExists(path)) Directory.Delete(path);
        }
        catch (IOException)
        {
            // 清不掉不参与判据。
        }
        catch (UnauthorizedAccessException)
        {
            // 同上。
        }
    }

    private static string Escape(string value) => value.Replace("'", "''", StringComparison.Ordinal);
}
