namespace Dsh.Tools;

using Dsh.Ai;

/// <summary>工具调用卡片的类别（上游 <c>ToolCallKind</c>）。</summary>
/// <remarks>
/// <para>
/// <b>为什么是枚举而不是联合。</b> 这八个值没有一个带载荷：UI 拿它选图标 / 底色，
/// 不读它的任何字段、也不对它做模式匹配取数据。判别集的门槛是"**一个值**属于封闭的
/// **一组事例**"，而这里是"一个开关只可能取八个已知值"——同 <c>SandboxMode</c>（§195）
/// 与 <c>programFormat</c>（`C279`）。硬做成八个空记录只会让"这一支有什么"这个问题
/// 每次都要读八个空类型。
/// </para>
/// <para>
/// <b><see cref="Other"/> 故意占 0。</b> 上游 <c>kind?: ToolCallKind</c> 的缺省是
/// <c>'other'</c>（原话："a UI shows a generic card when it cannot do better"）。
/// 若照上游的书写顺序排（<c>read</c> 在前），<c>default(ToolCallKind)</c> 就落成
/// <see cref="Read"/>，"调用方没给"会在**不报警**的情况下变成"这是一次读"。
/// 判据 <c>DefaultsToOtherWhenTheCallerOmitsTheKind</c> 钉住这一格。
/// </para>
/// <para>
/// <b>不提供"线名"映射。</b> 这组值从不落盘、不进模型上下文（上游也只是 UI 词汇），
/// 所以此刻没有线格式契约要钉。将来真有了消费者再加 <c>ToWire</c>／<c>TryParse</c> ——
/// 现在加等于给一条没有判据的分支造 API（同 §184 对 <c>WaterfallAsync</c> 的处置）。
/// </para>
/// </remarks>
public enum ToolCallKind
{
    /// <summary>没有更合适的类别时的兜底（上游缺省值）。</summary>
    Other = 0,

    /// <summary>读文件 / 读资源。</summary>
    Read,

    /// <summary>改文件。</summary>
    Edit,

    /// <summary>删文件。</summary>
    Delete,

    /// <summary>移动 / 改名。</summary>
    Move,

    /// <summary>检索（内容或路径）。</summary>
    Search,

    /// <summary>执行命令。</summary>
    Execute,

    /// <summary>取远端内容。</summary>
    Fetch,
}

/// <summary>工具读到或改到的文件位置，让有能力的 UI 能"跟着走"（上游 <c>FileLocation</c>）。</summary>
/// <param name="Path">工具实际操作的那个路径（模型看到的那个）。</param>
/// <param name="Line">可选的、从 1 开始的行号，用于把光标落到某一行；省略表示整份文件。</param>
public sealed record FileLocation(string Path, int? Line = null);

/// <summary>一次单文件改动，供 UI 画内联 diff（上游 <c>FileDiff</c>）。</summary>
/// <param name="Path">被改的文件。</param>
/// <param name="OldText">
/// 改动前的内容；<see langword="null"/> 表示"没有可比对的旧内容"——**新建**与**整体覆盖**
/// 都是它。上游原话：调用期的 presenter 看不到文件的旧内容，所以覆盖也只能给
/// <see langword="null"/>，这不是"空文件"。
/// </param>
/// <param name="NewText">改动后的内容。</param>
/// <remarks>
/// <b><see langword="null"/> 与空串是两件事。</b> 空串是"文件原本是空的"（一个真实的
/// 旧内容），<see langword="null"/> 是"拿不到旧内容"。压成一个 <c>string</c> 会让 UI
/// 把"新建"画成"把一个空文件改成这些内容"。
/// </remarks>
public sealed record FileDiff(string Path, string? OldText, string NewText);

/// <summary>一次**待执行**调用的呈现意图（上游 <c>ToolCallView</c> 的三个事例）。</summary>
/// <remarks>
/// <para>
/// <b>为什么是联合。</b> 三支带的字段完全不同（终端卡片要 <c>cwd</c>、diff 卡片要
/// <c>diffs</c>、通用卡片要 <c>rawInput</c>），且共享零个成员；消费方（UI 桥）本来
/// 就按"这是哪种卡片"分成三个画法。用一个类 + 一堆可空字段表达，会让"这一支哪些字段
/// 有意义"退化成注释，而漏写一支画法在联合下是 <c>CS8509</c>。
/// </para>
/// <para>
/// <b>不带 <c>card</c> 判别字符串。</b> 上游每支都有一个 <c>card: 'generic' | 'terminal' |
/// 'diff'</c>，与事例类型**一一对应**——那是"同一件事写两遍"，本仓的判别由事例类型承担，
/// 写两遍只会在某天让字符串和类型各自漂。注意这条**不适用于**结果视图：那边 <c>card</c>
/// 比事例类型**粗**（两个 search 事例共用 <c>card: 'search'</c>），所以那里保留它。
/// </para>
/// <para>
/// 它是值类型：<c>default</c> 的 <c>Value</c> 是 <see langword="null"/>，
/// <c>switch</c> 表达式要有 <c>null</c> 臂（写 <c>null</c>，别写 <c>_</c>）。
/// </para>
/// </remarks>
public union ToolCallView(ToolCallView.GenericCard, ToolCallView.TerminalCard, ToolCallView.DiffCard)
{
    /// <summary>默认卡片：一行带标题的调用，可选类别图标、显著输入、附加内容块与跟读文件。</summary>
    /// <param name="Title">这次调用**做什么**的人读标签，永远可见；UI 当标题 / 日志行用。</param>
    /// <param name="Kind">类别，用于选图标 / 底色；省略即 <see cref="ToolCallKind.Other"/>。</param>
    /// <param name="RawInput">
    /// 展开视图里要显示的**显著**输入（例如一个后台任务 id）。省略表示什么都不显示；
    /// 上游是 <c>unknown</c>——字符串原样显示、对象按 JSON 美化。不是整份原始参数，
    /// 除非读的人真的想看整份。
    /// </param>
    /// <param name="Content">待执行阶段要随标题一起显示的 UI 内容块；省略表示没有。</param>
    /// <param name="Locations">这次调用读 / 改的文件，用于编辑器跟读；省略表示不碰文件。</param>
    public sealed record GenericCard(
        string Title,
        ToolCallKind Kind = ToolCallKind.Other,
        object? RawInput = null,
        IReadOnlyList<ContentBlock>? Content = null,
        IReadOnlyList<FileLocation>? Locations = null);

    /// <summary>这次调用**本身就是**在某个工作目录里跑的 shell 命令。</summary>
    /// <param name="Title">命令本身，当终端卡片的标题行。</param>
    /// <param name="Description">一句话说明这条命令干什么，显示在卡片**上方**（卡片里没有描述位）。</param>
    /// <param name="Cwd">
    /// 命令运行的工作目录，当终端卡片抬头。**绝对路径原样用；相对路径由 UI 桥按会话
    /// 工作目录解析**——纯 presenter 看不见会话 cwd，所以解析不在这一层。
    /// 整体省略表示"让桥用会话工作目录"。
    /// </param>
    public sealed record TerminalCard(string Title, string? Description = null, string? Cwd = null);

    /// <summary>这次调用会新建或修改文件，由有能力的 UI 画成内联 diff。</summary>
    /// <param name="Title">卡片抬头（例如 <c>Write foo.txt</c>）。</param>
    /// <param name="Diffs">这次调用改的每个文件一条，按文件序。</param>
    /// <param name="Locations">这次调用修改的文件，用于编辑器跟读（通常就是各 diff 的路径）。</param>
    public sealed record DiffCard(
        string Title,
        IReadOnlyList<FileDiff> Diffs,
        IReadOnlyList<FileLocation>? Locations = null);
}

/// <summary>一份文件里的一行，带它在文件中的 1 基行号（上游 <c>ReadFileLine</c>）。</summary>
/// <param name="Number">
/// 1 基行号；从 <c>offset</c> 起的窗口**保留文件自己的行号**，不重新从 1 数。
/// </param>
/// <param name="Text">该行内容，去掉行尾换行，已按读工具的单行上限截断。</param>
public sealed record ReadFileLine(int Number, string Text);

/// <summary>一条命中行：1 基行号与文本（上游 <c>SearchLineMatch</c>）。</summary>
/// <param name="LineNumber">命中行在它所属文件里的 1 基行号。</param>
/// <param name="Line">命中行文本，按工具已经施加的单行预览预算截断后的样子。</param>
public sealed record SearchLineMatch(int LineNumber, string Line);

/// <summary>一个文件分组的命中（上游 <c>SearchFileMatches</c>），按文件首次出现序。</summary>
/// <param name="Path">命中所属文件的模型侧显示路径。</param>
/// <param name="Matches">该文件的命中行，按输出序。</param>
public sealed record SearchFileMatches(string Path, IReadOnlyList<SearchLineMatch> Matches);

/// <summary>一次引用来源（上游 <c>WebSource</c>）。</summary>
/// <param name="Url">来源地址。</param>
/// <param name="Title">来源标题；provider 没给就省略。</param>
/// <param name="Snippet">短摘要 / 摘录；provider 没给就省略。</param>
/// <param name="PublishedAt">provider 给的 ISO-8601 发布 / 抓取时间；没有就省略。</param>
/// <remarks>
/// 上游注释写明：这是 <c>dsh-web</c> 的 <c>WebSearchSource</c> 的**忠实投影**，两份声明
/// 必须一起演进（核心不能依赖 web 那个 Service Definition）。本仓照办：这一份是 UI 词汇，
/// web 工具那一侧将来自己再声明一份，两边靠判据对齐。
/// </remarks>
public sealed record WebSource(
    string Url,
    string? Title = null,
    string? Snippet = null,
    string? PublishedAt = null);

/// <summary>一次**已完成**调用该怎么显示（上游 <c>ToolResultView</c> 的八个事例）。</summary>
/// <remarks>
/// <para>
/// <b>上游的两个嵌套联合在本仓被展平，这是有意的。</b> 上游写的是
/// <c>Generic | Terminal | Diff | SearchResultView | Read | WebResultView</c>，其中
/// <c>SearchResultView</c> 是 <c>SearchMatches | SearchPaths</c>、<c>WebResultView</c> 是
/// <c>WebSearch | WebFetch</c>。TS 的联合会自动展平，C# 15 的联合**不能**把另一个联合
/// 当事例（事例必须是具体类型），所以这里直接列八个。代价：想表达"任意一种检索结果"要写
/// 两支 <c>case</c>；收益：消费方的穷尽性检查是**一次**而不是嵌套两层。
/// 登记在 `C287`。
/// </para>
/// <para>
/// <b>保留 <c>Card</c>，去掉 <c>shape</c> / <c>kind</c>。</b> 规则是"**判别字段比事例类型粗
/// 就保留，一一对应就去掉**"：<c>card</c> 有六个值对八个事例（两个 search 共用一个、
/// 两个 web 共用一个），UI 可以合法地"把两种检索当一类画"，所以它是真信息；
/// 而 <c>shape: 'matches' | 'paths'</c> 与 <c>kind: 'search' | 'fetch'</c> 各自与
/// 事例一一对应，写出来只是把同一件事说两遍。<c>Card</c> 是**常量属性**而不是构造参数——
/// 常量属性没法被构造错，也就不存在"字符串与类型不一致"这种状态。
/// </para>
/// <para>
/// 与 <see cref="ToolCallView"/> 的差别也在这里：那边三支与 <c>card</c> 一一对应，
/// 所以那边一个判别字段都不留。
/// </para>
/// </remarks>
public union ToolResultView(
    ToolResultView.GenericCard,
    ToolResultView.TerminalCard,
    ToolResultView.DiffCard,
    ToolResultView.SearchMatchesCard,
    ToolResultView.SearchPathsCard,
    ToolResultView.ReadCard,
    ToolResultView.WebSearchCard,
    ToolResultView.WebFetchCard)
{
    /// <summary>默认完成卡片：可换的标题与重排过的内容；省略字段表示沿用待执行标题 / 原始结果内容。</summary>
    /// <param name="Title">替换标题；省略表示沿用待执行阶段的标题。</param>
    /// <param name="Content">UI 侧结果内容块，从模型侧结果重排而来；省略表示让 UI 直接显示原始结果内容。</param>
    public sealed record GenericCard(string? Title = null, IReadOnlyList<ContentBlock>? Content = null)
    {
        /// <summary>卡片判别值（六个之一，比事例类型粗）。</summary>
        public string Card => "generic";
    }

    /// <summary><see cref="ToolCallView.TerminalCard"/> 的完成态：抓到的输出与退出状态。</summary>
    /// <param name="Title">替换标题；省略表示沿用待执行阶段的标题。</param>
    /// <param name="Output">抓到的命令输出（stdout 与 stderr 怎么合并由工具决定）。</param>
    /// <param name="ExitCode">进程退出码，仅当"正常退出"时给；被信号杀掉或未知则省略。</param>
    /// <param name="Signal">杀掉进程的信号名（例如 <c>SIGTERM</c>）；与 <paramref name="ExitCode"/> 互斥。</param>
    /// <remarks>
    /// 没有终端能力的 UI 拿到的 ```console 兜底文本由**桥**从 <paramref name="Output"/> 派生，
    /// 工具不重复编码一遍（上游原话："the tool does not double-encode it"）。
    /// </remarks>
    public sealed record TerminalCard(
        string? Title = null,
        string? Output = null,
        int? ExitCode = null,
        string? Signal = null)
    {
        /// <summary>卡片判别值。</summary>
        public string Card => "terminal";
    }

    /// <summary>一次已完成文件改动，画成内联 diff。</summary>
    /// <param name="Title">替换标题；省略表示沿用待执行阶段的标题。</param>
    /// <param name="Diffs">要显示的改动，按文件序——已施加的带上下文 hunk，没有旧内容时是整份 diff。</param>
    /// <remarks>
    /// 完成的 UI 更新会**整块替换**待执行卡片的内容，所以写文件的工具即使结果与调用时的
    /// diff 相同也要再返回一次；否则卡片会退化成原始结果文本。
    /// </remarks>
    public sealed record DiffCard(IReadOnlyList<FileDiff> Diffs, string? Title = null)
    {
        /// <summary>卡片判别值。</summary>
        public string Card => "diff";
    }

    /// <summary>内容检索（<c>grep</c>）的完成态：命中按文件分组。</summary>
    /// <param name="Files">按文件首次出现序分组的命中行。</param>
    /// <param name="Truncated">工具是否截断了内联结果：真表示 <paramref name="Files"/> 只有留下的那些命中。</param>
    /// <param name="Total">截断前找到的命中总数（未截断时等于留下的条数）。</param>
    /// <param name="Title">替换标题；省略表示沿用待执行阶段的标题。</param>
    public sealed record SearchMatchesCard(
        IReadOnlyList<SearchFileMatches> Files,
        bool Truncated,
        int Total,
        string? Title = null)
    {
        /// <summary>卡片判别值（两个检索事例共用 <c>search</c>）。</summary>
        public string Card => "search";
    }

    /// <summary>路径检索（<c>glob</c>）的完成态：一串扁平路径。</summary>
    /// <param name="Paths">发现的路径，按工具的结果序（截断时是留下的那一页）。</param>
    /// <param name="Truncated">工具是否截断了内联结果：真表示 <paramref name="Paths"/> 只留下一页。</param>
    /// <param name="Total">截断前找到的路径总数（未截断时等于 <paramref name="Paths"/> 的长度）。</param>
    /// <param name="Title">替换标题；省略表示沿用待执行阶段的标题。</param>
    public sealed record SearchPathsCard(
        IReadOnlyList<string> Paths,
        bool Truncated,
        int Total,
        string? Title = null)
    {
        /// <summary>卡片判别值（与 <c>SearchMatchesCard</c> 共用 <c>search</c>）。</summary>
        public string Card => "search";
    }

    /// <summary>文件读取的完成态：带行号、可选语法高亮的代码视图。</summary>
    /// <param name="Path">读到文件的路径（模型侧路径，桥负责相对化）。</param>
    /// <param name="Offset">
    /// 窗口请求的 1 基首行，**即使 <paramref name="Lines"/> 是空的也保留**
    /// （字节上限落在首行之前时窗口为空），否则 UI 不知道窗口从哪开始、续读从哪接。
    /// </param>
    /// <param name="Lines">返回窗口的行，按文件序，各自保留文件里的行号。</param>
    /// <param name="TotalLines">文件的确切总行数，让 UI 能显示"显示 N / 共 M"。</param>
    /// <param name="Title">替换标题；省略表示沿用待执行阶段的标题。</param>
    /// <param name="Lang">从扩展名推出来的语法高亮提示（例如 <c>ts</c> / <c>py</c>）；映射不到已知语言就省略。</param>
    /// <param name="Content">去掉信封后的模型侧结果内容，给没有读文件能力的 UI 兜底；省略表示让它显示原始结果内容。</param>
    /// <remarks>
    /// <c>lines</c> / <c>path</c> / <c>lang</c> / <c>totalLines</c> 这几格**无法**从模型侧结果
    /// 文本里重建，所以上游由读工具的 <c>output.presentationMeta</c> 把它们随会话日志持久化，
    /// 再由 <c>presentResult</c> 在实时与重放两条路上把它收窄回这个视图。
    /// </remarks>
    public sealed record ReadCard(
        string Path,
        int Offset,
        IReadOnlyList<ReadFileLine> Lines,
        int TotalLines,
        string? Title = null,
        string? Lang = null,
        IReadOnlyList<ContentBlock>? Content = null)
    {
        /// <summary>卡片判别值。</summary>
        public string Card => "read";
    }

    /// <summary><c>web_search</c> 的完成态：模型引用的结构化来源、可选答案、是否被截断。</summary>
    /// <param name="Sources">忠实的结构化来源——渲染文本无法无损携带的那一格。</param>
    /// <param name="Truncated">web 服务是否为遵守结果上限而截断了来源列表。</param>
    /// <param name="Title">替换标题；省略表示沿用待执行阶段的标题。</param>
    /// <param name="Answer">provider 生成的答案文本，有则给。</param>
    public sealed record WebSearchCard(
        IReadOnlyList<WebSource> Sources,
        bool Truncated,
        string? Title = null,
        string? Answer = null)
    {
        /// <summary>卡片判别值（两个 web 事例共用 <c>web</c>）。</summary>
        public string Card => "web";
    }

    /// <summary><c>web_fetch</c> 的完成态：最终地址、HTTP 状态、是否被截断。</summary>
    /// <param name="Url">允许的重定向之后的最终地址。</param>
    /// <param name="StatusCode">抓取到的 HTTP 状态码。</param>
    /// <param name="Truncated">
    /// provider 截断了正文，或输出上限 / 转换前裁剪砍掉了渲染文本——即模型侧文本
    /// 同样反映的那个"有效截断"。
    /// </param>
    /// <param name="Title">替换标题；省略表示沿用待执行阶段的标题。</param>
    /// <remarks>
    /// 正文本身已经是原始 <c>tool/result</c> 里的 markdown，所以这张卡只带抓取摘要，
    /// 没有 web 能力的 UI 退回那份内容。
    /// </remarks>
    public sealed record WebFetchCard(
        string Url,
        int StatusCode,
        bool Truncated,
        string? Title = null)
    {
        /// <summary>卡片判别值（两个 web 事例共用 <c>web</c>）。</summary>
        public string Card => "web";
    }
}
