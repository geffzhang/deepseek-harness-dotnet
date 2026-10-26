namespace Dsh.Boot.AppBoot.Tests;

using System.Text.Json;

/// <summary>
/// <see cref="ProfileCompatibility"/>：上游 <c>tests/profile-compatibility.spec.ts</c> 12 条 <c>it</c>
/// 里的**读/校验** 8 条（另 4 条要 <c>setProfileVersionExemption</c>，那要
/// <c>@deepseek-ai/dsh-atomic-write</c> 的 <c>withFileLock</c> + <c>writeFileAtomic</c>，还没移植）。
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

    /// <summary>把一段 JSON 原文写进 profile 目录的兼容性文件。</summary>
    private void Write(string dir, string json)
    {
        // 先过一遍解析器：夹具自己写坏了会让用例以"没有告警"的形式假绿，
        // 那种红看起来像产品 bug。这一步只校验 JSON 合法性，不参与判据。
        using var _ = JsonDocument.Parse(json);
        File.WriteAllText(Path.Join(dir, ProfileCompatibility.FileName), json);
    }
}
