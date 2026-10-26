namespace Dsh.Boot.AppBoot.Tests;

using System.Text.Json;

/// <summary>
/// <see cref="ProfileCompatibility"/>：上游 <c>tests/profile-compatibility.spec.ts</c> 12 条 <c>it</c>
/// 全部对上（读/校验 8 条 ＋ §145 的写侧 4 条，后者要 <c>@deepseek-ai/dsh-atomic-write</c>），
/// 另补 3 条自有判据（落盘顺序、撤销一条不存在记录、写失败时不留锁）。
/// </summary>
/// <remarks>
/// 这一层的判定几乎全是"坏文件不许把 profile 弄成不可用"：读不出来、不是 JSON、形状不对、
/// 某一条记录不规范——四种都只能变成"授权为零 + 一条告警"，而且**已接受的记录要留下**。
/// 所以下面每条用例都同时看三样：<c>Exemptions</c>、<c>Warnings</c>、<c>Rewritable</c>。
/// 只看前两样会漏掉"哪些情况允许改写"这件事，而改写正是会把用户手写内容抹掉的那个动作。
/// </remarks>
public sealed class ProfileCompatibilityTests : TempRoots
{
    private const string Runtime = "0.1.7-alpha.1";

    [Fact]
    public void ReadsNoPermissionsWithoutACompatibilityFile()
    {
        var snapshot = ProfileCompatibility.Read(NewRoot());

        Assert.Empty(snapshot.Exemptions);
        Assert.Empty(snapshot.Warnings);

        // **没有文件 = 可以改写**：第一次授权要能创建它。
        Assert.True(snapshot.Rewritable);
        Assert.Empty(ProfileCompatibility.ReadVersionExemptions(NewRoot()));
    }

    [Fact]
    public void ReportsAnUnreadablePermissionFileInsteadOfFailingTheProfile()
    {
        var dir = NewRoot();

        // 同名**目录**（不是文件）：读它必然失败。这几个字符的差别很重要——
        // 上游把"文件不存在"（ENOENT）与"读不了"分得很清，前者等于没有这一层、
        // 后者要报出来；把它们合并会让一个坏掉的 profile 静默变成"什么都能装"。
        Directory.CreateDirectory(Path.Join(dir, ProfileCompatibility.FileName));

        var snapshot = ProfileCompatibility.Read(dir);

        Assert.Empty(snapshot.Exemptions);
        Assert.False(snapshot.Rewritable);
        Assert.Single(snapshot.Warnings);
        Assert.Contains("cannot be read", snapshot.Warnings[0], StringComparison.Ordinal);
        Assert.Contains(ProfileCompatibility.FileName, snapshot.Warnings[0], StringComparison.Ordinal);
    }

    [Fact]
    public void ReadsExactIdentitiesIncludingBuildMetadata()
    {
        var dir = NewRoot();
        Write(dir, $$"""{"@scope/plugin@1.2.3+build.7":["{{Runtime}}","2.0.0-alpha+runtime"]}""");

        var exemptions = ProfileCompatibility.ReadVersionExemptions(dir);

        Assert.Equal(["@scope/plugin@1.2.3+build.7"], exemptions.Keys);
        Assert.Equal(new[] { Runtime, "2.0.0-alpha+runtime" }, exemptions["@scope/plugin@1.2.3+build.7"]);
    }

    [Fact]
    public void AuthorizesNothingForMalformedPermissionsAndReportsThem()
    {
        // 八种坏法：文件整体形状（数组 / 字符串 / null）、值不是列表、值里有非字符串、
        // 值里是范围、键里是范围、键没有版本。**全都只给一条告警**——
        // 一条告警而不是"每条记录一条"，因为前三种是文件级的：连遍历都开始不了。
        string[] contents =
        [
            "[]",
            "\"all\"",
            "null",
            """{"plugin@1.2.3":"1.2.3"}""",
            """{"plugin@1.2.3":[1]}""",
            """{"plugin@1.2.3":["^1.2.3"]}""",
            """{"plugin@^1.2.3":["1.2.3"]}""",
            """{"plugin":["1.2.3"]}""",
        ];

        foreach (var content in contents)
        {
            var dir = NewRoot();
            File.WriteAllText(Path.Join(dir, ProfileCompatibility.FileName), content);

            var snapshot = ProfileCompatibility.Read(dir);

            Assert.True(snapshot.Exemptions.Count == 0, $"内容 {content} 不该授权任何东西");
            Assert.False(snapshot.Rewritable);
            Assert.True(snapshot.Warnings.Count == 1, $"内容 {content} 应当恰好一条告警，实际 {snapshot.Warnings.Count}");
            Assert.Contains(ProfileCompatibility.FileName, snapshot.Warnings[0], StringComparison.Ordinal);
        }
    }

    [Fact]
    public void KeepsTheAcceptedRecordsAndReportsOnlyTheRejectedOne()
    {
        var dir = NewRoot();
        Write(dir, $$"""
            {"good@1.2.3":["{{Runtime}}"],"bad@^1.0.0":["{{Runtime}}"],"also-good@2.0.0":[]}
            """);

        var snapshot = ProfileCompatibility.Read(dir);

        // **一条坏记录不许连坐**：好记录照旧生效，坏的单独报。
        Assert.Equal(["good@1.2.3", "also-good@2.0.0"], snapshot.Exemptions.Keys);
        Assert.Equal(new[] { Runtime }, snapshot.Exemptions["good@1.2.3"]);
        Assert.Empty(snapshot.Exemptions["also-good@2.0.0"]);

        Assert.Single(snapshot.Warnings);
        Assert.Contains("bad@^1.0.0", snapshot.Warnings[0], StringComparison.Ordinal);

        // 有被拒收的内容 ⇒ 不许改写（改写就是把用户手写的那条抹掉）。
        Assert.False(snapshot.Rewritable);
    }

    [Fact]
    public void AcceptsAnEmptyPermissionListAsAuthorizingNothing()
    {
        var dir = NewRoot();
        Write(dir, """{"plugin@1.2.3":[]}""");

        var snapshot = ProfileCompatibility.Read(dir);

        // **空列表 ≠ 无效记录**。"这个插件被批准过、后来撤光了"与"从没被批准过"
        // 在文件里要能分开：前者是一条可改写的记录，后者是键都不在。
        Assert.Equal(["plugin@1.2.3"], snapshot.Exemptions.Keys);
        Assert.Empty(snapshot.Exemptions["plugin@1.2.3"]);
        Assert.Empty(snapshot.Warnings);
        Assert.True(snapshot.Rewritable);
        Assert.Equal(["plugin@1.2.3"], ProfileCompatibility.ReadVersionExemptions(dir).Keys);
    }

    [Fact]
    public void AcceptsExactVersions()
    {
        foreach (var version in new[] { "1.2.3", "1.2.3-alpha.1", "1.2.3+build.7", "1.2.3-alpha+build" })
        {
            Assert.True(ProfileCompatibility.IsExactVersion(version), $"{version} 应当判规范");

            // 包名 + 同一个版本：两个身份都规范，才不抛。
            ProfileCompatibility.ValidateVersionExemption($"@scope/plugin@{version}", version);
        }

        // 对照：`v` 前缀与两侧空白都能被 semver 解析，但都**不**是规范写法。
        Assert.False(ProfileCompatibility.IsExactVersion("v1.2.3"));
        Assert.False(ProfileCompatibility.IsExactVersion(" 1.2.3"));
    }

    [Fact]
    public void RejectsNoncanonicalIdentities()
    {
        (string Package, string Version)[] cases =
        [
            ("plugin", "1.2.3"),
            ("plugin@^1.2.3", "1.2.3"),
            ("plugin@v1.2.3", "1.2.3"),
            ("plugin@1.2.3", "*"),
            ("plugin@1.2.3", " 1.2.3"),
            ("../plugin@1.2.3", "1.2.3"),
        ];

        foreach (var (package, version) in cases)
        {
            var error = Assert.Throws<InvalidOperationException>(
                () => ProfileCompatibility.ValidateVersionExemption(package, version));
            Assert.Contains("exact", error.Message, StringComparison.Ordinal);
        }

        // **尾部换行**：.NET 的 `$` 还匹配"末尾换行之前"，JS 的 `$` 不。
        // 用 `^...$` 写包名锚点的话，`"plugin\n"` 会通过——这是一条只有本仓会犯的错
        // （上游用的是 JS 正则），所以判据也只能由本仓补。
        Assert.Throws<InvalidOperationException>(
            () => ProfileCompatibility.ValidateVersionExemption("plugin\n@1.2.3", "1.2.3"));
    }

    [Fact]
    public async Task RequiresExplicitRiskAcknowledgementAndTheRunningRuntimeForAGrant()
    {
        var dir = NewRoot();

        var noRisk = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Set(dir, "plugin@1.0.0", Runtime, enabled: true, acceptRisk: false));
        Assert.Contains("crashes or data loss", noRisk.Message, StringComparison.Ordinal);

        var stale = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Set(dir, "plugin@1.0.0", "9.9.9", enabled: true, acceptRisk: true));
        Assert.Contains($"runs DSH {Runtime}", stale.Message, StringComparison.Ordinal);

        // 两次都拒绝、且**磁盘上什么都没发生**：上游只断言"读回来是空的"，那对一个
        // "先建目录再校验"的实现同样成立。这里连目录项一起数——校验必须在建目录与取锁之前。
        Assert.Empty(Directory.GetFileSystemEntries(dir));
    }

    [Fact]
    public async Task PersistsGrantsOwnerOnlyAndRevokesOneRuntimeWithoutLosingTheOthers()
    {
        var dir = NewRoot();
        await Set(dir, "plugin@1.0.0", Runtime, enabled: true, acceptRisk: true);
        await Set(dir, "other@2.0.0", Runtime, enabled: true, acceptRisk: true);

        var exemptions = ProfileCompatibility.ReadVersionExemptions(dir);
        Assert.Equal(["plugin@1.0.0", "other@2.0.0"], exemptions.Keys);
        Assert.Equal(new[] { Runtime }, exemptions["plugin@1.0.0"]);

        var filename = Path.Join(dir, ProfileCompatibility.FileName);

        // **写回的文本形状逐字节钉住**（上游只比 `JSON.parse`，那对缩进、换行、末尾换行一无所知）：
        // 两空格缩进、`\n` 换行、末尾恰好一个换行。`C180` 那条 `JsonConfig.NewLine` 就靠这里兜住——
        // 少了它，Windows 上写出来是 CRLF，而读回来照样能读，所有 JSON 级断言都绿。
        Assert.Equal(
            "{\n"
            + "  \"plugin@1.0.0\": [\n"
            + $"    \"{Runtime}\"\n"
            + "  ],\n"
            + "  \"other@2.0.0\": [\n"
            + $"    \"{Runtime}\"\n"
            + "  ]\n"
            + "}\n",
            await File.ReadAllTextAsync(filename));

        if (!OperatingSystem.IsWindows())
        {
            // 豁免文件是用户对"可能崩、可能丢数据"的知情授权，权限位是他的第二道门槛。
            Assert.Equal(
                UnixFileMode.UserRead | UnixFileMode.UserWrite,
                File.GetUnixFileMode(filename));
        }

        // 重复授权不重复追加。
        await Set(dir, "plugin@1.0.0", Runtime, enabled: true, acceptRisk: true);
        Assert.Equal(new[] { Runtime }, ProfileCompatibility.ReadVersionExemptions(dir)["plugin@1.0.0"]);

        // 老运行时留下的那条授权照样能撤销：撤销是清理动作，不要求点名当前运行时。
        // （只有**授权**要求点名当前运行时——否则等于给一个从没验证过的版本扩权。）
        await File.WriteAllTextAsync(
            filename, $$"""{"plugin@1.0.0":["{{Runtime}}","0.0.1"],"other@2.0.0":["{{Runtime}}"]}""");
        await Set(dir, "plugin@1.0.0", "0.0.1", enabled: false, acceptRisk: false);

        var afterHistoricalRevoke = ProfileCompatibility.ReadVersionExemptions(dir);
        Assert.Equal(["plugin@1.0.0", "other@2.0.0"], afterHistoricalRevoke.Keys);
        Assert.Equal(new[] { Runtime }, afterHistoricalRevoke["plugin@1.0.0"]);

        // 撤光最后一条 ⇒ **整条记录消失**，不是留一个空列表：留着等于宣称"这个插件被批准过"。
        await Set(dir, "plugin@1.0.0", Runtime, enabled: false, acceptRisk: false);
        Assert.Equal(["other@2.0.0"], ProfileCompatibility.ReadVersionExemptions(dir).Keys);
        Assert.DoesNotContain("plugin@1.0.0", await File.ReadAllTextAsync(filename), StringComparison.Ordinal);
    }

    [Fact]
    public async Task CreatesTheProfileDirectoryForAFirstGrantAndRefusesToWidenMalformedPermissions()
    {
        var dir = NewRoot();
        var nested = Path.Join(dir, "profiles", "test");

        // 目录根本不存在：第一次授权要能建出来（锁文件就在里面）。
        await Set(nested, "plugin@1.0.0", Runtime, enabled: true, acceptRisk: true);
        Assert.Equal(new[] { Runtime }, ProfileCompatibility.ReadVersionExemptions(nested)["plugin@1.0.0"]);

        var filename = Path.Join(nested, ProfileCompatibility.FileName);
        await File.WriteAllTextAsync(filename, $$"""{"plugin@*":["{{Runtime}}"]}""");

        // 改写一份读者拒收过的文件会把用户手写的内容抹掉，所以只能拒绝。
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Set(nested, "other@1.0.0", Runtime, enabled: true, acceptRisk: true));
        Assert.Contains("must be repaired", refused.Message, StringComparison.Ordinal);

        // 用户那份内容一字未动，锁也释放了（`finally` 里删锁失败会抛，见 §144）。
        Assert.Contains("plugin@*", await File.ReadAllTextAsync(filename), StringComparison.Ordinal);
        Assert.Empty(Directory.GetFiles(nested, "*.lock"));
    }

    [Fact]
    public async Task StillRevokesAnAcceptedGrantWhileAnotherRecordIsRejected()
    {
        var dir = NewRoot();
        await Set(dir, "plugin@1.0.0", Runtime, enabled: true, acceptRisk: true);
        await File.WriteAllTextAsync(
            Path.Join(dir, ProfileCompatibility.FileName),
            $$"""{"plugin@1.0.0":["{{Runtime}}"],"bad@1.0.0":"not-a-list"}""");

        // "有一条坏记录"仍然挡住任何改写——撤销也是改写。
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Set(dir, "plugin@1.0.0", Runtime, enabled: false, acceptRisk: false));
        Assert.Contains("must be repaired", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WritesThroughTheLockAndARandomSuffixSibling()
    {
        // **上游没有这一条，而它在真磁盘上观察不到。** 两条契约都要靠顺序判：
        // ① 落盘走写锁（两个并发授权不丢一个）；② 落盘是"随机后缀兄弟 ＋ 改名"（不留半份）。
        // 这里断言的是**顺序**（建目录 → 拿锁 → 写临时文件 → 改名 → 释放锁），不是"调了几次"。
        var dir = NewRoot();
        var recording = new RecordingFileSystem();

        await ProfileCompatibility.SetVersionExemptionAsync(
            dir, "plugin@1.0.0", Runtime, enabled: true, acceptRisk: true, Runtime, recording);

        var calls = recording.Calls;
        var suffix = $"{ProfileCompatibility.FileName}.lock";
        var lockWrite = calls.FindIndex(call => call == $"write {suffix}");
        var tempWrite = calls.FindIndex(call =>
            call.StartsWith("write " + ProfileCompatibility.FileName + ".", StringComparison.Ordinal)
            && call.EndsWith(".tmp", StringComparison.Ordinal));
        var rename = calls.FindIndex(call =>
            call.StartsWith("rename " + ProfileCompatibility.FileName + ".", StringComparison.Ordinal));
        var lockDelete = calls.FindIndex(call => call == $"delete {suffix}");

        Assert.Equal($"mkdir {Path.GetFileName(dir)}", calls[0]);
        Assert.True(lockWrite > 0, $"没有拿锁：{string.Join(" | ", calls)}");
        Assert.True(tempWrite > lockWrite, $"临时文件写在锁之前：{string.Join(" | ", calls)}");
        Assert.True(rename == tempWrite + 1, $"改名没有紧跟临时文件：{string.Join(" | ", calls)}");
        Assert.Contains($"{ProfileCompatibility.FileName}", calls[rename], StringComparison.Ordinal);
        Assert.True(lockDelete > rename, $"锁没在落盘之后释放：{string.Join(" | ", calls)}");

        // 临时文件名带随机后缀（不是固定的 `.tmp`）：固定的名字会让两个写者撞车。
        Assert.DoesNotContain($"write {ProfileCompatibility.FileName}.tmp", calls);
    }

    [Fact]
    public async Task RewritesAnEmptyTableWhenRevokingARecordThatWasNeverGranted()
    {
        // 上游没有这一条。撤销一条**不存在**的记录不是错误（清理动作必须幂等），但它照样会
        // 原子写一次文件——于是 `{}` 被创建出来。这一条同时钉住 `Render` 对空表的形状：
        // 写成 `null` 或空串都会让下一次 `Read` 报"must map exact package@version keys"。
        var dir = NewRoot();

        await Set(dir, "plugin@1.0.0", Runtime, enabled: false, acceptRisk: false);

        Assert.Empty(ProfileCompatibility.ReadVersionExemptions(dir));
        Assert.Equal("{}\n", await File.ReadAllTextAsync(Path.Join(dir, ProfileCompatibility.FileName)));
        Assert.True(ProfileCompatibility.Read(dir).Rewritable);
    }

    [Fact]
    public async Task RejectsANoncanonicalIdentityBeforeAnythingIsWritten()
    {
        // 上游把身份校验单独测（`validatePluginVersionExemption`），**写侧那条路径上没有判据**：
        // 去掉 `setProfileVersionExemption` 开头那次调用，上游 12 条 `it` 一条都不会红。
        // 而后果很具体：`plugin@^1.0.0` 这样的键被写进文件后，读者会把它当坏记录拒收，
        // 于是整个 profile 的豁免面下一次变成"不可改写"。
        var dir = NewRoot();

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => Set(dir, "plugin@^1.0.0", Runtime, enabled: true, acceptRisk: true));

        Assert.Empty(Directory.GetFileSystemEntries(dir));
    }

    /// <summary>一次授权/撤销；<paramref name="current"/> 省略时就是这个用例用的运行时版本。</summary>
    private Task Set(
        string dir, string packageVersion, string runtimeVersion, bool enabled, bool acceptRisk,
        string? current = null) => ProfileCompatibility.SetVersionExemptionAsync(
            dir, packageVersion, runtimeVersion, enabled, acceptRisk, current ?? Runtime);

    /// <summary>把一段 JSON 原文写进 profile 目录的兼容性文件。</summary>
    private void Write(string dir, string json)
    {
        // 先过一遍解析器：夹具自己写坏了会让用例以"没有告警"的形式假绿，
        // 那种红看起来像产品 bug。这一步只校验 JSON 合法性，不参与判据。
        using var _ = JsonDocument.Parse(json);
        File.WriteAllText(Path.Join(dir, ProfileCompatibility.FileName), json);
    }
}
