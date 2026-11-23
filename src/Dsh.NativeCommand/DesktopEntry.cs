namespace Dsh.NativeCommand;

/// <summary>
/// XDG desktop-entry 的纯解析（上游 <c>native-command/src/desktop-entry.ts</c> 的两个纯函数）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 解析规则的每一条都在挡一种具体的坏输入。</b> 一个 <c>.desktop</c> 文件是
/// 由第三方包安装的，内容不可信：可能有多余段、注释、空行、没有等号的行、重复键。
/// </para>
/// <para>
/// <b>⚠️ 只读 <c>[Desktop Entry]</c> 段。</b> 上游注释：*"Read the main desktop-entry section …
/// action sections are excluded."* 一个 .desktop 文件可以带若干 <c>[Desktop Action xxx]</c> 段，
/// 那些段里的 <c>Name</c>／<c>Exec</c> 是**右键菜单项**的名字，不是应用本身的名字。
/// 混进来会让应用在列表里显示成"用 Foo 打开"而不是"Foo"。
/// </para>
/// </remarks>
public static class DesktopEntry
{
    /// <summary>唯一被读取的段名。</summary>
    public const string MainSection = "Desktop Entry";

    /// <summary>
    /// 解析 <c>[Desktop Entry]</c> 主段的字段（不解释可执行命令）。
    /// </summary>
    /// <param name="text">已安装的 desktop-entry 文本。</param>
    /// <returns>字面字段值；动作段被排除。</returns>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 五条规则，每一条都对应一种真实输入：</b>
    /// </para>
    /// <list type="number">
    /// <item><b>段头切换主段开关</b>：遇到以 <c>[</c> 开头的行就更新"是否在主段"，
    /// 而不是"看到主段就停止"——因为主段可能在动作段之后，也可能文件里有多个段。</item>
    /// <item><b>非主段的行全部跳过</b>：动作段与 <c>[Desktop Action …]</c> 的字段不混进来。</item>
    /// <item><b>注释行（<c>#</c> 开头）跳过</b>：注释里的 key=value 不是字段。</item>
    /// <item><b>没有等号的行跳过</b>：空行与畸形行不该产生字段。</item>
    /// <item><b>等号位置必须 &gt; 0</b>：一行若以 <c>=</c> 开头，那是一个"没有键的赋值"，
    /// 收下它会造出一个空键。</item>
    /// </list>
    /// <para>
    /// <b>⚠️ 键与值都 trim，且值里的 <c>=</c> 保留。</b> 用 <c>IndexOf('=')</c> 而不是
    /// <c>Split('=')</c>——后者会把 <c>Exec=foo --bar=baz</c> 的 <c>--bar=baz</c> 截断成 <c>--bar</c>。
    /// </para>
    /// <para>
    /// <b>⚠️ 重复键后者覆盖前者</b>（上游用 <c>Map.set</c>）。INI 的惯例是"最后一次赋值生效"。
    /// </para>
    /// </remarks>
    public static IReadOnlyDictionary<string, string> ReadFields(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        var inMain = false;

        // ⚠️ 同时认 `\n` 与 `\r\n`（上游 `/\r?\n/`）。只用 `\n` 切会让每行的值尾带一个 `\r`，
        //    而那个 `\r` 在后续的路径拼接里会变成文件名的一部分。
        foreach (var line in text.Split('\n'))
        {
            var trimmed = line.Trim();

            if (trimmed.StartsWith('['))
            {
                inMain = trimmed == "[" + MainSection + "]";
                continue;
            }

            if (!inMain || trimmed.StartsWith('#')) continue;

            var separator = trimmed.IndexOf('=');
            if (separator > 0)
            {
                fields[trimmed[..separator].Trim()] = trimmed[(separator + 1)..].Trim();
            }
        }

        return fields;
    }

    /// <summary>
    /// 按桌面规范解析应用与图标的根目录（优先级顺序）。
    /// </summary>
    /// <param name="home">用户主目录。</param>
    /// <param name="env">桌面环境变量。</param>
    /// <returns>数据主目录，其后是系统数据目录。</returns>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 结果的第一项永远是"数据主目录"</b>：环境变量 <c>XDG_DATA_HOME</c>，
    /// 缺省为 <c>&lt;home&gt;/.local/share</c>。
    /// </para>
    /// <para>
    /// <b>⚠️ 系统目录用 <c>:</c> 分隔，且要过滤空项。</b> 上游：
    /// <c>(env.XDG_DATA_DIRS ?? '/usr/local/share:/usr/share').split(':').filter(Boolean)</c>。
    /// <b>那个 <c>filter(Boolean)</c> 不是防御性代码</b>——一个写成
    /// <c>/usr/share::/opt/share</c> 的环境变量会把空串当成一个目录，
    /// 而空串在路径拼接时变成"当前目录"，于是**从当前目录去找图标**。
    /// </para>
    /// <para>
    /// <b>⚠️ 缺省值与"已设置为空串"要分开。</b> 上游用 <c>??</c>（nullish）而不是 <c>||</c>：
    /// <c>XDG_DATA_DIRS=""</c> 时实际会得到 <c>[""]</c>——但那会被 filter 掉，结果是**只有主目录**。
    /// 若在这里"空串就回退默认值"，行为就与上游不同了。
    /// </para>
    /// </remarks>
    public static IReadOnlyList<string> DataDirectories(
        string home,
        IReadOnlyDictionary<string, string?> env)
    {
        ArgumentNullException.ThrowIfNull(home);
        ArgumentNullException.ThrowIfNull(env);

        var dataHome = env.TryGetValue("XDG_DATA_HOME", out var configured) && configured is not null
            ? configured
            : Path.Combine(home, ".local", "share");

        var dataDirs = env.TryGetValue("XDG_DATA_DIRS", out var dirs) && dirs is not null
            ? dirs
            : "/usr/local/share:/usr/share";

        var result = new List<string>(4) { dataHome };
        foreach (var entry in dataDirs.Split(':'))
        {
            if (entry.Length > 0) result.Add(entry);
        }

        return result;
    }
}
