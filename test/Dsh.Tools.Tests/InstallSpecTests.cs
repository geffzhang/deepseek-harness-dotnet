namespace Dsh.Tools.Tests;

/// <summary>
/// 安装说明读取与失败归类判据（上游 <c>boot/plugin-manager/tests/install-spec.spec.ts</c> 6 条 it 全落）。
/// </summary>
/// <remarks>
/// <b>⚠️ 路径必须是绝对路径。</b> Host 的工作目录对"在浏览器里打字的人"毫无意义，相对路径若相对
/// profile 解析会指到 profile 里面去。
/// </remarks>
public sealed class InstallSpecTests
{
    [Fact]
    public void ReadsRegistryNamesWithAnOptionalRangeScopedOrNot()
    {
        var plain = InstallSpec.ParseInstallSpec(" dsh-better-sidebar ");
        Assert.Equal(InstallSpecKind.Registry, plain.Kind);
        Assert.Equal("dsh-better-sidebar", plain.Spec);
        Assert.Equal("dsh-better-sidebar", plain.Name);
        Assert.Null(plain.Range);

        var scoped = InstallSpec.ParseInstallSpec("@acme/dsh-tool@^1.2");
        Assert.Equal(InstallSpecKind.Registry, scoped.Kind);
        Assert.Equal("@acme/dsh-tool", scoped.Name);
        Assert.Equal("^1.2", scoped.Range);

        var tagged = InstallSpec.ParseInstallSpec("pkg@latest");
        Assert.Equal("pkg", tagged.Name);
        Assert.Equal("latest", tagged.Range);
    }

    [Fact]
    public void ReadsAbsolutePathsWithOrWithoutPrefixAndTarballsOnDisk()
    {
        var absolute = InstallSpec.ParseInstallSpec("/plugins/dsh-x");
        Assert.Equal(InstallSpecKind.Path, absolute.Kind);
        Assert.Equal("/plugins/dsh-x", absolute.Path);

        var filePrefixed = InstallSpec.ParseInstallSpec("file:/plugins/dsh-x");
        Assert.Equal(InstallSpecKind.Path, filePrefixed.Kind);
        Assert.Equal("/plugins/dsh-x", filePrefixed.Path);

        var linkPrefixed = InstallSpec.ParseInstallSpec("link:/plugins/dsh-x");
        Assert.Equal(InstallSpecKind.Path, linkPrefixed.Kind);
        Assert.Equal("/plugins/dsh-x", linkPrefixed.Path);

        var tarball = InstallSpec.ParseInstallSpec("/packs/dsh-x-1.0.0.tgz");
        Assert.Equal(InstallSpecKind.Tarball, tarball.Kind);
        Assert.Equal("/packs/dsh-x-1.0.0.tgz", tarball.Path);
    }

    [Theory]
    [InlineData("github:someone/dsh-plugin", "github.com")]
    [InlineData("gitlab:a/b#main", "gitlab.com")]
    [InlineData("bitbucket:a/b", "bitbucket.org")]
    [InlineData("gist:0123abcd", "gist.github.com")]
    [InlineData("git+ssh://git@github.com/a/b.git", "github.com")]
    [InlineData("git://host/a/b", "host")]
    [InlineData("git@github.com:a/b.git", "github.com")]
    [InlineData("https://github.com/a/b", "github.com")]
    [InlineData("https://github.com/a/b.git#v1", "github.com")]
    [InlineData("git+https://Git.Example.com:8443/a/b.git", "git.example.com:8443")]
    public void ReadsGitHostsNamingTheHostTheSpecIsFetchedFrom(string spec, string host)
    {
        var parsed = InstallSpec.ParseInstallSpec(spec);
        Assert.Equal(InstallSpecKind.Git, parsed.Kind);
        Assert.Equal(spec, parsed.Spec);
        Assert.Equal(host, parsed.Host);
    }

    [Fact]
    public void ReadsATarballUrlNamingItsHost()
    {
        var parsed = InstallSpec.ParseInstallSpec("https://cdn.example.com/x/y/z/dsh-x-1.0.0.tgz");
        Assert.Equal(InstallSpecKind.Tarball, parsed.Kind);
        Assert.Equal("https://cdn.example.com/x/y/z/dsh-x-1.0.0.tgz", parsed.Spec);
        Assert.Equal("cdn.example.com", parsed.Host);
    }

    [Theory]
    [InlineData("   ", "the package spec must not be empty")]
    [InlineData("./dsh-x", "a local path must be absolute")]
    [InlineData("../dsh-x", "a local path must be absolute")]
    [InlineData("file:./dsh-x", "a local path must be absolute")]
    [InlineData("https://example.com/not-a-package", "a URL must point at a git repository or a tarball")]
    [InlineData("Dsh-Upper", "not a package name the registry accepts")]
    [InlineData(".hidden", "not a package name the registry accepts")]
    [InlineData("has space", "not a package name the registry accepts")]
    [InlineData("pkg@", "a version after @ must not be empty")]
    public void RefusesWhatNeitherTheRegistryNorPnpmWouldTakeNamingWhy(string spec, string reason)
    {
        var error = Assert.Throws<InvalidInstallSpecException>(() => InstallSpec.ParseInstallSpec(spec));
        Assert.Equal(spec.Trim(), error.Spec);
        Assert.Equal(reason, error.Reason);
        Assert.Equal($"plugin-manager: {reason}: {spec.Trim()}", error.Message);
    }

    [Fact]
    public void RefusesAPackageNameLongerThan214Characters()
    {
        var longName = new string('a', 215);
        var error = Assert.Throws<InvalidInstallSpecException>(() => InstallSpec.ParseInstallSpec(longName));
        Assert.Equal("not a package name the registry accepts", error.Reason);
    }

    [Theory]
    [InlineData(401)]
    [InlineData(403)]
    [InlineData(404)]
    public void LeavesGitHttpErrorResponsesOutOfConnectionRecovery(int status)
    {
        var facts = new InstallSpec.InstallFailureFacts(
            $"fatal: unable to access 'https://github.com/acme/private.git/': The requested URL returned error: {status}");
        Assert.Equal("unknown", InstallSpec.ClassifyInstallFailure(facts));
    }

    [Theory]
    // 先看点名结束方式，再读输出里最具体的码。
    [InlineData("ENOSPC", null, true, "timeout")]
    [InlineData("", "ENOENT", false, "pnpm-missing")]
    [InlineData("ERR_PNPM_IGNORED_BUILDS  Ignored build scripts: node-pty", null, false, "build-blocked")]
    [InlineData("npm error code E404\nnpm error 404 Not Found - GET https://registry/x", null, false, "not-found")]
    [InlineData("ERR_PNPM_NO_MATCHING_VERSION  No matching version found for x@9", null, false, "no-matching-version")]
    [InlineData("npm error code ETARGET", null, false, "no-matching-version")]
    [InlineData("ENOSPC: no space left on device, write", null, false, "disk-full")]
    [InlineData("EACCES: permission denied, mkdir", null, false, "permission")]
    [InlineData("ERR_PNPM_TARBALL_INTEGRITY  Got sha512-...", null, false, "integrity")]
    [InlineData("ERR_PNPM_META_FETCH_FAIL  GET https://registry/x: request to https://registry/x failed, reason: getaddrinfo ENOTFOUND registry", null, false, "network")]
    [InlineData("ECONNRESET", null, false, "network")]
    [InlineData("ERR_PNPM_FETCH_502  GET https://registry/x: Bad Gateway", null, false, "network")]
    [InlineData("fatal: unable to access https://github.com/a/b/: Could not resolve host", null, false, "network")]
    [InlineData("ERR_PNPM_NO_OFFLINE_META  Failed to resolve x@1 in package mirror", null, false, "unknown")]
    [InlineData("npm error code FETCH_ERROR\nnpm error errno FETCH_ERROR", null, false, "network")]
    [InlineData("exited with 1", null, false, "unknown")]
    [InlineData("", null, false, "unknown")]
    public void NamesTheRunsEndBeforeReadingItsOutputThenTheMostSpecificCode(
        string log, string? cause, bool timedOut, string expected)
    {
        var facts = new InstallSpec.InstallFailureFacts(log, cause, timedOut);
        Assert.Equal(expected, InstallSpec.ClassifyInstallFailure(facts));
    }

    [Fact]
    public void PrefersTheSpecificBuildBlockedCodeOverBothItsOwnAndGenericFamilies()
    {
        // 同一行日志同时命中 build-blocked 与 not-found 的关键词时，必须报更具体的 build-blocked。
        var both = new InstallSpec.InstallFailureFacts(
            "ERR_PNPM_IGNORED_BUILDS  Ignored build scripts: node-pty (see 404 Not Found)");
        Assert.Equal("build-blocked", InstallSpec.ClassifyInstallFailure(both));
    }

    [Fact]
    public void DependencySpecResolvesLocalPathsAndKeepsRegistryRanges()
    {
        // registry 范围：包名 @ 记录值
        Assert.Equal("dsh-x@^1.2.3", InstallSpec.DependencySpec("dsh-x", "^1.2.3", "/profile"));
        // 本地 file: 相对路径按 profile 解析成绝对路径
        Assert.Equal(
            System.IO.Path.GetFullPath(System.IO.Path.Combine("/profile", "./pkgs/x")),
            InstallSpec.DependencySpec("dsh-x", "file:./pkgs/x", "/profile").Replace("file:", string.Empty));
        // http(s) URL 的 userinfo 被剥掉
        Assert.Equal(
            "https://example.com/x-1.0.0.tgz",
            InstallSpec.DependencySpec("dsh-x", "https://user:pw@example.com/x-1.0.0.tgz", "/profile"));
    }
}
