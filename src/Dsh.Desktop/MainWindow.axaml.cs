namespace Dsh.Desktop;

using System.Text;
using Avalonia.Controls;
using Dsh.Desktop.Host;
using Dsh.Tools;

/// <summary>主窗口：启动状态 ＋ 一条可发送、可回放的时间线。</summary>
/// <remarks>
/// <para>
/// <b>它只认识 <see cref="DesktopStatus"/>、<see cref="DesktopSession"/> 与
/// <see cref="DesktopTurnEvent"/>，不认识 <c>Context</c>。</b> 界面显示什么因此能在
/// "不起核心"的情况下被判据钉住：判据喂一支事件列表，读回几行文本，不跑模型也不跑工具。
/// </para>
/// <para>
/// <b>两条构造器路径都在用。</b> 无参那个是 XAML 预览器要的；给它一支明确的"未启动"失败态，
/// 而不是伪造一个成功的样子。
/// </para>
/// </remarks>
public sealed partial class MainWindow : Window
{
    private readonly DesktopSession? _session;
    private readonly DesktopProjects? _projects;
    private DesktopWorkspace? _workspace;
    private DesktopSession? _current;
    private bool _switching;

    /// <summary>建一个未启动状态的主窗口（XAML 预览器用）。</summary>
    public MainWindow()
        : this(DesktopStatus.Failed("preview: the core is not booted"))
    {
    }

    /// <summary>按一份启动状态建主窗口（不带会话，只读）。</summary>
    /// <param name="status">核心的启动状态。</param>
    public MainWindow(DesktopStatus status)
        : this(status, null)
    {
    }

    /// <summary>按启动状态和会话建主窗口。</summary>
    /// <param name="status">核心的启动状态。</param>
    /// <param name="session">能发消息的会话；失败启动时为 <see langword="null"/>。</param>
    public MainWindow(DesktopStatus status, DesktopSession? session)
        : this(status, session, null)
    {
    }

    /// <summary>按启动状态与多会话工作区建主窗口。</summary>
    /// <param name="status">核心的启动状态。</param>
    /// <param name="session">单会话（兼容旧入口）。</param>
    /// <param name="workspace">多会话工作区；给了它就以它的当前会话为准。</param>
    public MainWindow(DesktopStatus status, DesktopSession? session, DesktopWorkspace? workspace)
        : this(status, session, workspace, null)
    {
    }

    /// <summary>按启动状态与项目集合建主窗口（P3f）。</summary>
    /// <param name="status">核心的启动状态。</param>
    /// <param name="session">单会话（兼容旧入口）。</param>
    /// <param name="workspace">多会话工作区（兼容旧入口）。</param>
    /// <param name="projects">项目集合；给了它就以当前项目的工作区为准。</param>
    public MainWindow(
        DesktopStatus status,
        DesktopSession? session,
        DesktopWorkspace? workspace,
        DesktopProjects? projects)
    {
        ArgumentNullException.ThrowIfNull(status);
        _session = session;
        _projects = projects;
        _workspace = projects?.Current.Workspace ?? workspace;
        _current = _workspace?.Current ?? session;

        InitializeComponent();
        Apply(status);
        RefreshProjectPicker();
        RefreshSessionPicker();

        SendButton.Click += OnSend;
        NewSessionButton.Click += OnNewSession;
        SessionPicker.SelectionChanged += OnSessionChanged;
        NewProjectButton.Click += OnNewProject;
        RenameProjectButton.Click += OnRenameProject;
        DeleteProjectButton.Click += OnDeleteProject;
        ProjectPicker.SelectionChanged += OnProjectChanged;
    }

    private void RefreshProjectPicker()
    {
        if (_projects is null)
        {
            ProjectPicker.ItemsSource = null;
            ProjectPicker.IsVisible = false;
            NewProjectButton.IsVisible = false;
            RenameProjectButton.IsVisible = false;
            DeleteProjectButton.IsVisible = false;
            ProjectNameInput.IsVisible = false;
            ProjectNameText.IsVisible = false;
            ProjectNameText.Text = string.Empty;
            return;
        }

        ProjectPicker.IsVisible = true;
        NewProjectButton.IsVisible = true;
        RenameProjectButton.IsVisible = true;
        DeleteProjectButton.IsVisible = true;
        ProjectNameInput.IsVisible = true;
        ProjectNameText.IsVisible = true;
        ProjectNameText.Text = $"项目：{_projects.Current.Name}";
        ProjectPicker.ItemsSource = _projects.ProjectIds();
        ProjectPicker.SelectedItem = _projects.CurrentId;
    }

    private void OnNewProject(object? sender, Avalonia.Interactivity.RoutedEventArgs args)
    {
        if (_projects is null)
        {
            return;
        }

        // ⚠️ boot 是同步阻塞的 GetAwaiter().GetResult()；在 Avalonia 的 UI 线程上直接调
        //    会撞同步上下文死锁。挪到线程池，等结果回来再更新视图。
        var project = Task.Run(() => _projects.CreateAsync()).GetAwaiter().GetResult();
        SwitchProject(project);
    }

    private void OnRenameProject(object? sender, Avalonia.Interactivity.RoutedEventArgs args)
    {
        if (_projects is null || string.IsNullOrWhiteSpace(ProjectNameInput.Text))
        {
            return;
        }

        // ⚠️ 先把 UI 属性读成局部变量：闭包里直接写 ProjectNameInput.Text 会在
        //    线程池线程上读 Avalonia 对象，抛"另一个线程拥有该对象"。
        var name = ProjectNameInput.Text!;
        var id = _projects.CurrentId;
        // 与新建同因：catalog 写盘是同步阻塞的，挪到线程池再回 UI。
        Task.Run(() => _projects.RenameAsync(id, name)).GetAwaiter().GetResult();
        RefreshProjectPicker();
        ProjectNameInput.Text = string.Empty;
    }

    private void OnDeleteProject(object? sender, Avalonia.Interactivity.RoutedEventArgs args)
    {
        if (_projects is null)
        {
            return;
        }

        var id = _projects.CurrentId;
        Task.Run(() => _projects.DeleteAsync(id)).GetAwaiter().GetResult();
        SwitchProject(_projects.Current);
    }

    private void OnProjectChanged(object? sender, SelectionChangedEventArgs args)
    {
        if (_projects is null || _switching || ProjectPicker.SelectedItem is not string id)
        {
            return;
        }

        SwitchProject(_projects.Switch(id));
    }

    private void SwitchProject(DesktopProject project)
    {
        // ⚠️ 切项目时**整条会话选择器都换掉**，而不是把新会话追加进旧列表：
        //    那会让"项目 A 的 session-1"和"项目 B 的 session-1"两个同名身份同时出现在界面上。
        _workspace = project.Workspace;
        _current = _workspace.Current;
        _switching = true;
        try
        {
            RefreshProjectPicker();
            RefreshSessionPicker();
        }
        finally
        {
            _switching = false;
        }

        RenderEvents(_current.Events());
        SendError.IsVisible = false;
    }

    private void RefreshSessionPicker()
    {
        if (_workspace is null)
        {
            SessionPicker.ItemsSource = null;
            SessionPicker.IsVisible = false;
            NewSessionButton.IsVisible = false;
            return;
        }

        SessionPicker.IsVisible = true;
        NewSessionButton.IsVisible = true;
        SessionPicker.ItemsSource = _workspace.SessionIds();
        SessionPicker.SelectedItem = _current?.Id;
    }

    private void OnNewSession(object? sender, Avalonia.Interactivity.RoutedEventArgs args)
    {
        if (_workspace is null)
        {
            return;
        }

        SwitchTo(_workspace.Create());
    }

    private void OnSessionChanged(object? sender, SelectionChangedEventArgs args)
    {
        if (_workspace is null || _switching || SessionPicker.SelectedItem is not string id)
        {
            return;
        }

        SwitchTo(_workspace.Switch(id));
    }

    private void SwitchTo(DesktopSession session)
    {
        _current = session;
        _switching = true;
        try
        {
            RefreshSessionPicker();
        }
        finally
        {
            _switching = false;
        }

        RenderEvents(session.Events());
        SendError.IsVisible = false;
    }

    /// <summary>把一份启动状态渲染到界面上。</summary>
    /// <param name="status">核心的启动状态。</param>
    /// <remarks>
    /// <b>两支分开写，不用"字段非空则显示"。</b> 失败那一支必须**同时**把成功那两行藏起来——
    /// 否则一个失败的启动会顶着"工作区: (空)"的残影，看起来像启动成功但路径是空的。
    /// </remarks>
    public void Apply(DesktopStatus status)
    {
        ArgumentNullException.ThrowIfNull(status);

        WorkspaceText.Text = status.HasError ? string.Empty : $"工作区：{status.Workspace}";
        ToolsText.Text = status.HasError
            ? string.Empty
            : $"工具（{status.Tools.Count}）：{string.Join(" · ", status.Tools)}";

        WorkspaceText.IsVisible = !status.HasError;
        ToolsText.IsVisible = !status.HasError;

        ErrorText.Text = status.Error ?? string.Empty;
        ErrorText.IsVisible = status.HasError;
        Headline.Text = status.HasError ? "dsh desktop — 核心没装起来" : "dsh desktop";

        // 启动失败时连输入框一起藏：一个显示着错误却还能发消息的界面，
        // 只会让用户对着一个永远不会回应的按钮反复点。
        var canSend = !status.HasError && _current is not null;
        Input.IsVisible = canSend;
        SendButton.IsVisible = canSend;
        Timeline.IsVisible = !status.HasError;
        SendError.IsVisible = false;
    }

    /// <summary>把一支事件列表画成时间线（整表重建）。</summary>
    /// <param name="events">按到达序的事件。</param>
    /// <remarks>
    /// <b>连续的文本增量并成一行。</b> 一个字一行既没可读性，也会让"说了什么"这条判据
    /// 变得依赖分块方式——模型换一个分块策略，界面文案就变了。
    /// </remarks>
    public void RenderEvents(IReadOnlyList<DesktopTurnEvent> events)
    {
        ArgumentNullException.ThrowIfNull(events);
        Timeline.Children.Clear();

        var pending = new StringBuilder();
        void Flush()
        {
            if (pending.Length > 0)
            {
                AddRow($"模型：{pending}", "stream");
                pending.Clear();
            }
        }

        foreach (var evt in events)
        {
            switch (evt)
            {
                case DesktopTurnEvent.UserText user:
                    Flush();
                    AddRow($"你：{user.Text}", "user");
                    break;
                case DesktopTurnEvent.StreamStarted started:
                    Flush();
                    AddRow($"开始（回合 {started.Turn}／步 {started.Step}）", "step");
                    break;
                case DesktopTurnEvent.TextDelta delta:
                    pending.Append(delta.Text);
                    break;
                case DesktopTurnEvent.ToolCall call:
                    Flush();
                    AddRow($"调用 {call.Name}", "call");
                    break;
                case DesktopTurnEvent.ToolResult result:
                    Flush();
                    AddRow(Describe(result), "result");
                    break;
                case DesktopTurnEvent.ApprovalPending approvalPending:
                    Flush();
                    // **待决对象是一张卡，不是一句日志**：工具名、理由、两种决定都在同一行，
                    // 人不需要回到协议文档去猜"这个请求到底要允许什么"。
                    AddRow($"待决：{approvalPending.ToolName} — {approvalPending.Reason}（允许 / 拒绝）", "approval");
                    break;
                case DesktopTurnEvent.ApprovalResolved resolved:
                    Flush();
                    AddRow($"审批：{resolved.ToolName} → {resolved.Outcome}", "approval-result");
                    break;
                case DesktopTurnEvent.Completed:
                    Flush();
                    AddRow("完成", "done");
                    break;
            }
        }

        Flush();
    }

    /// <summary>一条结果事件的文案。</summary>
    /// <param name="result">结果事件。</param>
    /// <returns>界面文案。</returns>
    /// <remarks>
    /// <b>卡片按支取名，不对着 union 猜字段。</b> 目前只有 `read` 有结构化卡片，
    /// 别的工具退回一行名字——那好过显示"某工具有结果"这种谁都看不出所以然的文本。
    /// </remarks>
    private static string Describe(DesktopTurnEvent.ToolResult result)
    {
        if (result.Card is ToolResultView.ReadCard read)
        {
            return $"读取 {read.Path}（{read.TotalLines} 行）";
        }

        return $"{result.Name} 的结果";
    }

    private void AddRow(string text, string kind)
    {
        var row = new TextBlock
        {
            Name = $"event-{Timeline.Children.Count}-{kind}",
            Text = text,
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
        };
        Timeline.Children.Add(row);
    }

    private async void OnSend(object? sender, Avalonia.Interactivity.RoutedEventArgs args)
    {
        if (_current is null || string.IsNullOrWhiteSpace(Input.Text))
        {
            return;
        }

        var text = Input.Text;
        Input.Text = string.Empty;
        SendError.IsVisible = false;

        try
        {
            await _current.SendAsync(text);
            RenderEvents(_current.Events());
        }
        catch (Exception error)
        {
            // `async void` 的异常不会有人接住：不在这里吞掉，进程会直接崩。
            SendError.Text = $"{error.GetType().Name}: {error.Message}";
            SendError.IsVisible = true;
        }
    }
}
