namespace Dsh.NativeCommand.Tests;

using Dsh.NativeCommand;

/// <summary>
/// XDG desktop-entry 解析的判据（上游 <c>native-command/src/desktop-entry.ts</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 输入是第三方包安装的 .desktop 文件，内容不可信。</b> 每一条解析规则都在挡一种具体的坏输入。
/// </para>
/// </remarks>
public sealed class DesktopEntryTests
{
    // ---- ReadFields ----

    [Fact]
    public void ReadsTheMainSection()
    {
        var fields = DesktopEntry.ReadFields("""
            [Desktop Entry]
            Type=Application
            Name=Foo
            Exec=foo --bar
            """);

        Assert.Equal("Application", fields["Type"]);
        Assert.Equal("Foo", fields["Name"]);
        Assert.Equal("foo --bar", fields["Exec"]);
    }

    [Fact]
    public void ExcludesActionSections()
    {
        // ⚠️ 本组最要紧的一格。动作段的 Name 是右键菜单项的名字，不是应用名。
        //    混进来会让应用显示成"用 Foo 打开"。
        var fields = DesktopEntry.ReadFields("""
            [Desktop Entry]
            Name=Foo
            [Desktop Action new-window]
            Name=New Window
            Exec=foo --new
            """);

        Assert.Equal("Foo", fields["Name"]);
        Assert.False(fields.ContainsKey("Exec"), "the action section's Exec must not leak into the main section");
    }

    [Fact]
    public void ASecondMainSectionReopensIt()
    {
        // ⚠️ 段头是"开关状态"，不是"看到主段就停止"。
        //    上游用 `main = trimmed === '[Desktop Entry]'`，所以主段可以在任意位置再次出现。
        //
        // ⚠️ **本判据的第一版用了同名键 `Name` 做三段验证，而它抓不到"所有段都收"这个变异**——
        //    因为后段的值会覆盖前段的，最终仍是 `Second`，变异前后看不出差别。
        //    改用**不同的键**之后，多出来的段会留下可见的字段。
        var fields = DesktopEntry.ReadFields("""
            [Desktop Entry]
            Name=First
            [Other]
            Comment=FromOther
            [Desktop Entry]
            Exec=second-exec
            """);

        Assert.Equal("First", fields["Name"]);
        Assert.Equal("second-exec", fields["Exec"]);
        Assert.False(fields.ContainsKey("Comment"), "the [Other] section's field must not leak in");
    }

    [Fact]
    public void SkipsCommentLines()
    {
        // 注释里的 key=value 不是字段。
        var fields = DesktopEntry.ReadFields("""
            [Desktop Entry]
            # Name=Commented
            Name=Real
            """);

        Assert.Equal("Real", fields["Name"]);
        var only = Assert.Single(fields);
        Assert.Equal("Name", only.Key);
    }

    [Fact]
    public void SkipsLinesWithoutAnEqualsSign()
    {
        var fields = DesktopEntry.ReadFields("""
            [Desktop Entry]
            garbage line
            Name=Real
            """);

        var only = Assert.Single(fields);
        Assert.Equal("Name", only.Key);
        Assert.Equal("Real", only.Value);
    }

    [Fact]
    public void SkipsALineStartingWithAnEqualsSign()
    {
        // ⚠️ 等号必须在位置 > 0。`=value` 是"没有键的赋值"，收下它会造出一个空键。
        var fields = DesktopEntry.ReadFields("""
            [Desktop Entry]
            =orphan
            Name=Real
            """);

        Assert.False(fields.ContainsKey(string.Empty));
        var only = Assert.Single(fields);
        Assert.Equal("Name", only.Key);
    }

    [Fact]
    public void KeepsEqualsSignsInsideTheValue()
    {
        // ⚠️ 用 IndexOf('=') 而不是 Split('=')：后者会把 `--bar=baz` 截断成 `--bar`。
        var fields = DesktopEntry.ReadFields("""
            [Desktop Entry]
            Exec=foo --bar=baz --qux=1
            """);

        Assert.Equal("foo --bar=baz --qux=1", fields["Exec"]);
    }

    [Fact]
    public void TrimsKeysAndValues()
    {
        var fields = DesktopEntry.ReadFields("""
            [Desktop Entry]
               Name   =   Spaced Value   
            """);

        Assert.Equal("Spaced Value", fields["Name"]);
    }

    [Fact]
    public void HandlesCrLfLineEndings()
    {
        // ⚠️ 同时认 `\n` 与 `\r\n`（上游 `/\r?\n/`）。只用 `\n` 切会让值尾带一个 `\r`，
        //    而那个 `\r` 在后续路径拼接里会变成文件名的一部分。
        var fields = DesktopEntry.ReadFields("[Desktop Entry]\r\nName=Foo\r\nExec=foo\r\n");

        Assert.Equal("Foo", fields["Name"]);
        Assert.Equal("foo", fields["Exec"]);
    }

    [Fact]
    public void ALaterDuplicateKeyWins()
    {
        // INI 惯例：最后一次赋值生效（上游用 Map.set）。
        var fields = DesktopEntry.ReadFields("""
            [Desktop Entry]
            Name=First
            Name=Second
            """);

        Assert.Equal("Second", fields["Name"]);
    }

    [Fact]
    public void IgnoresEverythingBeforeTheMainSection()
    {
        // ⚠️ 同理：前导段用一个**不同的键**，否则"后者覆盖"会掩盖"前导也被收了"这个错误。
        var fields = DesktopEntry.ReadFields("""
            Preamble=ShouldNotAppear
            [Desktop Entry]
            Name=Real
            """);

        Assert.Equal("Real", fields["Name"]);
        Assert.False(fields.ContainsKey("Preamble"), "fields before the first section header must not be collected");
        var only = Assert.Single(fields);
        Assert.Equal("Name", only.Key);
    }

    [Fact]
    public void AnEmptyTextYieldsNoFields()
    {
        Assert.Empty(DesktopEntry.ReadFields(string.Empty));
    }

    [Fact]
    public void AnEmptyValueIsKept()
    {
        // 空值是一个"存在但为空"的字段，不是缺失。
        var fields = DesktopEntry.ReadFields("""
            [Desktop Entry]
            Comment=
            """);

        Assert.True(fields.ContainsKey("Comment"));
        Assert.Equal(string.Empty, fields["Comment"]);
    }

    [Fact]
    public void RejectsNullText()
    {
        Assert.Throws<ArgumentNullException>(() => DesktopEntry.ReadFields(null!));
    }

    // ---- DataDirectories ----

    [Fact]
    public void DefaultsTheDataHomeUnderTheUserHome()
    {
        var dirs = DesktopEntry.DataDirectories("/home/u", Env());

        Assert.Equal(Path.Combine("/home/u", ".local", "share"), dirs[0]);
    }

    [Fact]
    public void HonorsTheDataHomeEnvironmentVariable()
    {
        var dirs = DesktopEntry.DataDirectories("/home/u", Env(("XDG_DATA_HOME", "/custom/share")));

        Assert.Equal("/custom/share", dirs[0]);
    }

    [Fact]
    public void DefaultsTheSystemDirectories()
    {
        var dirs = DesktopEntry.DataDirectories("/home/u", Env());

        Assert.Equal(["/usr/local/share", "/usr/share"], dirs.Skip(1));
    }

    [Fact]
    public void HonorsTheSystemDirectoryVariable()
    {
        var dirs = DesktopEntry.DataDirectories(
            "/home/u",
            Env(("XDG_DATA_DIRS", "/opt/a:/opt/b")));

        Assert.Equal(["/opt/a", "/opt/b"], dirs.Skip(1));
    }

    [Fact]
    public void FiltersEmptyEntriesFromTheSystemDirectories()
    {
        // ⚠️ 那个过滤不是防御性代码：空串会在路径拼接时变成"当前目录"，
        //    于是会从当前目录去找图标。
        var dirs = DesktopEntry.DataDirectories(
            "/home/u",
            Env(("XDG_DATA_DIRS", "/usr/share::/opt/share:")));

        Assert.Equal(["/usr/share", "/opt/share"], dirs.Skip(1));
        Assert.DoesNotContain(string.Empty, dirs);
    }

    [Fact]
    public void AnEmptySystemDirectoriesVariableYieldsOnlyTheDataHome()
    {
        // ⚠️ 上游用 `??`（nullish）而不是 `||`：`XDG_DATA_DIRS=""` 得到 `[""]`，
        //    被 filter 掉之后**只有主目录**。若"空串就回退默认值"，行为就与上游不同了。
        var dirs = DesktopEntry.DataDirectories("/home/u", Env(("XDG_DATA_DIRS", string.Empty)));

        var only = Assert.Single(dirs);
        Assert.Equal(Path.Combine("/home/u", ".local", "share"), only);
    }

    [Fact]
    public void AnAbsentVariableIsDistinctFromAnEmptyOne()
    {
        // 与上一格互补：**缺失**才回退默认值。
        var dirs = DesktopEntry.DataDirectories("/home/u", Env());

        Assert.Equal(3, dirs.Count);
        Assert.Equal(["/usr/local/share", "/usr/share"], dirs.Skip(1));
    }

    [Fact]
    public void TheDataHomeAlwaysComesFirst()
    {
        // 优先级：数据主目录在前，系统目录在后。
        var dirs = DesktopEntry.DataDirectories(
            "/home/u",
            Env(("XDG_DATA_HOME", "/first"), ("XDG_DATA_DIRS", "/second:/third")));

        Assert.Equal(["/first", "/second", "/third"], dirs);
    }

    [Fact]
    public void RejectsNullArguments()
    {
        Assert.Throws<ArgumentNullException>(() => DesktopEntry.DataDirectories(null!, Env()));
        Assert.Throws<ArgumentNullException>(() => DesktopEntry.DataDirectories("/home/u", null!));
    }

    /// <summary>构造一个环境变量字典。</summary>
    private static Dictionary<string, string?> Env(params (string Key, string? Value)[] entries)
    {
        var env = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var (key, value) in entries) env[key] = value;
        return env;
    }
}
