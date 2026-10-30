namespace Dsh.SystemPrompt;

using System.Collections.Generic;
using System.Collections.ObjectModel;

/// <summary>
/// 仓库级的提示词位置表（上游 <c>SECTION_ORDERS</c> / <c>CONTEXT_ORDERS</c> 与三个常量）。
/// </summary>
/// <remarks>
/// <para>
/// <b>这两张表是契约，不是调参旋钮。</b> 它们决定系统提示词里每一段的相对位置：
/// 人格前缀在最前、人格后缀在最后、工具说明按固定顺序铺开、可复用的指令在中间。
/// 上游为它们写了三条独立判据（整数、唯一、相邻至少差 10），本仓照搬并**加了一条
/// 上游没有的**：人格必须把正文**夹住**（<c>B3.4a</c> 的自补判据）。
/// </para>
/// <para>
/// <b>顺序表的"至少差 10"是给后来者留的空档。</b> 两个位置挨得太近会让新插一层的人
/// 无位可插，只好改别人的数字——而改数字会悄悄改变提示词顺序，没有任何测试会红。
/// </para>
/// <para>
/// <b>⚠️ 上游靠 <c>keyof typeof SECTION_ORDERS</c> 在编译期挡住不存在的名字；本仓用字符串，
/// 只能运行期抛。</b> 这一格写进 `C243`，与 `C234` 的"<c>TryGetState</c> 取代 <c>undefined</c>"
/// 同族：TypeScript 的类型系统承载的那部分约束，C# 要么用枚举（那会让调用点从上游的
/// 字符串名字变成符号，读起来对不上），要么在运行期补。
/// </para>
/// </remarks>
public static class PromptOrders
{
    /// <summary>
    /// 人格前缀分区的名字。导出的理由：一次组合可以**替换**这个槽位——agent preset 用它自己的人格
    /// 盖掉部署级的人格——而"两边叫同一个名字"正是让替换成立、而不是并列成两段的原因。
    /// </summary>
    public const string PersonaPrefixSection = "deployment:persona-prefix";

    /// <summary>人格后缀分区的名字，全局与作用域内注册共用。</summary>
    public const string PersonaSuffixSection = "deployment:persona-suffix";

    /// <summary>
    /// <c>toolOrder</c> 里代表"其余工具"的保留记号。
    /// </summary>
    /// <remarks>
    /// 它的字面量在整仓只被钉一次（`B3.4b` 的 <c>ExportsTheRestEntryAsTheUnlistedToolsMarker</c>），
    /// 其余地方——测试与部署配置——都引用这个常量。写死两份会在某一次改名后
    /// 让"配置合法"与"装配失败"同时成立。
    /// </remarks>
    public const string ToolOrderRest = "<unlisted-tools>";

    /// <summary>分区位置：名字 → 顺序，按上游的插入序排列。</summary>
    private static readonly (string Name, double Order)[] SectionTable =
    [
        ("HARNESS_IDENTITY", -1000),
        ("DEPLOYMENT_PERSONA_PREFIX", 0),
        ("PLAN_POLICY", 500),
        ("TEAM_POLICY", 600),
        ("PTC_ONLY", 800),
        ("FILE_REFERENCE", 900),
        ("TOOL_BASH", 1000),
        ("TOOL_PWSH", 1010),
        ("TOOL_READ", 1100),
        ("TOOL_WRITE", 1200),
        ("TOOL_EDIT", 1300),
        ("TOOL_GLOB", 1400),
        ("TOOL_GREP", 1500),
        ("TOOL_JOBS", 1600),
        ("TOOL_PTY", 1700),
        ("TOOL_WEB_SEARCH", 2000),
        ("TOOL_WEB_FETCH", 2100),
        ("TOOL_LSP", 2200),
        ("TOOL_SESSION_QUERY", 2300),
        ("TOOL_GOAL", 2400),
        ("TOOL_WORKFLOW", 2600),
        ("TOOL_RALPH", 2700),
        ("TOOL_SUBAGENT", 2800),
        ("TOOL_REPORT", 2900),
        ("TOOL_COMPUTER_USE", 3000),
        ("MCP_SERVERS", 3100),
        ("TOOLS_SDK", 5000),
        ("DELIVERABLE_FILE_REFERENCES", 9000),
        ("STRUCTURED_OUTPUT", 9900),
        // 本地路径与端点跟在可复用的指令后面。
        ("HARNESS_SOURCE", 10000),
        ("WEB_SURFACE", 10100),
        ("DEPLOYMENT_PERSONA_SUFFIX", 10200),
    ];

    /// <summary>运行时上下文位置：名字 → 顺序。</summary>
    /// <remarks>
    /// <b>这张表里 110 与 115 只差 5，是有意的</b>——沙箱策略与审批策略是同一段话的两半，
    /// 它们之间不该再插层。所以"至少差 10"那条判据只适用于分区表，不适用于这张：
    /// 把同一条纪律硬套到两张表上，会逼着作者把一对本该挨着的条目拉开。
    /// </remarks>
    private static readonly (string Name, double Order)[] ContextTable =
    [
        ("WORKING_DIRECTORY", 100),
        ("SANDBOX_POLICY", 110),
        ("APPROVAL_POLICY", 115),
        ("SUBAGENT_DELEGATION", 120),
        ("TEAM_IDENTITY", 125),
        // 进程相关的路径与端点不进可缓存的系统提示词。
        ("HARNESS_SOURCE", 200),
        ("WEB_SURFACE", 210),
    ];

    private static readonly ReadOnlyDictionary<string, double> SectionByName =
        new(Build(SectionTable));

    private static readonly ReadOnlyDictionary<string, double> ContextByName =
        new(Build(ContextTable));

    private static readonly ReadOnlyCollection<string> SectionNameList =
        Array.AsReadOnly(SectionTable.Select(entry => entry.Name).ToArray());

    private static readonly ReadOnlyCollection<string> ContextNameList =
        Array.AsReadOnly(ContextTable.Select(entry => entry.Name).ToArray());

    /// <summary>分区位置的全部名字，按表的插入序。</summary>
    public static IReadOnlyList<string> SectionNames => SectionNameList;

    /// <summary>运行时上下文位置的全部名字，按表的插入序。</summary>
    public static IReadOnlyList<string> ContextNames => ContextNameList;

    /// <summary>取一个分区位置。</summary>
    /// <param name="name">上游 <c>PromptSectionOrderName</c> 的那个名字。</param>
    /// <returns>该位置的排序号。</returns>
    /// <exception cref="ArgumentOutOfRangeException">名字不在表里。</exception>
    public static double SectionOrder(string name) =>
        SectionByName.TryGetValue(name, out var order)
            ? order
            : throw new ArgumentOutOfRangeException(nameof(name), name, "unknown prompt section placement");

    /// <summary>取一个运行时上下文位置。</summary>
    /// <param name="name">上游 <c>PromptContextOrderName</c> 的那个名字。</param>
    /// <returns>该位置的排序号。</returns>
    /// <exception cref="ArgumentOutOfRangeException">名字不在表里。</exception>
    public static double ContextOrder(string name) =>
        ContextByName.TryGetValue(name, out var order)
            ? order
            : throw new ArgumentOutOfRangeException(nameof(name), name, "unknown prompt context placement");

    /// <summary>把一张表变成一个查找字典。</summary>
    /// <param name="table">按插入序排好的表。</param>
    /// <returns>名字到顺序的字典。</returns>
    /// <exception cref="InvalidOperationException">同一张表里出现重复的名字。</exception>
    private static Dictionary<string, double> Build((string Name, double Order)[] table)
    {
        var map = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var (name, order) in table)
        {
            if (!map.TryAdd(name, order))
            {
                throw new InvalidOperationException($"prompt placement \"{name}\" is listed twice");
            }
        }

        return map;
    }
}
