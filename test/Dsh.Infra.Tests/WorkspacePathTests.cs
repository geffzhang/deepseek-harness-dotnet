namespace Dsh.Infra.Tests;

/// <summary>
/// 工作区路径与文件地址（上游 <c>packages/util/workspace-path</c>：
/// <c>index.ts</c> 7 个纯函数 ＋ <c>file-address.ts</c> 3 个；判据
/// <c>index.spec.ts</c> 10 条、<c>file-address.spec.ts</c> 13 条、
/// <c>file-media-url.spec.ts</c> 4 条）。
/// </summary>
/// <remarks>
/// <para>
/// <b>选片与判重：</b> §454 尾主推荐量 <c>util/partial-json.ts</c>（666 行、64 条判据）——
/// 字符级增量解析状态机，规模是前几片的 4–6 倍 ⇒ 单轮做不干净，**留作独立一片**。
/// 本片落同包 <c>workspace-path</c>（236 行、11 个纯函数、27 条判据全部直呼、零依赖）。
/// 全仓十个导出名零引用。
/// </para>
/// <para>
/// <b>⚠️ 本片唯一的行为差：<c>encodeURIComponent</c> ≠ <c>Uri.EscapeDataString</c>。</b>
/// JS 不编码 <c>! ' ( ) *</c>，而 .NET 会编码它们 ⇒ 自写 <c>EncodeUriComponent</c>。
/// 其余全是逐字照抄正则与切片的移植。
/// </para>
/// </remarks>
public sealed class WorkspacePathTests
{
    // ── index.spec.ts ──────────────────────────────────────────────────────

    /// <summary>一比一 <c>index.spec.ts:8</c>：按会话寻址、工作区外的绝对路径保留绝对形态。</summary>
    [Fact]
    public void AddressesEveryPathBySessionAndKeepsAbsolutePathsOutsideTheWorkspace()
    {
        Assert.Equal("dsh-resource://file/session/s/src/a.ts", FileAddressCodec.FileAddressFor("s", "/w", "src/a.ts"));
        Assert.Equal("dsh-resource://file/session/s/src/a.ts", FileAddressCodec.FileAddressFor("s", null, "src/a.ts"));
        Assert.Equal("dsh-resource://file/session/s/src/a.ts", FileAddressCodec.FileAddressFor("s", "/w/", "/w/src/a.ts"));
        Assert.Equal("dsh-resource://file/session/s/", FileAddressCodec.FileAddressFor("s", "/w", "/w"));
        Assert.Equal("dsh-resource://file/session/s//work/a.ts", FileAddressCodec.FileAddressFor("s", "/w", "/work/a.ts"));
        Assert.Equal("dsh-resource://file/session/s//etc/hosts", FileAddressCodec.FileAddressFor("s", null, "/etc/hosts"));
        Assert.Equal("dsh-resource://file/session/s/x.ts", FileAddressCodec.FileAddressFor("s", "C:\\w", "C:\\w\\x.ts"));
        Assert.Equal("dsh-resource://file/session/s/D:/x.ts", FileAddressCodec.FileAddressFor("s", "C:\\w", "D:\\x.ts"));
        Assert.Equal(
            "dsh-resource://file/session/s///server/share/x.ts",
            FileAddressCodec.FileAddressFor("s", null, "\\\\server\\share\\x.ts"));
        Assert.Equal(
            "dsh-resource://file/session/s/x.ts",
            FileAddressCodec.FileAddressFor("s", "\\\\server\\share", "\\\\server\\share\\x.ts"));
    }

    /// <summary>一比一 <c>index.spec.ts:23</c> 的 <c>it.each</c>：父级相对地址往返。</summary>
    [Fact]
    public void RoundTripsAParentRelativeAddress()
    {
        foreach (var cwd in new[] { "/workspace", null })
        {
            var address = FileAddressCodec.FileAddressFor("s", cwd, "../outside/a.txt");
            Assert.Equal("dsh-resource://file/session/s/../outside/a.txt", address);
            Assert.Equal(
                new FileAddress("session", "s", "../outside/a.txt"),
                FileAddressCodec.ParseFileAddress(address));
        }
    }

    /// <summary>一比一 <c>index.spec.ts:30</c>：POSIX／盘符／UNC 判绝对，其余相对。</summary>
    [Fact]
    public void ClassifiesPosixDriveAndUncPathsAsAbsolute()
    {
        Assert.True(WorkspacePath.IsAbsoluteWorkspacePath("/a/b"));
        Assert.True(WorkspacePath.IsAbsoluteWorkspacePath("C:\\x\\a.ts"));
        Assert.True(WorkspacePath.IsAbsoluteWorkspacePath("C:/x/a.ts"));
        Assert.True(WorkspacePath.IsAbsoluteWorkspacePath("\\\\server\\share"));
        Assert.False(WorkspacePath.IsAbsoluteWorkspacePath("src/a.ts"));
        Assert.False(WorkspacePath.IsAbsoluteWorkspacePath(string.Empty));
    }

    /// <summary>一比一 <c>index.spec.ts:39</c>：相对路径解析、绝对路径不动。</summary>
    [Fact]
    public void ResolvesRelativePathsWithoutChangingAbsolutePaths()
    {
        Assert.Equal("/w/src/a.ts", WorkspacePath.ResolveWorkspacePath("/w", "src/a.ts"));
        Assert.Equal("/abs/a.ts", WorkspacePath.ResolveWorkspacePath("/w/", "/abs/a.ts"));
        Assert.Equal("src/a.ts", WorkspacePath.ResolveWorkspacePath(null, "src/a.ts"));
        Assert.Equal("src/a.ts", WorkspacePath.ResolveWorkspacePath(string.Empty, "src/a.ts"));
        Assert.Equal("C:\\x\\a.ts", WorkspacePath.ResolveWorkspacePath("/w", "C:\\x\\a.ts"));
        Assert.Equal("\\\\server\\share", WorkspacePath.ResolveWorkspacePath("/w", "\\\\server\\share"));
    }

    /// <summary>一比一 <c>index.spec.ts:48</c>：盘符根与目录拼接都保持完全限定。</summary>
    [Fact]
    public void KeepsWindowsDriveRootAndDirectoryJoinsFullyQualified()
    {
        Assert.Equal("C:\\src\\a.ts", WorkspacePath.ResolveWorkspacePath("C:\\", "src\\a.ts"));
        Assert.Equal("C:\\work\\src\\a.ts", WorkspacePath.ResolveWorkspacePath("C:\\work\\", "src\\a.ts"));
        Assert.Equal("C:/work/src/a.ts", WorkspacePath.ResolveWorkspacePath("C:/work/", "src/a.ts"));
    }

    /// <summary>一比一 <c>index.spec.ts:55</c>：只缩写 POSIX 家目录的后代。</summary>
    [Fact]
    public void AbbreviatesOnlyDescendantsOfAPosixHome()
    {
        Assert.Equal("~", WorkspacePath.AbbreviateHomePath("/Users/u", "/Users/u"));
        Assert.Equal("~", WorkspacePath.AbbreviateHomePath("/Users/u/", "/Users/u"));
        Assert.Equal("~/Documents/project", WorkspacePath.AbbreviateHomePath("/Users/u/Documents/project", "/Users/u"));
        Assert.Equal("/Users/u2/a.ts", WorkspacePath.AbbreviateHomePath("/Users/u2/a.ts", "/Users/u"));
        Assert.Equal("/Users/u/a.ts", WorkspacePath.AbbreviateHomePath("/Users/u/a.ts"));
        Assert.Equal("/Users/u/a.ts", WorkspacePath.AbbreviateHomePath("/Users/u/a.ts", string.Empty));
        Assert.Equal("/etc/hosts", WorkspacePath.AbbreviateHomePath("/etc/hosts", "/"));
        Assert.Equal(
            "C:\\Users\\u\\project",
            WorkspacePath.AbbreviateHomePath("C:\\Users\\u\\project", "C:\\Users\\u"));
        Assert.Equal(
            "\\\\server\\share\\u",
            WorkspacePath.AbbreviateHomePath("\\\\server\\share\\u", "\\\\server\\share\\u"));
    }

    /// <summary>一比一 <c>index.spec.ts:67</c>：两种路径风格都读最后一段。</summary>
    [Fact]
    public void ReadsTheFinalPathSegmentOnBothStyles()
    {
        Assert.Equal("project", WorkspacePath.WorkspaceTitleOf("/work/project/"));
        Assert.Equal("project", WorkspacePath.WorkspaceTitleOf("C:\\work\\project\\"));
        Assert.Equal(string.Empty, WorkspacePath.WorkspaceTitleOf("/"));
    }

    /// <summary>一比一 <c>index.spec.ts:73</c>：在任一分隔符的最后一次出现处拆分，分隔符留给目录。</summary>
    [Fact]
    public void SplitsAPathForDisplayAfterTheLastSeparator()
    {
        Assert.Equal(("/work/project/", "notes.md"), WorkspacePath.PathPartsOf("/work/project/notes.md"));
        Assert.Equal(("C:\\work\\project\\", "notes.md"), WorkspacePath.PathPartsOf("C:\\work\\project\\notes.md"));
        Assert.Equal(("\\\\host\\share/", "notes.md"), WorkspacePath.PathPartsOf("\\\\host\\share/notes.md"));
        Assert.Equal(("/work/", "project"), WorkspacePath.PathPartsOf("/work/project/"));
    }

    /// <summary>一比一 <c>index.spec.ts:81</c>：无分隔符或纯分隔符的路径整条都是名字。</summary>
    [Fact]
    public void MakesASeparatorLessOrSeparatorOnlyPathAllName()
    {
        Assert.Equal((string.Empty, "notes.md"), WorkspacePath.PathPartsOf("notes.md"));
        Assert.Equal((string.Empty, "/"), WorkspacePath.PathPartsOf("/"));
    }

    /// <summary>一比一 <c>index.spec.ts:86</c> 的 <c>it.each</c>（10 档）：只在那个工作区内相对化。</summary>
    [Fact]
    public void DisplaysRelativeToCwdOnlyWithinThatWorkspace()
    {
        (string Path, string? Cwd, string Label)[] cases =
        [
            ("/work/report.txt", "/work", "report.txt"),
            ("/work/reports/result.pdf", "/work/", "reports/result.pdf"),
            ("/work-other/report.txt", "/work", "/work-other/report.txt"),
            ("/other/report.txt", "/work", "/other/report.txt"),
            ("report.txt", "/work", "report.txt"),
            ("/work/report.txt", null, "/work/report.txt"),
            ("/work/report.txt", string.Empty, "/work/report.txt"),
            ("/report.txt", "/", "report.txt"),
            ("C:\\work\\reports\\result.pdf", "C:\\work", "reports\\result.pdf"),
            ("\\\\server\\share\\report.txt", "\\\\server\\share", "report.txt"),
        ];

        foreach (var (path, cwd, label) in cases)
        {
            Assert.Equal(label, WorkspacePath.RelativizeToCwd(path, cwd));
        }
    }

    // ── file-address.spec.ts ───────────────────────────────────────────────

    /// <summary>一比一 <c>file-address.spec.ts:6</c>：会话相对路径带编码段往返。</summary>
    [Fact]
    public void RoundTripsASessionRelativePathWithEncodedSegments()
    {
        var address = FileAddressCodec.SessionFileAddress("s 1", "w/a b#c?.txt");
        Assert.Equal("dsh-resource://file/session/s%201/w/a%20b%23c%3F.txt", address);
        Assert.Equal(
            new FileAddress("session", "s 1", "w/a b#c?.txt"),
            FileAddressCodec.ParseFileAddress(address));

        // ⚠️ **JS `encodeURIComponent` 不编码 `! ' ( ) *`，而 .NET 的
        // `Uri.EscapeDataString` 会编码它们**——本片必须自写编码器。
        // 这条断言钉住那五个字符保持字面（否则地址的逐字节形状就变了，
        // 与已落到磁盘/日志里的地址不再一致）。
        Assert.Equal(
            "dsh-resource://file/session/s/a!b'c(d)e*f.txt",
            FileAddressCodec.SessionFileAddress("s", "a!b'c(d)e*f.txt"));
    }

    /// <summary>一比一 <c>file-address.spec.ts:13</c>：去掉前导 <c>./</c>，空路径命名根。</summary>
    [Fact]
    public void DropsALeadingDotSlashAndNamesTheRootWithAnEmptyPath()
    {
        Assert.Equal("dsh-resource://file/session/s/src/a.ts", FileAddressCodec.SessionFileAddress("s", "./src/a.ts"));
        Assert.Equal(
            "dsh-resource://file/session/s/../outside/a.txt",
            FileAddressCodec.SessionFileAddress("s", "././../outside/a.txt"));
        Assert.Equal("dsh-resource://file/session/s/src/a.ts", FileAddressCodec.SessionFileAddress("s", "src\\a.ts"));
        Assert.Equal("dsh-resource://file/session/s/", FileAddressCodec.SessionFileAddress("s", string.Empty));
        Assert.Equal(
            new FileAddress("session", "s", string.Empty),
            FileAddressCodec.ParseFileAddress("dsh-resource://file/session/s/"));
    }

    /// <summary>一比一 <c>file-address.spec.ts:21</c> 的 <c>it.each</c>：绝对路径在会话地址里往返。</summary>
    [Fact]
    public void RoundTripsTheAbsolutePathInASessionAddress()
    {
        (string Input, string Path, string Expected)[] cases =
        [
            ("/etc/hosts", "/etc/hosts", "dsh-resource://file/session/s//etc/hosts"),
            ("/", "/", "dsh-resource://file/session/s//"),
            ("C:\\w\\x.ts", "C:/w/x.ts", "dsh-resource://file/session/s/C:/w/x.ts"),
            ("\\\\server\\share\\x.ts", "//server/share/x.ts", "dsh-resource://file/session/s///server/share/x.ts"),
            ("/a b#c?%.txt", "/a b#c?%.txt", "dsh-resource://file/session/s//a%20b%23c%3F%25.txt"),
        ];

        foreach (var (input, path, expected) in cases)
        {
            var address = FileAddressCodec.SessionFileAddress("s", input);
            Assert.Equal(expected, address);
            Assert.Equal(
                new FileAddress("session", "s", path),
                FileAddressCodec.ParseFileAddress(address));
        }
    }

    /// <summary>一比一 <c>file-address.spec.ts:31</c>：同一绝对路径在不同会话里地址不同。</summary>
    [Fact]
    public void GivesTheSameAbsolutePathDifferentAddressesInDifferentSessions()
    {
        Assert.Equal("dsh-resource://file/session/s1//etc/hosts", FileAddressCodec.SessionFileAddress("s1", "/etc/hosts"));
        Assert.Equal("dsh-resource://file/session/s2//etc/hosts", FileAddressCodec.SessionFileAddress("s2", "/etc/hosts"));
    }

    /// <summary>一比一 <c>file-address.spec.ts:36</c> 的 <c>it.each</c>：保留会话 id 与未解析的路径。</summary>
    [Fact]
    public void KeepsTheSessionIdAndTheUnresolvedPath()
    {
        foreach (var path in new[]
                 {
                     "../outside/a.txt",
                     "dir/../outside/a.txt",
                     "dir/./a.txt",
                     "/workspace/../outside/a.txt",
                     "C:/workspace/../outside/a.txt",
                     "//server/share/workspace/../outside/a.txt",
                 })
        {
            Assert.Equal(
                new FileAddress("session", "s 1", path),
                FileAddressCodec.ParseFileAddress(FileAddressCodec.SessionFileAddress("s 1", path)));
        }
    }

    /// <summary>一比一 <c>file-address.spec.ts:49</c> 的 <c>it.each</c>：绝对地址保留未解析路径、无会话。</summary>
    [Fact]
    public void KeepsTheUnresolvedAbsolutePathWithoutASession()
    {
        foreach (var path in new[]
                 {
                     "/workspace/../outside/a.txt",
                     "C:/workspace/../outside/a.txt",
                     "//server/share/workspace/../outside/a.txt",
                 })
        {
            Assert.Equal(
                new FileAddress("absolute", null, path),
                FileAddressCodec.ParseFileAddress(FileAddressCodec.AbsoluteFileAddress(path)));
        }
    }

    /// <summary>一比一 <c>file-address.spec.ts:58</c> 的 <c>it.each</c>：只解码一次、不解析点段。</summary>
    [Fact]
    public void DecodesOnceWithoutResolvingDotSegments()
    {
        (string Encoded, string Path)[] cases =
        [
            ("./a.txt", "./a.txt"),
            ("%2e%2E/outside/a.txt", "../outside/a.txt"),
            ("dir/%2E/a.txt", "dir/./a.txt"),
            ("%252e%252e/a.txt", "%2e%2e/a.txt"),
            ("a%2Fb%5Cc.txt", "a/b\\c.txt"),
        ];

        foreach (var (encoded, path) in cases)
        {
            Assert.Equal(
                new FileAddress("session", "s/1", path),
                FileAddressCodec.ParseFileAddress($"dsh-resource://file/session/s%2F1/{encoded}"));
        }
    }

    /// <summary>一比一 <c>file-address.spec.ts:70</c> 的 <c>it.each</c>：忽略字面后缀、不吃掉编码的文件名字符。</summary>
    [Fact]
    public void IgnoresTheLiteralSuffixWithoutConsumingEncodedFilenameCharacters()
    {
        foreach (var suffix in new[] { "?download=1#section", "#section?download=1", "?ignored=%E0%A4%A", "#ignored=%ZZ" })
        {
            Assert.Equal(
                new FileAddress("session", "s", "dir/../a?b#c%.txt"),
                FileAddressCodec.ParseFileAddress(
                    $"dsh-resource://file/session/s/dir/../a%3Fb%23c%25.txt{suffix}"));
            Assert.Equal(
                new FileAddress("absolute", null, "/workspace/../a?b#c%.txt"),
                FileAddressCodec.ParseFileAddress(
                    $"dsh-resource://file/absolute/workspace/../a%3Fb%23c%25.txt{suffix}"));
        }
    }

    /// <summary>一比一 <c>file-address.spec.ts:82</c>：POSIX 绝对路径往返、去掉前导斜杠。</summary>
    [Fact]
    public void RoundTripsAnAbsolutePosixPathWithTheLeadingSlashDropped()
    {
        var address = FileAddressCodec.AbsoluteFileAddress("/home/me/notes.md");
        Assert.Equal("dsh-resource://file/absolute/home/me/notes.md", address);
        Assert.Equal(
            new FileAddress("absolute", null, "/home/me/notes.md"),
            FileAddressCodec.ParseFileAddress(address));
    }

    /// <summary>一比一 <c>file-address.spec.ts:89</c>：盘符路径往返、反斜杠归一、冒号字面。</summary>
    [Fact]
    public void RoundTripsAnAbsoluteWindowsDrivePath()
    {
        var address = FileAddressCodec.AbsoluteFileAddress("C:\\w\\x.ts");
        Assert.Equal("dsh-resource://file/absolute/C:/w/x.ts", address);
        Assert.Equal(
            new FileAddress("absolute", null, "C:/w/x.ts"),
            FileAddressCodec.ParseFileAddress(address));
    }

    /// <summary>一比一 <c>file-address.spec.ts:96</c>：UNC 路径在绝对地址里保持身份。</summary>
    [Fact]
    public void KeepsUncPathIdentityInAnAbsoluteAddress()
    {
        var address = FileAddressCodec.AbsoluteFileAddress("\\\\server\\share\\x.ts");
        Assert.Equal("dsh-resource://file/absolute//server/share/x.ts", address);
        Assert.Equal(
            new FileAddress("absolute", null, "//server/share/x.ts"),
            FileAddressCodec.ParseFileAddress(address));
    }

    /// <summary>一比一 <c>file-address.spec.ts:103</c>：两种拼写的路径段都能解码。</summary>
    [Fact]
    public void DecodesEitherSpellingOfAPathSegment()
    {
        Assert.Equal("w/a+b.txt", FileAddressCodec.ParseFileAddress("dsh-resource://file/session/s/w/a+b.txt")!.Path);
        Assert.Equal("w/a+b.txt", FileAddressCodec.ParseFileAddress("dsh-resource://file/session/s/w/a%2Bb.txt")!.Path);
        Assert.Equal("/w/a+b.txt", FileAddressCodec.ParseFileAddress("dsh-resource://file/absolute/w/a%2Bb.txt")!.Path);
    }

    /// <summary>一比一 <c>file-address.spec.ts:110</c> 的 <c>it.each</c>（18 档）：一律拒绝。</summary>
    [Fact]
    public void RejectsEveryMalformedAddress()
    {
        string[] cases =
        [
            "dsh-resource://terminal/session/s/1",
            "dsh-resource://File/session/s/w/x.ts",
            "DSH-RESOURCE://file/session/s/w/x.ts",
            "dsh-resource://file/shared/s/w/x",
            "file://sessions/s/w/x.ts",
            "file:///w/x.ts",
            "dsh-resource://file/session/s",
            "dsh-resource://file/session",
            "dsh-resource://file/session//a.txt",
            "dsh-resource://file/absolute",
            "dsh-resource://file/absolute/",
            "dsh-resource://file/absolute//",
            "dsh-resource://file",
            "sidebar://files",
            "notes.txt",
            "dsh-resource://file/session/s/%E0%A4%A",
            "dsh-resource://file/session/%/a.txt",
            "dsh-resource://file/absolute/a%ZZ.txt",
        ];

        foreach (var address in cases)
        {
            Assert.Null(FileAddressCodec.ParseFileAddress(address));
        }
    }

    // ── file-media-url.spec.ts ─────────────────────────────────────────────

    /// <summary>一比一 <c>file-media-url.spec.ts:5</c>：在挂载的应用下保留已解码的原生路径。</summary>
    [Fact]
    public void PreservesTheDecodedNativePathUnderAMountedApplication()
    {
        foreach (var path in new[] { "/work/测试 文件#100%.png", "C:\\work\\测试 文件.png" })
        {
            var url = new Uri(FileAddressCodec.FileMediaUrl("https://host/tools/dsh/", path)!);

            Assert.Equal("/tools/dsh/api/file", url.AbsolutePath);
            Assert.Equal(path, QueryValue(url.Query, "path"));
        }
    }

    /// <summary>一比一 <c>file-media-url.spec.ts:14</c>：拒绝非本地或非法路径。</summary>
    [Fact]
    public void RejectsANonLocalOrInvalidPath()
    {
        foreach (var path in new[] { "image.png", "//host/image.png", "\\\\host\\image.png", "/work/\0.png", "/work/\n.png" })
        {
            Assert.Null(FileAddressCodec.FileMediaUrl("https://host/", path));
        }
    }

    /// <summary>一比一 <c>file-media-url.spec.ts:19</c>：桌面应用基也服务原生路径。</summary>
    [Fact]
    public void ServesDecodedNativePathsThroughTheDesktopApplication()
    {
        foreach (var baseUrl in new[] { "dsh-app://app/", "dsh-app://app/index.html" })
        {
            foreach (var path in new[] { "/work/测试 文件#100%.png", "C:\\work\\测试 文件.png" })
            {
                var url = new Uri(FileAddressCodec.FileMediaUrl(baseUrl, path)!);

                Assert.Equal("dsh-app://app/api/file", url.AbsoluteUri.Split('?')[0]);
                Assert.Equal(path, QueryValue(url.Query, "path"));
            }
        }
    }

    /// <summary>一比一 <c>file-media-url.spec.ts:29</c>（7 档）：拒绝不支持的应用基。</summary>
    [Fact]
    public void RejectsAnUnsupportedApplicationBase()
    {
        foreach (var baseUrl in new[]
                 {
                     "file:///app/", "dsh-app://shell/", "dsh-app://app.example/", "dsh-app://app:80/",
                     "dsh-app://user@app/", "dsh-app://app@other/", "about:blank",
                 })
        {
            Assert.Null(FileAddressCodec.FileMediaUrl(baseUrl, "/work/image.png"));
        }
    }

    /// <summary>从查询串里取一个已解码的值（等价于 <c>URL.searchParams.get</c>）。</summary>
    private static string? QueryValue(string query, string key)
    {
        var text = query.StartsWith('?') ? query[1..] : query;
        foreach (var pair in text.Split('&'))
        {
            var separator = pair.IndexOf('=');
            if (separator < 0)
            {
                continue;
            }

            if (string.Equals(Uri.UnescapeDataString(pair[..separator]), key, StringComparison.Ordinal))
            {
                return Uri.UnescapeDataString(pair[(separator + 1)..].Replace('+', ' '));
            }
        }

        return null;
    }
}
